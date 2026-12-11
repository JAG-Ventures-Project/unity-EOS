using System;

namespace NetworkSimulator
{
    internal sealed class LiveTelemetryCollector
    {
        private const float WindowDurationSeconds = 1f;
        private const float StallThresholdMs = 120f;
        private const int IntervalRingSize = 64;

        private sealed class DirectionTracker
        {
            public readonly DirectionTelemetryReport Report = new DirectionTelemetryReport();
            public readonly float[] IntervalRing = new float[IntervalRingSize];
            public readonly float[] SortScratch = new float[IntervalRingSize];

            public int IntervalWriteIndex;
            public int IntervalSampleCount;
            public double LastPacketTime = -1.0;
            public double FirstPacketTime = -1.0;
            public float PrevIntervalMs;
            public bool HasPrevInterval;

            public int WindowPackets;
            public long WindowBytes;
            public int WindowInflatedBytes;
            public long TotalBytes;
            public int MinSize = int.MaxValue;
            public int MaxSize;
            public float MaxIntervalMs;
        }

        private readonly DirectionTracker _uplink = new DirectionTracker();
        private readonly DirectionTracker _downlink = new DirectionTracker();
        private float _windowElapsed;

        public void RecordPacketBytes(TrafficDirection direction, int wireBytes, int inflatedBytes, double now)
        {
            DirectionTracker t = GetTracker(direction);
            DirectionTelemetryReport r = t.Report;

            t.WindowPackets++;
            t.WindowBytes += wireBytes;
            t.WindowInflatedBytes += inflatedBytes;
            t.TotalBytes += wireBytes;

            r.TotalPackets++;
            r.LastSizeBytes = wireBytes;
            if (wireBytes < t.MinSize) t.MinSize = wireBytes;
            if (wireBytes > t.MaxSize) t.MaxSize = wireBytes;
            r.MinSizeBytes = t.MinSize;
            r.MaxSizeBytes = t.MaxSize;
            r.AvgSizeBytes = (float)t.TotalBytes / r.TotalPackets;
            r.TotalKB = t.TotalBytes / 1024f;

            if (t.FirstPacketTime < 0.0)
            {
                t.FirstPacketTime = now;
            }
            else
            {
                double elapsedSec = now - t.FirstPacketTime;
                if (elapsedSec > 0.001)
                {
                    r.AvgKBps = (float)((t.TotalBytes / 1024.0) / elapsedSec);
                }
            }

            if (t.LastPacketTime >= 0.0)
            {
                float intervalMs = (float)((now - t.LastPacketTime) * 1000.0);
                if (intervalMs < 0f) intervalMs = 0f;

                t.IntervalRing[t.IntervalWriteIndex] = intervalMs;
                t.IntervalWriteIndex = (t.IntervalWriteIndex + 1) % IntervalRingSize;
                if (t.IntervalSampleCount < IntervalRingSize)
                {
                    t.IntervalSampleCount++;
                }

                if (intervalMs > t.MaxIntervalMs)
                {
                    t.MaxIntervalMs = intervalMs;
                    r.MaxIntervalMs = (int)Math.Round(t.MaxIntervalMs);
                }

                if (intervalMs > StallThresholdMs)
                {
                    r.StallCount++;
                }

                if (t.HasPrevInterval)
                {
                    float diff = Math.Abs(intervalMs - t.PrevIntervalMs);
                    r.IntervalJitterMs += (diff - r.IntervalJitterMs) * 0.125f;
                }

                t.PrevIntervalMs = intervalMs;
                t.HasPrevInterval = true;
            }

            t.LastPacketTime = now;
        }

        public void RecordDrop(TrafficDirection direction)
        {
            GetTracker(direction).Report.DroppedPackets++;
        }

        public void RecordEffectiveDelay(TrafficDirection direction, int delayMs)
        {
            GetTracker(direction).Report.EffectiveDelayMs = delayMs;
        }

        public void UpdateQueueState(TrafficDirection direction, int queuedPackets, bool isBlackholed)
        {
            DirectionTelemetryReport r = GetTracker(direction).Report;
            r.QueuedPackets = queuedPackets;
            r.IsBlackholed = isBlackholed;
        }

        public void Tick(float unscaledDt)
        {
            _windowElapsed += unscaledDt;
            if (_windowElapsed < WindowDurationSeconds)
            {
                return;
            }

            float invWindow = 1f / _windowElapsed;
            RollWindow(_uplink, invWindow);
            RollWindow(_downlink, invWindow);
            _windowElapsed = 0f;
        }

        public DirectionTelemetryReport GetReport(TrafficDirection direction) =>
            GetTracker(direction).Report;

        public void Reset()
        {
            ResetTracker(_uplink);
            ResetTracker(_downlink);
            _windowElapsed = 0f;
        }

        private DirectionTracker GetTracker(TrafficDirection direction) =>
            direction == TrafficDirection.Uplink ? _uplink : _downlink;

        private static void RollWindow(DirectionTracker t, float invWindow)
        {
            DirectionTelemetryReport r = t.Report;
            r.PacketsPerSec = t.WindowPackets * invWindow;
            r.CurrentKBps = (t.WindowBytes * invWindow) / 1024f;
            r.CurrentKbps = (t.WindowBytes * 8f * invWindow) * 0.001f;
            r.InflatedBytesPerSec = (int)(t.WindowInflatedBytes * invWindow);

            t.WindowPackets = 0;
            t.WindowBytes = 0;
            t.WindowInflatedBytes = 0;

            int n = t.IntervalSampleCount;
            if (n > 0)
            {
                float sum = 0f;
                for (int i = 0; i < n; i++)
                {
                    float v = t.IntervalRing[i];
                    sum += v;
                    t.SortScratch[i] = v;
                }

                r.AvgIntervalMs = sum / n;
                Array.Sort(t.SortScratch, 0, n);
                int p95Idx = (int)((n - 1) * 0.95f);
                r.P95IntervalMs = (int)Math.Round(t.SortScratch[p95Idx]);
            }
        }

        private static void ResetTracker(DirectionTracker t)
        {
            t.IntervalWriteIndex = 0;
            t.IntervalSampleCount = 0;
            t.LastPacketTime = -1.0;
            t.FirstPacketTime = -1.0;
            t.PrevIntervalMs = 0f;
            t.HasPrevInterval = false;
            t.WindowPackets = 0;
            t.WindowBytes = 0;
            t.WindowInflatedBytes = 0;
            t.TotalBytes = 0;
            t.MinSize = int.MaxValue;
            t.MaxSize = 0;
            t.MaxIntervalMs = 0f;

            DirectionTelemetryReport r = t.Report;
            r.LastSizeBytes = 0;
            r.AvgSizeBytes = 0f;
            r.MinSizeBytes = 0;
            r.MaxSizeBytes = 0;
            r.PacketsPerSec = 0f;
            r.TotalPackets = 0;
            r.AvgIntervalMs = 0f;
            r.IntervalJitterMs = 0f;
            r.P95IntervalMs = 0;
            r.MaxIntervalMs = 0;
            r.StallCount = 0;
            r.CurrentKBps = 0f;
            r.CurrentKbps = 0f;
            r.AvgKBps = 0f;
            r.TotalKB = 0f;
            r.EffectiveDelayMs = 0;
            r.DroppedPackets = 0;
            r.QueuedPackets = 0;
            r.InflatedBytesPerSec = 0;
            r.IsBlackholed = false;
        }
    }
}
