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

        public LiveTelemetryCollector Telemetry { get; } = new LiveTelemetryCollector();
        public ScenarioRunner Scenarios { get; }

        public bool IsSimulationEnabled
        {
            get => _simulationEnabled;
            set => _simulationEnabled = value;
        }

        public bool IsAsymmetric
        {
            get => _asymmetric;
            set
            {
                _asymmetric = value;
                if (!_asymmetric)
                {
                    _downlinkProfile = _uplinkProfile;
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
                _uplinkProfile = clamped;
                if (!_asymmetric)
                {
                    _downlinkProfile = clamped;
                }
            }
            else
            {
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

                int penaltyMs = reliableRetransmit ? Math.Max(ReliableRetransmitBasePenaltyMs, profile.PacketDelayMs * 2) : 0;
                int appliedDelay = _uplinkPipeline.Delay.Enqueue(
                    ctx.ConnectionId,
                    ctx.ChannelId,
                    ctx.Buffer,
                    ctx.Count,
                    now,
                    in profile,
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

                int penaltyMs = reliableRetransmit ? Math.Max(ReliableRetransmitBasePenaltyMs, profile.PacketDelayMs * 2) : 0;
                int appliedDelay = _downlinkPipeline.Delay.Enqueue(
                    ctx.ConnectionId,
                    ctx.ChannelId,
                    ctx.Buffer,
                    ctx.Count,
                    now,
                    in profile,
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

                for (int i = 0; i < _throttleReadyBuffer.Count; i++)
                {
                    QueuedPacket p = _throttleReadyBuffer[i];
                    int appliedDelay = pipeline.Delay.Enqueue(
                        p.ConnectionId,
                        p.ChannelId,
                        p.Buffer,
                        p.Count,
                        now,
                        in profile,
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
