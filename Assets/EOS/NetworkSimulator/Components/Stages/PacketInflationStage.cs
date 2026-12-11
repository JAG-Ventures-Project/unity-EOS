using System;

namespace NetworkSimulator
{
    internal sealed class PacketInflationStage
    {
        private const byte Magic0 = 0xE5;
        private const byte Magic1 = 0x51;
        private const int HeaderSize = 4;
        private const byte PadByte = 0xAA;

        private readonly PacketBufferPool _bufferPool;

        public PacketInflationStage(PacketBufferPool bufferPool)
        {
            _bufferPool = bufferPool;
        }

        public int Inflate(ref PacketContext packet, in DirectionalProfile profile, int maxPacketSize)
        {
            if (profile.PacketInflationBytes <= 0)
            {
                return 0;
            }

            int originalCount = packet.Count;
            if (originalCount > ushort.MaxValue)
            {
                return 0;
            }

            int desiredSize = originalCount + HeaderSize + profile.PacketInflationBytes;
            int targetSize = maxPacketSize > 0 && desiredSize > maxPacketSize ? maxPacketSize : desiredSize;
            if (targetSize <= originalCount + HeaderSize)
            {
                return 0;
            }

            byte[] inflated = _bufferPool.Rent(targetSize);
            inflated[0] = Magic0;
            inflated[1] = Magic1;
            inflated[2] = (byte)(originalCount & 0xFF);
            inflated[3] = (byte)((originalCount >> 8) & 0xFF);

            Buffer.BlockCopy(packet.Buffer, 0, inflated, HeaderSize, originalCount);

            int padStart = HeaderSize + originalCount;
            for (int i = padStart; i < targetSize; i++)
            {
                inflated[i] = PadByte;
            }

            _bufferPool.Return(packet.Buffer);
            packet.Buffer = inflated;
            packet.Count = targetSize;

            return targetSize - originalCount;
        }

        public void Strip(ref PacketContext packet)
        {
            if (packet.Count < HeaderSize)
            {
                return;
            }

            byte[] buf = packet.Buffer;
            if (buf[0] != Magic0 || buf[1] != Magic1)
            {
                return;
            }

            int originalCount = buf[2] | (buf[3] << 8);
            if (originalCount < 0 || originalCount > packet.Count - HeaderSize)
            {
                return;
            }

            Buffer.BlockCopy(buf, HeaderSize, buf, 0, originalCount);
            packet.Count = originalCount;
        }
    }
}
