using System;
using System.Collections.Generic;

namespace NetworkSimulator
{
    internal sealed class BitrateThrottleStage
    {
        private const int MaxQueueCapacity = 256;
        private const double MinBurstBytes = 2048.0;
        private const double BurstWindowSeconds = 0.25;

        private readonly List<QueuedPacket> _queue = new List<QueuedPacket>(64);
        private readonly PacketBufferPool _bufferPool;

        private double _availableBytes;
        private double _lastRefillTime;
        private bool _initialized;

        public int QueuedCount => _queue.Count;

        public BitrateThrottleStage(PacketBufferPool bufferPool)
        {
            _bufferPool = bufferPool;
        }

        public bool TryPassOrEnqueue(ref PacketContext packet, in DirectionalProfile profile)
        {
            if (profile.BitrateCapKbps <= 0 && _queue.Count == 0)
            {
                return true;
            }

            Refill(packet.Timestamp, profile.BitrateCapKbps);

            if (profile.BitrateCapKbps <= 0)
            {
                return true;
            }

            if (_queue.Count == 0 && _availableBytes >= packet.Count)
            {
                _availableBytes -= packet.Count;
                return true;
            }

            if (_queue.Count >= MaxQueueCapacity)
            {
                packet.DropReason = PacketDropReason.ThrottleOverflow;
                return false;
            }

            _queue.Add(new QueuedPacket(packet.ConnectionId, packet.ChannelId, packet.Buffer, packet.Count, packet.Timestamp));
            return false;
        }

        public void DrainReady(double now, in DirectionalProfile profile, List<QueuedPacket> readyOutput, int maxCount)
        {
            if (_queue.Count == 0)
            {
                return;
            }

            if (profile.BitrateCapKbps <= 0)
            {
                int releaseCount = _queue.Count < maxCount ? _queue.Count : maxCount;
                for (int i = 0; i < releaseCount; i++)
                {
                    readyOutput.Add(_queue[i]);
                }
                _queue.RemoveRange(0, releaseCount);
                return;
            }

            Refill(now, profile.BitrateCapKbps);

            int released = 0;
            while (released < _queue.Count && released < maxCount)
            {
                QueuedPacket next = _queue[released];
                if (_availableBytes < next.Count)
                {
                    break;
                }

                _availableBytes -= next.Count;
                readyOutput.Add(next);
                released++;
            }

            if (released > 0)
            {
                _queue.RemoveRange(0, released);
            }
        }

        public void Clear()
        {
            for (int i = 0; i < _queue.Count; i++)
            {
                _bufferPool.Return(_queue[i].Buffer);
            }
            _queue.Clear();
            _initialized = false;
            _availableBytes = 0.0;
        }

        private void Refill(double now, int bitrateCapKbps)
        {
            double bytesPerSecond = bitrateCapKbps * 125.0;
            double maxBurst = Math.Max(bytesPerSecond * BurstWindowSeconds, MinBurstBytes);

            if (!_initialized)
            {
                _initialized = true;
                _lastRefillTime = now;
                _availableBytes = maxBurst;
                return;
            }

            double dt = now - _lastRefillTime;
            if (dt > 0.0)
            {
                _availableBytes = Math.Min(maxBurst, _availableBytes + dt * bytesPerSecond);
                _lastRefillTime = now;
            }
        }
    }
}
