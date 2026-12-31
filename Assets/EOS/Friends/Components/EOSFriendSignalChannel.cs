using System;
using System.Collections.Generic;
using EOS.Auth;
using EOS.Core;
using System.Text;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using UnityEngine;
using UnityEngine.Assertions;

namespace EOS.Friends
{
    // peer-to-peer transport for friend signals (requests, accepts, declines, unfriending).
    // Operates over a dedicated EOS P2P socket and channel so it never conflicts with gameplay Mirror network traffic.
    public sealed class EOSFriendSignalChannel : IFriendSignalChannel
    {
        private const string SocketName = "EOSFriendSignal";
        private const byte SignalChannel = 250;
        private const int MaxPacketsPerTick = 16;
        private const float PendingHandshakeTimeoutShortSeconds = 12.0f;
        private const float PendingHandshakeTimeoutLongSeconds = 16.0f;
        private const float InterruptedRecoveryTimeoutSeconds = 5.0f;

        private readonly SocketId _socketId = new() { SocketName = SocketName };
        private readonly byte[] _receiveBuffer = new byte[P2PInterface.MAX_PACKET_SIZE];
        private readonly ArraySegment<byte> _receiveSegment;
        private readonly HashSet<string> _establishedPeers = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _pendingHandshakes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _interruptedPeers = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _expiredHandshakesBuffer = new();
        private ProductUserId _reusablePeerId = new();
        private SocketId _reusableSocketId = new();
        private ulong _incomingNotificationId;
        private ulong _establishedNotificationId;
        private ulong _interruptedNotificationId;
        private ulong _closedNotificationId;
        private bool _isActive;
        private P2PInterface _p2p;
        private ProductUserId _localPuid;
        private string _localPuidStr;
        private ReceivePacketOptions _receiveOptions;

        public bool IsActive => _isActive;

        public event Action<string, FriendSignal> OnSignalReceived;
        public event Action<string> OnSignalAcknowledged;
        public event Action<string> OnPeerDisconnected;

        public bool IsPeerConnected(string productUserId)
            => !string.IsNullOrEmpty(productUserId) && _establishedPeers.Contains(productUserId);

        public EOSFriendSignalChannel()
        {
            _receiveSegment = new ArraySegment<byte>(_receiveBuffer);
        }

