namespace NetworkSimulator
{
    internal sealed class BlackholeStage
    {
        public void Process(ref PacketContext packet, in DirectionalProfile profile)
        {
            if (profile.BlackholeEnabled)
            {
                packet.DropReason = PacketDropReason.Blackhole;
            }
        }
    }
}
