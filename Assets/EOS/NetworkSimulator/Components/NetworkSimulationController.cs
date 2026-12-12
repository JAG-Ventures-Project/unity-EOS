using System;
using System.Collections.Generic;
using Unity.Profiling;

namespace NetworkSimulator
{
    // Central simulation coordinator owning dual asymmetric pipelines (Uplink & Downlink),
    // runtime profile overrides (separate from saved Preset SOs), manual faults, scenarios, and telemetry.
    internal sealed class NetworkSimulationController
    {
        private const int ReliableRetransmitBasePenaltyMs = 80;
        private const int MaxPacketsPerFlush = 256;
        private const float RttSettleDurationSec = 2.0f;

        private static readonly ProfilerMarker s_UplinkMarker = new ProfilerMarker("NetSim.ProcessUplink");
        private static readonly ProfilerMarker s_DownlinkMarker = new ProfilerMarker("NetSim.ProcessDownlink");
        private static readonly ProfilerMarker s_FlushMarker = new ProfilerMarker("NetSim.Flush");

        private sealed class DirectionalPipeline
        {
            public readonly BlackholeStage Blackhole = new BlackholeStage();
            public readonly PacketLossStage Loss = new PacketLossStage();
            public readonly PacketInflationStage Inflation;
            public readonly BitrateThrottleStage Throttle;
            public readonly DelayJitterStage Delay;

            public DirectionalPipeline(PacketBufferPool pool)
            {
                Inflation = new PacketInflationStage(pool);
                Throttle = new BitrateThrottleStage(pool);
                Delay = new DelayJitterStage(pool);
            }

            public int TotalQueued => Throttle.QueuedCount + Delay.QueuedCount;

            public void Clear()
            {
                Loss.Reset();
                Throttle.Clear();
                Delay.Clear();
            }
        }

        private readonly PacketBufferPool _bufferPool = new PacketBufferPool();
        private readonly DirectionalPipeline _uplinkPipeline;
        private readonly DirectionalPipeline _downlinkPipeline;
        private readonly List<QueuedPacket> _throttleReadyBuffer = new List<QueuedPacket>(64);
        private readonly List<QueuedPacket> _deliverBuffer = new List<QueuedPacket>(64);

        private DirectionalProfile _uplinkProfile;
        private DirectionalProfile _downlinkProfile;
        private bool _asymmetric;
        private bool _simulationEnabled = true;
        private bool _simulatedDisconnected;
        private float _lagSpikeRemainingSec;
        private int _lagSpikeLatencyMs;

        // Baseline natural RTT tracking so Target Total Ping = BaseRTT + AddedDelay without oscillation.
        private float _estimatedBaseRttMs;
        private bool _hasBaseRtt;
        private float _rttSettleTimerSec;
        private int _lastTotalAddedDelayMs;

        public LiveTelemetryCollector Telemetry { get; } = new LiveTelemetryCollector();
        public ScenarioRunner Scenarios { get; }

        public float EstimatedBaseRttMs => _estimatedBaseRttMs;
        public int AddedRttDelayMs => _simulationEnabled
            ? GetInjectedDelayMs(TrafficDirection.Uplink) + GetInjectedDelayMs(TrafficDirection.Downlink)
            : 0;

        public bool IsSimulationEnabled
        {
            get => _simulationEnabled;
            set
            {
                if (_simulationEnabled != value)
                {
                    _simulationEnabled = value;
                    _rttSettleTimerSec = RttSettleDurationSec;
                }
            }
        }

        public bool IsAsymmetric
        {
            get => _asymmetric;
            set
            {
                if (_asymmetric != value)
                {
                    _asymmetric = value;
                    if (!_asymmetric)
                    {
                        _downlinkProfile = _uplinkProfile;
                    }
                    _rttSettleTimerSec = RttSettleDurationSec;
                }
            }
        }

        public bool IsSimulatedDisconnected => _simulatedDisconnected;
        public int ActiveLagSpikeMs => _lagSpikeRemainingSec > 0f ? _lagSpikeLatencyMs : 0;