        public void Start()
        {
            if (_isActive) return;

            _p2p = EOSSDKManager.PlatformInterface?.GetP2PInterface();
            _localPuid = ConnectManager.Instance?.LocalProductUserId;
            _localPuidStr = (_localPuid != null && _localPuid.IsValid()) ? _localPuid.ToString() : string.Empty;
            _establishedPeers.Clear();
            _pendingHandshakes.Clear();
            _interruptedPeers.Clear();
            try
            {
                var closeOptions = new CloseConnectionsOptions
                {
                    LocalUserId = _localPuid,
                    SocketId = _socketId
                };
                _p2p.CloseConnections(ref closeOptions);

                var relayOptions = new SetRelayControlOptions { RelayControl = RelayControl.AllowRelays };
                _p2p.SetRelayControl(ref relayOptions);

                var options = new AddNotifyPeerConnectionRequestOptions
                {
                    LocalUserId = _localPuid,
                    SocketId = _socketId
                };
                _incomingNotificationId = _p2p.AddNotifyPeerConnectionRequest(ref options, this, OnIncomingPeerConnection);
                _isActive = _incomingNotificationId != 0;

                if (_isActive)
                {
                    var establishedOptions = new AddNotifyPeerConnectionEstablishedOptions
                    {
                        LocalUserId = _localPuid,
                        SocketId = _socketId
                    };
                    _establishedNotificationId = _p2p.AddNotifyPeerConnectionEstablished(ref establishedOptions, this, OnPeerConnectionEstablished);

                    var interruptedOptions = new AddNotifyPeerConnectionInterruptedOptions
                    {
                        LocalUserId = _localPuid,
                        SocketId = _socketId
                    };
                    _interruptedNotificationId = _p2p.AddNotifyPeerConnectionInterrupted(ref interruptedOptions, this, OnPeerConnectionInterrupted);

                    var closedOptions = new AddNotifyPeerConnectionClosedOptions
                    {
                        LocalUserId = _localPuid,
                        SocketId = _socketId
                    };
                    _closedNotificationId = _p2p.AddNotifyPeerConnectionClosed(ref closedOptions, this, OnPeerConnectionClosed);

                    _receiveOptions = new ReceivePacketOptions
                    {
                        LocalUserId = _localPuid,
                        MaxDataSizeBytes = P2PInterface.MAX_PACKET_SIZE,
                        RequestedChannel = SignalChannel
                    };
                }
                else
                {
                    Debug.LogWarning("[EOSFriendSignalChannel] AddNotifyPeerConnectionRequest returned invalid notification ID.");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[EOSFriendSignalChannel] Failed to register connection notify: {ex.Message}");
                _isActive = false;
            }
        }

        public void Stop()
        {
            if (!_isActive) return;

            if (_incomingNotificationId != 0)
            {
                try
                {
                    _p2p.RemoveNotifyPeerConnectionRequest(_incomingNotificationId);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[EOSFriendSignalChannel] Error unregistering notify: {ex.Message}");
                }
            }

            if (_establishedNotificationId != 0)
            {
                try
                {
                    _p2p.RemoveNotifyPeerConnectionEstablished(_establishedNotificationId);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[EOSFriendSignalChannel] Error unregistering established notify: {ex.Message}");
                }
            }

            if (_interruptedNotificationId != 0)
            {
                try
                {
                    _p2p.RemoveNotifyPeerConnectionInterrupted(_interruptedNotificationId);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[EOSFriendSignalChannel] Error unregistering interrupted notify: {ex.Message}");
                }
            }

            if (_closedNotificationId != 0)
            {
                try
                {
                    _p2p.RemoveNotifyPeerConnectionClosed(_closedNotificationId);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[EOSFriendSignalChannel] Error unregistering closed notify: {ex.Message}");
                }
            }

            if (_p2p != null && _localPuid != null && _localPuid.IsValid())
            {
                try
                {
                    var closeOptions = new CloseConnectionsOptions
                    {
                        LocalUserId = _localPuid,
                        SocketId = _socketId
                    };
                    _p2p.CloseConnections(ref closeOptions);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[EOSFriendSignalChannel] Error closing signal connections: {ex.Message}");
                }
            }

            _incomingNotificationId = 0;
            _establishedNotificationId = 0;
            _interruptedNotificationId = 0;
            _closedNotificationId = 0;
            _isActive = false;
            _receiveOptions = default;
            _p2p = null;
            _localPuid = null;
            _localPuidStr = null;
            _establishedPeers.Clear();
            _pendingHandshakes.Clear();
            _interruptedPeers.Clear();
        }

        // AI Implementation Sending Signals
        public void Send(string targetProductUserId, FriendSignal signal)
        {
            Assert.IsFalse(string.IsNullOrEmpty(targetProductUserId), "[EOSFriendSignalChannel] Target PUID must not be empty.");
            Assert.IsNotNull(signal, "[EOSFriendSignalChannel] Signal must not be null.");

            if (!_isActive)
            {
                Start();
            }

            if (_localPuid == null || _p2p == null)
            {
                Debug.LogWarning("[EOSFriendSignalChannel] Cannot send signal: EOS P2P not ready.");
                return;
            }

            ProductUserId targetPuid = ProductUserId.FromString(targetProductUserId);
            if (targetPuid == null || !targetPuid.IsValid())
            {
                Debug.LogWarning($"[EOSFriendSignalChannel] Cannot send signal: Invalid target PUID '{targetProductUserId}'.");
                return;
            }

            string json = JsonUtility.ToJson(signal);
            byte[] bytes = Encoding.UTF8.GetBytes(json);

            bool isPresenceHeartbeat =
                (signal.type == FriendSignalType.PresencePing || signal.type == FriendSignalType.PresencePong) &&
                signal.presenceState != (int)FriendPresenceState.Offline;

            // Avoid piling duplicate PresencePing packets into EOS's outgoing queue while a handshake is already pending.
            if (isPresenceHeartbeat &&
                !_establishedPeers.Contains(targetProductUserId) &&
                _pendingHandshakes.ContainsKey(targetProductUserId))
            {
                EOSSDKManager.LogConnection($"[FRIENDS-TRACE][{DateTime.Now:HH:mm:ss.fff}] SKIP {signal.type} (handshake pending) | Sender='{EOSSDKManager.LocalDisplayName ?? "Player"}' -> Receiver='{ResolvePeerName(targetProductUserId)}'");
                return;
            }

            try
            {
                var options = new SendPacketOptions
                {
                    LocalUserId = _localPuid,
                    RemoteUserId = targetPuid,
                    SocketId = _socketId,
                    Channel = SignalChannel,
                    Reliability = isPresenceHeartbeat ? PacketReliability.UnreliableUnordered : PacketReliability.ReliableOrdered,
                    AllowDelayedDelivery = true,
                    Data = new ArraySegment<byte>(bytes)
                };

                Result result = _p2p.SendPacket(ref options);
                if (result != Result.Success)
                {
                    EOSSDKManager.LogConnectionWarning($"[FRIENDS-TRACE][{DateTime.Now:HH:mm:ss.fff}] SendPacket FAILED ({result}) | Type={signal.type} | Sender='{EOSSDKManager.LocalDisplayName ?? "Player"}' -> Receiver='{ResolvePeerName(targetProductUserId)}'");
                }
                else if (!_establishedPeers.Contains(targetProductUserId) && !_pendingHandshakes.ContainsKey(targetProductUserId))
                {
                    float timeout = GetHandshakeTimeout(targetProductUserId);
                    _pendingHandshakes[targetProductUserId] = Time.unscaledTime + timeout;
                    EOSSDKManager.LogConnection($"[FRIENDS-TRACE][{DateTime.Now:HH:mm:ss.fff}] Handshake STARTED (timeout={timeout:F1}s) | Type={signal.type} | Sender='{EOSSDKManager.LocalDisplayName ?? "Player"}' -> Receiver='{ResolvePeerName(targetProductUserId)}'");
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[EOSFriendSignalChannel] Exception in Send: {ex.Message}");
            }
        }

        private static string ResolvePeerName(string puid)
        {
            if (string.IsNullOrEmpty(puid)) return "Unknown";
            if (FriendsManager.HasInstance)
            {
                var friends = FriendsManager.Instance.AllFriends;
                for (int i = 0; i < friends.Count; i++)
                {
                    if (string.Equals(friends[i].ProductUserId, puid, StringComparison.OrdinalIgnoreCase) &&
                        !string.IsNullOrWhiteSpace(friends[i].DisplayName))
                    {
                        return friends[i].DisplayName;
                    }
                }
            }
            return puid;
        }

        public void ClosePeer(string targetProductUserId)
        {

            _establishedPeers.Remove(targetProductUserId);
            _pendingHandshakes.Remove(targetProductUserId);
            _interruptedPeers.Remove(targetProductUserId);


            ProductUserId targetPuid = ProductUserId.FromString(targetProductUserId);
            if (targetPuid == null || !targetPuid.IsValid())
            {
                return;
            }

            try
            {
                var closeOptions = new CloseConnectionOptions
                {
                    LocalUserId = _localPuid,
                    RemoteUserId = targetPuid,
                    SocketId = _socketId
                };
                _p2p.CloseConnection(ref closeOptions);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EOSFriendSignalChannel] ClosePeer exception: {ex.Message}");
            }
        }

        public void Tick()
        {
            // Don't ever add if check here . and don't remove this line
            int processed = 0;
            while (processed < MaxPacketsPerTick)
            {
                Result result;
                uint bytesWritten;

                try
                {
                    result = _p2p.ReceivePacket(ref _receiveOptions, ref _reusablePeerId, ref _reusableSocketId, out byte outChannel, _receiveSegment, out bytesWritten);
                }
                catch (Exception ex)
                {
                    Debug.LogError($"[EOSFriendSignalChannel] Exception in ReceivePacket: {ex.Message}");
                    break;
                }

                if (result != Result.Success || bytesWritten == 0)
                {
                    if (result != Result.NotFound && result != Result.Success)
                    {
                        Debug.LogWarning($"[EOSFriendSignalChannel] ReceivePacket failed: {result}");
                    }
                    break;
                }

                processed++;
                ProcessPacket(_reusablePeerId, _receiveBuffer, (int)bytesWritten);
            }

            AbortStaleHandshakes();
        }

        private void AbortStaleHandshakes()
        {
            if (_pendingHandshakes.Count == 0 && _interruptedPeers.Count == 0)
            {
                return;
            }

            float now = Time.unscaledTime;
            _expiredHandshakesBuffer.Clear();
            foreach (KeyValuePair<string, float> kvp in _pendingHandshakes)
            {
                if (now >= kvp.Value)
                {
                    _expiredHandshakesBuffer.Add(kvp.Key);
                }
            }

            foreach (KeyValuePair<string, float> kvp in _interruptedPeers)
            {
                if (now >= kvp.Value && !_expiredHandshakesBuffer.Contains(kvp.Key))
                {
                    _expiredHandshakesBuffer.Add(kvp.Key);
                }
            }

            for (int i = 0; i < _expiredHandshakesBuffer.Count; i++)
            {
                ClosePeer(_expiredHandshakesBuffer[i]);
            }
        }

        private float GetHandshakeTimeout(string targetProductUserId)
        {
            // Deterministic tie-breaker so two clients launching simultaneously never abort in lockstep.
            return string.Compare(_localPuidStr, targetProductUserId, StringComparison.OrdinalIgnoreCase) < 0
                ? PendingHandshakeTimeoutShortSeconds
                : PendingHandshakeTimeoutLongSeconds;
        }

        // AI Implementation for processing incoming packets and responding with acknowledgment
        private void ProcessPacket(ProductUserId remoteUserId, byte[] data, int count)
        {
            try
            {
                string json = Encoding.UTF8.GetString(data, 0, count);
                FriendSignal signal = JsonUtility.FromJson<FriendSignal>(json);
                if (signal == null) return;

                string senderPuid = remoteUserId.ToString();

                if (signal.type == FriendSignalType.Ack)
                {
                    OnSignalAcknowledged?.Invoke(signal.id);
                }
                else
                {
                    OnSignalReceived?.Invoke(senderPuid, signal);
                    if (signal.type != FriendSignalType.PresencePing && signal.type != FriendSignalType.PresencePong)
                    {
                        SendAck(senderPuid, signal.id);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EOSFriendSignalChannel] Failed to process packet: {ex.Message}");
            }
        }

        private void SendAck(string targetProductUserId, string originalSignalId)
        {
            var ack = new FriendSignal
            {
                id = originalSignalId,
                type = FriendSignalType.Ack,
                senderName = string.Empty,
                senderPlatform = 0,
                targetPuid = targetProductUserId,
                createdTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
            Send(targetProductUserId, ack);
        }

        private static void OnIncomingPeerConnection(ref OnIncomingConnectionRequestInfo info)
        {
            if (info.ClientData is not EOSFriendSignalChannel channel || !channel._isActive) return;
            if (!info.SocketId.HasValue || info.SocketId.Value.SocketName != SocketName) return;
            if (channel._p2p == null || channel._localPuid == null) return;

            try
            {
                var options = new AcceptConnectionOptions
                {
                    LocalUserId = channel._localPuid,
                    RemoteUserId = info.RemoteUserId,
                    SocketId = info.SocketId
                };
                Result result = channel._p2p.AcceptConnection(ref options);
                if (result != Result.Success)
                {
                    Debug.LogWarning($"[EOSFriendSignalChannel] AcceptConnection result: {result}");
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EOSFriendSignalChannel] AcceptConnection exception: {ex.Message}");
            }
        }

        private static void OnPeerConnectionEstablished(ref OnPeerConnectionEstablishedInfo info)
        {
            if (info.ClientData is not EOSFriendSignalChannel channel || !channel._isActive) return;
            if (!info.SocketId.HasValue || info.SocketId.Value.SocketName != SocketName) return;
            if (info.RemoteUserId == null || !info.RemoteUserId.IsValid()) return;

            string peerPuid = info.RemoteUserId.ToString();
            channel._pendingHandshakes.Remove(peerPuid);
            channel._interruptedPeers.Remove(peerPuid);
            channel._establishedPeers.Add(peerPuid);
        }

        private static void OnPeerConnectionInterrupted(ref OnPeerConnectionInterruptedInfo info)
        {
            if (info.ClientData is not EOSFriendSignalChannel channel || !channel._isActive) return;
            if (!info.SocketId.HasValue || info.SocketId.Value.SocketName != SocketName) return;
            if (info.RemoteUserId == null || !info.RemoteUserId.IsValid()) return;

            string peerPuid = info.RemoteUserId.ToString();
            if (!channel._interruptedPeers.ContainsKey(peerPuid))
            {
                channel._interruptedPeers[peerPuid] = Time.unscaledTime + InterruptedRecoveryTimeoutSeconds;
            }
        }

        private static void OnPeerConnectionClosed(ref OnRemoteConnectionClosedInfo info)
        {
            if (info.ClientData is not EOSFriendSignalChannel channel || !channel._isActive) return;
            if (!info.SocketId.HasValue || info.SocketId.Value.SocketName != SocketName) return;

            string peerPuid = (info.RemoteUserId != null && info.RemoteUserId.IsValid())
                ? info.RemoteUserId.ToString()
                : null;
            bool wasEstablished = false;
            if (!string.IsNullOrEmpty(peerPuid))
            {
                wasEstablished = channel._establishedPeers.Remove(peerPuid);
                channel._pendingHandshakes.Remove(peerPuid);
                channel._interruptedPeers.Remove(peerPuid);
            }

            if (wasEstablished && info.Reason == ConnectionClosedReason.ClosedByPeer)
            {
                channel.OnPeerDisconnected?.Invoke(peerPuid);
            }

            if (info.Reason != ConnectionClosedReason.ClosedByLocalUser &&
                info.Reason != ConnectionClosedReason.ClosedByPeer &&
                info.Reason != ConnectionClosedReason.TimedOut)
            {
                Debug.LogWarning($"[EOSFriendSignalChannel] P2P connection closed for {info.RemoteUserId}: {info.Reason}");
            }
        }
    }
}
