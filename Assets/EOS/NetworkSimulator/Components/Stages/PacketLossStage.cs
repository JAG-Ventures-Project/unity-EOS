using System;
using Mirror;

namespace NetworkSimulator
{
    internal sealed class PacketLossStage
    {
        private readonly Random _random = new Random();
        private int _packetCounter;
        private bool _inBadState;

        public void Reset()
        {
            _packetCounter = 0;
            _inBadState = false;
        }

        public bool Process(ref PacketContext packet, in DirectionalProfile profile)
        {
            _packetCounter++;

            PacketDropReason reason = PacketDropReason.None;
            if (profile.PacketLossInterval > 0 && (_packetCounter % profile.PacketLossInterval) == 0)
            {
                reason = PacketDropReason.IntervalLoss;
            }
            else if (profile.PacketLossPercent > 0f && (_random.NextDouble() * 100.0) < profile.PacketLossPercent)
            {
                reason = PacketDropReason.RandomLoss;
            }
            else if (profile.GilbertElliottEnabled && ShouldDrop(profile.GoodToBadProb, profile.BadToGoodProb, profile.GoodStateLoss, profile.BadStateLoss))
            {
                reason = PacketDropReason.Gilbert_ElliottLoss;
            }

            if (reason == PacketDropReason.None)
            {
                return false;
            }

            if (packet.ChannelId == Channels.Unreliable)
            {
                packet.DropReason = reason;
                return false;
            }

            return true;
        }

        private bool ShouldDrop(double p, double r, double goodLoss, double badLoss)
        {
            if (_inBadState)
            {
                if (_random.NextDouble() < r) _inBadState = false; // B -> G
            }
            else
            {
                if (_random.NextDouble() < p) _inBadState = true;  // G -> B
            }

            double dropProb = _inBadState ? badLoss : goodLoss;
            return _random.NextDouble() < dropProb;
        }
    }
}