        public NetworkSimulationController()
        {
            _uplinkPipeline = new DirectionalPipeline(_bufferPool);
            _downlinkPipeline = new DirectionalPipeline(_bufferPool);
            Scenarios = new ScenarioRunner(this);
        }

        public DirectionalProfile GetProfile(TrafficDirection direction) =>
            direction == TrafficDirection.Uplink ? _uplinkProfile : (_asymmetric ? _downlinkProfile : _uplinkProfile);

        public void SetProfile(TrafficDirection direction, in DirectionalProfile profile)
        {
            DirectionalProfile clamped = profile;
            clamped.Clamp();

            if (direction == TrafficDirection.Uplink)
            {
                if (_uplinkProfile.PacketDelayMs != clamped.PacketDelayMs)
                {
                    _rttSettleTimerSec = RttSettleDurationSec;
                }
                _uplinkProfile = clamped;
                if (!_asymmetric)
                {
                    _downlinkProfile = clamped;
                }
            }
            else
            {
                if (_downlinkProfile.PacketDelayMs != clamped.PacketDelayMs)
                {
                    _rttSettleTimerSec = RttSettleDurationSec;
                }
                _asymmetric = true;
                _downlinkProfile = clamped;
            }
        }

        public void ApplyPreset(NetworkProfilePresetSO preset)
        {
            _asymmetric = preset.Asymmetric;
            _uplinkProfile = preset.Uplink;
            _downlinkProfile = preset.Downlink;
            _uplinkProfile.Clamp();
            _downlinkProfile.Clamp();
            _rttSettleTimerSec = RttSettleDurationSec;
        }

        /// <summary>
        /// Computes the exact delay to inject for a direction so total ping matches the preset target
        /// (e.g. target 350 ms with 110 ms natural ping -> adds 240 ms total: 120 ms Uplink + 120 ms Downlink).
        /// </summary>
        public int GetInjectedDelayMs(TrafficDirection direction)
        {
            if (!_asymmetric)
            {
                int neededRttMs = _uplinkProfile.PacketDelayMs - (int)Math.Round(_estimatedBaseRttMs);
                if (neededRttMs <= 0)
                {
                    return 0;
                }

                int uplinkHalf = neededRttMs / 2;
                return direction == TrafficDirection.Uplink ? uplinkHalf : (neededRttMs - uplinkHalf);
            }

            int baseOneWayMs = (int)Math.Round(_estimatedBaseRttMs * 0.5f);
            int targetOneWayMs = direction == TrafficDirection.Uplink
                ? _uplinkProfile.PacketDelayMs
                : _downlinkProfile.PacketDelayMs;
            int neededOneWayMs = targetOneWayMs - baseOneWayMs;
            return neededOneWayMs > 0 ? neededOneWayMs : 0;
        }

        private int GetInjectedJitterMs(in DirectionalProfile profile) =>
            _asymmetric ? profile.PacketJitterMs : (profile.PacketJitterMs / 2);

        public void UpdateMeasuredRtt(float measuredRttMs, float unscaledDt)
        {
            int currentAddedRtt = AddedRttDelayMs;
            if (currentAddedRtt != _lastTotalAddedDelayMs)
            {
                _lastTotalAddedDelayMs = currentAddedRtt;
                _rttSettleTimerSec = RttSettleDurationSec;
            }

            if (_rttSettleTimerSec > 0f)
            {
                _rttSettleTimerSec -= unscaledDt;
            }

            if (measuredRttMs <= 0.1f)
            {
                return;
            }

            if (currentAddedRtt == 0)
            {
                float alpha = 1f - (float)Math.Exp(-3.0 * unscaledDt);
                _estimatedBaseRttMs = _hasBaseRtt
                    ? _estimatedBaseRttMs + (measuredRttMs - _estimatedBaseRttMs) * alpha
                    : measuredRttMs;
                _hasBaseRtt = true;
                return;
            }

            if (_rttSettleTimerSec > 0f || _lagSpikeRemainingSec > 0f)
            {
                return;
            }

            // Mirror's RTT has settled: gently track natural baseline drift without feedback oscillation.
            float inferredBase = Math.Max(0f, measuredRttMs - currentAddedRtt);
            float slowAlpha = 1f - (float)Math.Exp(-0.25 * unscaledDt);
            _estimatedBaseRttMs = _hasBaseRtt
                ? _estimatedBaseRttMs + (inferredBase - _estimatedBaseRttMs) * slowAlpha
                : inferredBase;
            _hasBaseRtt = true;
        }

