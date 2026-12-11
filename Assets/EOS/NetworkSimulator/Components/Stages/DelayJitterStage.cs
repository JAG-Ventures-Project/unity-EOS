using System;
using System.Collections.Generic;
using Mirror;

namespace NetworkSimulator
{
    internal sealed class DelayJitterStage
    {
        private const int MaxQueueCapacity = 512;

        private readonly List<QueuedPacket> _queue = new List<QueuedPacket>(64);
        private readonly Random _random = new Random();
        private readonly PacketBufferPool _bufferPool;

        private double _lastReliableReleaseTime;

        public int QueuedCount => _queue.Count;

        public DelayJitterStage(PacketBufferPool bufferPool)
        {
            _bufferPool = bufferPool;
        }

        public int Enqueue(
            int connectionId,
            int channelId,
            byte[] buffer,
            int count,
            double now,
            in DirectionalProfile profile,
            int activeLagSpikeMs,
            int extraPenaltyMs)
        {
            double jitterMs = profile.PacketJitterMs > 0
                ? (_random.NextDouble() * 2.0 - 1.0) * profile.PacketJitterMs
                : 0.0;

            double totalDelayMs = profile.PacketDelayMs + jitterMs + activeLagSpikeMs + extraPenaltyMs;
            if (totalDelayMs < 0.0)
            {
                totalDelayMs = 0.0;
            }

            if (totalDelayMs <= 0.0 && _queue.Count == 0)
            {
                return -1;
            }

            double releaseTime = now + (totalDelayMs * 0.001);
            if (channelId == Channels.Reliable)
            {
                if (releaseTime < _lastReliableReleaseTime)
                {
                    releaseTime = _lastReliableReleaseTime;
                }
                _lastReliableReleaseTime = releaseTime;
            }

            if (_queue.Count >= MaxQueueCapacity)
            {
                _bufferPool.Return(_queue[0].Buffer);
                _queue.RemoveAt(0);
            }

            _queue.Add(new QueuedPacket(connectionId, channelId, buffer, count, releaseTime));
            return (int)Math.Round(totalDelayMs);
        }

        public void DrainReady(double now, List<QueuedPacket> readyOutput, int maxCount)
        {
            int count = _queue.Count;
            if (count == 0)
            {
                return;
            }

            int released = 0;
            int writeIndex = 0;

            for (int i = 0; i < count; i++)
            {
                QueuedPacket item = _queue[i];
                if (released < maxCount && item.ReleaseTime <= now)
                {
                    readyOutput.Add(item);
                    released++;
                }
                else
                {
                    if (writeIndex != i)
                    {
                        _queue[writeIndex] = item;
                    }
                    writeIndex++;
                }
            }

            if (writeIndex < count)
            {
                _queue.RemoveRange(writeIndex, count - writeIndex);
            }
        }

        public void Clear()
        {
            for (int i = 0; i < _queue.Count; i++)
            {
                _bufferPool.Return(_queue[i].Buffer);
            }
            _queue.Clear();
            _lastReliableReleaseTime = 0.0;
        }
    }
}
