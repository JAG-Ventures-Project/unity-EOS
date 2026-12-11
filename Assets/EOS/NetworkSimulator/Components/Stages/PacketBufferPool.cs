using System.Collections.Generic;

namespace NetworkSimulator
{
    internal sealed class PacketBufferPool
    {
        private const int MaxPerBucket = 64;
        private static readonly int[] BucketSizes = { 256, 1024, 4096, 16384, 65536 };

        private readonly Stack<byte[]>[] _buckets;

        public PacketBufferPool()
        {
            _buckets = new Stack<byte[]>[BucketSizes.Length];
            for (int i = 0; i < _buckets.Length; i++)
            {
                _buckets[i] = new Stack<byte[]>(16);
            }
        }

        public byte[] Rent(int minimumLength)
        {
            int bucketIndex = GetBucketIndex(minimumLength);
            if (bucketIndex >= 0)
            {
                Stack<byte[]> bucket = _buckets[bucketIndex];
                if (bucket.Count > 0)
                {
                    return bucket.Pop();
                }

                return new byte[BucketSizes[bucketIndex]];
            }

            return new byte[minimumLength];
        }

        public void Return(byte[] buffer)
        {
            if (buffer == null)
            {
                return;
            }

            int bucketIndex = GetExactBucketIndex(buffer.Length);
            if (bucketIndex >= 0 && _buckets[bucketIndex].Count < MaxPerBucket)
            {
                _buckets[bucketIndex].Push(buffer);
            }
        }

        public void Clear()
        {
            for (int i = 0; i < _buckets.Length; i++)
            {
                _buckets[i].Clear();
            }
        }

        private static int GetBucketIndex(int minimumLength)
        {
            for (int i = 0; i < BucketSizes.Length; i++)
            {
                if (minimumLength <= BucketSizes[i])
                {
                    return i;
                }
            }
            return -1;
        }

        private static int GetExactBucketIndex(int length)
        {
            for (int i = 0; i < BucketSizes.Length; i++)
            {
                if (length == BucketSizes[i])
                {
                    return i;
                }
            }
            return -1;
        }
    }
}