        public void SimulateDisconnect()
        {
            _simulatedDisconnected = true;
            ClearQueues();
        }

        public void SimulateReconnect()
        {
            _simulatedDisconnected = false;
        }

        public void TriggerLagSpike(int durationMs, int extraLatencyMs)
        {
            if (durationMs <= 0 || extraLatencyMs <= 0)
            {
                return;
            }

            _lagSpikeRemainingSec = durationMs * 0.001f;
            _lagSpikeLatencyMs = extraLatencyMs;
        }

        public void Tick(float unscaledDt)
        {
            if (_lagSpikeRemainingSec > 0f)
            {
                _lagSpikeRemainingSec -= unscaledDt;
                if (_lagSpikeRemainingSec <= 0f)
                {
                    _lagSpikeRemainingSec = 0f;
                    _lagSpikeLatencyMs = 0;
                }
            }

            Scenarios.Tick(unscaledDt);
            Telemetry.UpdateQueueState(TrafficDirection.Uplink, _uplinkPipeline.TotalQueued, _uplinkProfile.BlackholeEnabled);
            DirectionalProfile effectiveDown = GetProfile(TrafficDirection.Downlink);
            Telemetry.UpdateQueueState(TrafficDirection.Downlink, _downlinkPipeline.TotalQueued, effectiveDown.BlackholeEnabled);
            Telemetry.Tick(unscaledDt);
        }

        // AI Implementation
        public void ProcessUplink(
            int connectionId,
            ArraySegment<byte> segment,
            int channelId,
            double now,
            int maxPacketSize,
            Action<int, ArraySegment<byte>, int> immediateDeliver)
        {
            if (_simulatedDisconnected)
            {
                Telemetry.RecordDrop(TrafficDirection.Uplink);
                return;
            }

            if (!_simulationEnabled)
            {
                Telemetry.RecordPacketBytes(TrafficDirection.Uplink, segment.Count, 0, now);
                immediateDeliver(connectionId, segment, channelId);
                return;
            }

            using (s_UplinkMarker.Auto())
            {
                ref readonly DirectionalProfile profile = ref _uplinkProfile;

                byte[] pooled = _bufferPool.Rent(segment.Count);
                Buffer.BlockCopy(segment.Array, segment.Offset, pooled, 0, segment.Count);

                PacketContext ctx = new PacketContext
                {
                    ConnectionId = connectionId,
                    ChannelId = channelId,
                    Buffer = pooled,
                    Count = segment.Count,
                    Timestamp = now,
                    DropReason = PacketDropReason.None
                };

                _uplinkPipeline.Blackhole.Process(ref ctx, in profile);
                if (ctx.IsDropped)
                {
                    _bufferPool.Return(ctx.Buffer);
                    Telemetry.RecordDrop(TrafficDirection.Uplink);
                    return;
                }

                bool reliableRetransmit = _uplinkPipeline.Loss.Process(ref ctx, in profile);
                if (ctx.IsDropped)
                {
                    _bufferPool.Return(ctx.Buffer);
                    Telemetry.RecordDrop(TrafficDirection.Uplink);
                    return;
                }

                int addedBytes = _uplinkPipeline.Inflation.Inflate(ref ctx, in profile, maxPacketSize);
                Telemetry.RecordPacketBytes(TrafficDirection.Uplink, ctx.Count, addedBytes, now);

                if (!_uplinkPipeline.Throttle.TryPassOrEnqueue(ref ctx, in profile))
                {
                    if (ctx.IsDropped)
                    {
                        _bufferPool.Return(ctx.Buffer);
                        Telemetry.RecordDrop(TrafficDirection.Uplink);
                    }
                    return;
                }

                int injectedDelayMs = GetInjectedDelayMs(TrafficDirection.Uplink);
                int injectedJitterMs = GetInjectedJitterMs(in profile);
                int penaltyMs = reliableRetransmit ? Math.Max(ReliableRetransmitBasePenaltyMs, injectedDelayMs * 2) : 0;
                int appliedDelay = _uplinkPipeline.Delay.Enqueue(
                    ctx.ConnectionId,
                    ctx.ChannelId,
                    ctx.Buffer,
                    ctx.Count,
                    now,
                    injectedDelayMs,
                    injectedJitterMs,
                    ActiveLagSpikeMs,
                    penaltyMs);

                if (appliedDelay < 0)
                {
                    Telemetry.RecordEffectiveDelay(TrafficDirection.Uplink, 0);
                    immediateDeliver(ctx.ConnectionId, new ArraySegment<byte>(ctx.Buffer, 0, ctx.Count), ctx.ChannelId);
                    _bufferPool.Return(ctx.Buffer);
                }
                else
                {
                    Telemetry.RecordEffectiveDelay(TrafficDirection.Uplink, appliedDelay);
                }
            }
        }

