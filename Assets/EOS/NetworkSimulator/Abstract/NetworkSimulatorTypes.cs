using System;
using UnityEngine;

namespace NetworkSimulator
{
    public enum TrafficDirection : byte
    {
        Uplink = 0,
        Downlink = 1
    }

    public enum PacketDropReason : byte
    {
        None = 0,
        Blackhole = 1,
        RandomLoss = 2,
        IntervalLoss = 3,
        Gilbert_ElliottLoss = 4,
        ThrottleOverflow = 5,
    }

    public enum NetworkScenarioType : byte
    {
        None = 0,
        ConnectionsCycle = 1,
        RandomConnectionsSwap = 2,
        UnstableConnection = 3,
        CurveDriven = 4,
        AutomatedLagSpike = 5
    }

    /// <summary>
    /// Impairment parameters for a single traffic direction (Uplink or Downlink).
    /// Always pass by 'in' / 'ref readonly' to avoid value-type copies.
    /// </summary>
    [Serializable]
    public struct DirectionalProfile
    {
        [Min(0)] public int PacketDelayMs;
        [Min(0)] public int PacketJitterMs;
        [Range(0f, 100f)] public float PacketLossPercent;
        [Min(0)] public int PacketLossInterval;

        [Header("Gilbert-Elliott Burst Loss")]
        public bool GilbertElliottEnabled;
        [Range(0f, 1f)] public float GoodToBadProb;   // p: G -> B transition probability
        [Range(0f, 1f)] public float BadToGoodProb;   // r: B -> G recovery probability
        [Range(0f, 1f)] public float GoodStateLoss;   // 1 - k: drop probability in Good state
        [Range(0f, 1f)] public float BadStateLoss;    // 1 - h: drop probability in Bad state

        [Min(0)] public int PacketInflationBytes;
        [Min(0)] public int BitrateCapKbps;
        public bool BlackholeEnabled;

        public void Clamp()
        {
            if (PacketDelayMs < 0) PacketDelayMs = 0;
            if (PacketJitterMs < 0) PacketJitterMs = 0;
            PacketLossPercent = Mathf.Clamp(PacketLossPercent, 0f, 100f);
            if (PacketLossInterval < 0) PacketLossInterval = 0;
            GoodToBadProb = Mathf.Clamp01(GoodToBadProb);
            BadToGoodProb = Mathf.Clamp01(BadToGoodProb);
            GoodStateLoss = Mathf.Clamp01(GoodStateLoss);
            BadStateLoss = Mathf.Clamp01(BadStateLoss);
            if (PacketInflationBytes < 0) PacketInflationBytes = 0;
            if (BitrateCapKbps < 0) BitrateCapKbps = 0;
        }
    }

    /// <summary>
    /// Mutable per-direction telemetry report (> 32 bytes -> class per design_patterns.md §2.6).
    /// Allocated once per direction inside LiveTelemetryCollector and updated in place with zero GC.
    /// </summary>
    public sealed class DirectionTelemetryReport
    {
        public int LastSizeBytes { get; internal set; }
        public float AvgSizeBytes { get; internal set; }
        public int MinSizeBytes { get; internal set; }
        public int MaxSizeBytes { get; internal set; }

        public float PacketsPerSec { get; internal set; }
        public int TotalPackets { get; internal set; }

        public float AvgIntervalMs { get; internal set; }
        public float IntervalJitterMs { get; internal set; }
        public int P95IntervalMs { get; internal set; }
        public int MaxIntervalMs { get; internal set; }
        public int StallCount { get; internal set; }

        public float CurrentKBps { get; internal set; }
        public float CurrentKbps { get; internal set; }
        public float AvgKBps { get; internal set; }
        public float TotalKB { get; internal set; }

        public int EffectiveDelayMs { get; internal set; }
        public int DroppedPackets { get; internal set; }
        public int QueuedPackets { get; internal set; }
        public int InflatedBytesPerSec { get; internal set; }
        public bool IsBlackholed { get; internal set; }
    }

    /// <summary>
    /// Mutable per-packet context passed by 'ref' through pipeline stages with zero heap allocation (32 bytes).
    /// </summary>
    internal struct PacketContext
    {
        public int ConnectionId;
        public int ChannelId;
        public byte[] Buffer;
        public int Count;
        public double Timestamp;
        public PacketDropReason DropReason;

        public bool IsDropped => DropReason != PacketDropReason.None;
    }

    /// <summary>
    /// Stored inline inside stage queues (28 bytes) to avoid per-packet heap objects.
    /// </summary>
    internal readonly struct QueuedPacket
    {
        public readonly int ConnectionId;
        public readonly int ChannelId;
        public readonly byte[] Buffer;
        public readonly int Count;
        public readonly double ReleaseTime;

        public QueuedPacket(int connectionId, int channelId, byte[] buffer, int count, double releaseTime)
        {
            ConnectionId = connectionId;
            ChannelId = channelId;
            Buffer = buffer;
            Count = count;
            ReleaseTime = releaseTime;
        }
    }
}