        // AI Implementation
        public void ProcessDownlink(
            int connectionId,
            ArraySegment<byte> segment,
            int channelId,
            double now,
            Action<int, ArraySegment<byte>, int> immediateDeliver)
        {
            if (_simulatedDisconnected)
            {
                Telemetry.RecordDrop(TrafficDirection.Downlink);
                return;
            }

            using (s_DownlinkMarker.Auto())
            {
                byte[] pooled = _bufferPool.Rent(segment.Count);
                Buffer.BlockCopy(segment.Array, segment.Offset, pooled, 0, segment.Count);

                PacketContext ctx = new PacketContext
                {
                    ConnectionId = connectionId,
                    ChannelId = channelId,
                    Buffer = pooled,
                    Count = segment.Count,
                    Timestamp = now,
                    DropReason = PacketDropReason.None
                };

                if (!_simulationEnabled)
                {
                    _downlinkPipeline.Inflation.Strip(ref ctx);
                    Telemetry.RecordPacketBytes(TrafficDirection.Downlink, segment.Count, 0, now);
                    immediateDeliver(ctx.ConnectionId, new ArraySegment<byte>(ctx.Buffer, 0, ctx.Count), ctx.ChannelId);
                    _bufferPool.Return(ctx.Buffer);
                    return;
                }

                DirectionalProfile profile = GetProfile(TrafficDirection.Downlink);

                _downlinkPipeline.Blackhole.Process(ref ctx, in profile);
                if (ctx.IsDropped)
                {
                    _bufferPool.Return(ctx.Buffer);
                    Telemetry.RecordDrop(TrafficDirection.Downlink);
                    return;
                }

                bool reliableRetransmit = _downlinkPipeline.Loss.Process(ref ctx, in profile);
                if (ctx.IsDropped)
                {
                    _bufferPool.Return(ctx.Buffer);
                    Telemetry.RecordDrop(TrafficDirection.Downlink);
                    return;
                }

                Telemetry.RecordPacketBytes(TrafficDirection.Downlink, ctx.Count, 0, now);

                if (!_downlinkPipeline.Throttle.TryPassOrEnqueue(ref ctx, in profile))
                {
                    if (ctx.IsDropped)
                    {
                        _bufferPool.Return(ctx.Buffer);
                        Telemetry.RecordDrop(TrafficDirection.Downlink);
                    }
                    return;
                }

                int injectedDelayMs = GetInjectedDelayMs(TrafficDirection.Downlink);
                int injectedJitterMs = GetInjectedJitterMs(in profile);
                int penaltyMs = reliableRetransmit ? Math.Max(ReliableRetransmitBasePenaltyMs, injectedDelayMs * 2) : 0;
                int appliedDelay = _downlinkPipeline.Delay.Enqueue(
                    ctx.ConnectionId,
                    ctx.ChannelId,
                    ctx.Buffer,
                    ctx.Count,
                    now,
                    injectedDelayMs,
                    injectedJitterMs,
                    ActiveLagSpikeMs,
                    penaltyMs);

                if (appliedDelay < 0)
                {
                    _downlinkPipeline.Inflation.Strip(ref ctx);
                    Telemetry.RecordEffectiveDelay(TrafficDirection.Downlink, 0);
                    immediateDeliver(ctx.ConnectionId, new ArraySegment<byte>(ctx.Buffer, 0, ctx.Count), ctx.ChannelId);
                    _bufferPool.Return(ctx.Buffer);
                }
                else
                {
                    Telemetry.RecordEffectiveDelay(TrafficDirection.Downlink, appliedDelay);
                }
            }
        }

        // AI Implementation
        public void FlushUplink(double now, Action<int, ArraySegment<byte>, int> deliver)
        {
            if (_simulatedDisconnected)
            {
                return;
            }

            FlushDirection(_uplinkPipeline, TrafficDirection.Uplink, in _uplinkProfile, now, stripInflation: false, deliver);
        }

        // AI Implementation
        public void FlushDownlink(double now, Action<int, ArraySegment<byte>, int> deliver)
        {
            if (_simulatedDisconnected)
            {
                return;
            }

            DirectionalProfile profile = GetProfile(TrafficDirection.Downlink);
            FlushDirection(_downlinkPipeline, TrafficDirection.Downlink, in profile, now, stripInflation: true, deliver);
        }

        public void ClearQueues()
        {
            _uplinkPipeline.Clear();
            _downlinkPipeline.Clear();
        }

        public void Shutdown()
        {
            Scenarios.Stop();
            ClearQueues();
            _bufferPool.Clear();
            Telemetry.Reset();
        }

        // AI Implementation
        private void FlushDirection(
            DirectionalPipeline pipeline,
            TrafficDirection direction,
            in DirectionalProfile profile,
            double now,
            bool stripInflation,
            Action<int, ArraySegment<byte>, int> deliver)
        {
            using (s_FlushMarker.Auto())
            {
                _throttleReadyBuffer.Clear();
                pipeline.Throttle.DrainReady(now, in profile, _throttleReadyBuffer, MaxPacketsPerFlush);

                int injectedDelayMs = GetInjectedDelayMs(direction);
                int injectedJitterMs = GetInjectedJitterMs(in profile);
                for (int i = 0; i < _throttleReadyBuffer.Count; i++)
                {
                    QueuedPacket p = _throttleReadyBuffer[i];
                    int appliedDelay = pipeline.Delay.Enqueue(
                        p.ConnectionId,
                        p.ChannelId,
                        p.Buffer,
                        p.Count,
                        now,
                        injectedDelayMs,
                        injectedJitterMs,
                        ActiveLagSpikeMs,
                        0);

                    if (appliedDelay < 0)
                    {
                        DeliverPacket(pipeline, p, stripInflation, deliver);
                    }
                    else
                    {
                        Telemetry.RecordEffectiveDelay(direction, appliedDelay);
                    }
                }

                _deliverBuffer.Clear();
                pipeline.Delay.DrainReady(now, _deliverBuffer, MaxPacketsPerFlush);

                for (int i = 0; i < _deliverBuffer.Count; i++)
                {
                    DeliverPacket(pipeline, _deliverBuffer[i], stripInflation, deliver);
                }
            }
        }

        // AI Implementation
        private void DeliverPacket(
            DirectionalPipeline pipeline,
            in QueuedPacket packet,
            bool stripInflation,
            Action<int, ArraySegment<byte>, int> deliver)
        {
            int count = packet.Count;
            if (stripInflation)
            {
                PacketContext ctx = new PacketContext
                {
                    Buffer = packet.Buffer,
                    Count = count
                };
                pipeline.Inflation.Strip(ref ctx);
                count = ctx.Count;
            }

            deliver(packet.ConnectionId, new ArraySegment<byte>(packet.Buffer, 0, count), packet.ChannelId);
            _bufferPool.Return(packet.Buffer);
        }
    }
}
