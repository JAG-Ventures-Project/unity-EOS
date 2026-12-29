using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace EpicTransport
{
    public abstract class Common
    {
        private PacketReliability[] channels;
        private int internal_ch => channels.Length;

        protected enum InternalMessages : byte
        {
            CONNECT,
            ACCEPT_CONNECT,
            DISCONNECT
        }

        protected struct PacketKey
        {
            public ProductUserId productUserId;
            public byte channel;
        }

        private const string FriendSignalSocketName = "EOSFriendSignal";
        private const float FragmentTimeoutSeconds = 5.0f;
        private const float HealthLogIntervalSeconds = 5.0f;

        protected sealed class FragmentBuffer
        {
            public readonly List<Packet> Packets = new List<Packet>();
            public float CreatedTime;
        }

        private OnIncomingConnectionRequestCallback OnIncomingConnectionRequest;
        ulong incomingNotificationId = 0;
        private OnRemoteConnectionClosedCallback OnRemoteConnectionClosed;
        ulong outgoingNotificationId = 0;
        private OnPeerConnectionEstablishedCallback OnPeerConnectionEstablished;
        ulong establishedNotificationId = 0;
        private OnPeerConnectionInterruptedCallback OnPeerConnectionInterrupted;
        ulong interruptedNotificationId = 0;

        protected readonly EosTransport transport;

        protected List<string> deadSockets;
        public bool ignoreAllMessages = false;

        // Diagnostic traffic counters
        protected int diagTxPackets = 0;
        protected int diagRxPackets = 0;
        protected float diagLastRxTime = -1f;
        private float diagNextHealthLogTime = 0f;

        // Mapping from PacketKey to a List of FragmentBuffers
        protected Dictionary<PacketKey, List<FragmentBuffer>> incomingPackets = new Dictionary<PacketKey, List<FragmentBuffer>>();
        private readonly List<FragmentBuffer> _completedOrExpiredBuffers = new List<FragmentBuffer>();
        private readonly List<PacketKey> _keysToRemoveBuffer = new List<PacketKey>();
        private readonly byte[] _receiveBuffer = new byte[P2PInterface.MAX_PACKET_SIZE];
        private readonly ArraySegment<byte> _receiveSegment;
        private P2PInterface _p2pInterface;

        // Scratch SocketId used ONLY as the SDK's out-parameter. Its internal byte[] buffers are
        // overwritten on every ReceivePacket call, so it must NEVER be handed out to callers
        // (SocketId is a struct, copies share the same arrays -> clients would overwrite each other).
        private SocketId _receiveScratchSocketId;
        // Immutable per-socket-name SocketIds handed to callers (each owns its own byte[]s).
        private readonly Dictionary<string, SocketId> _socketIdCache = new Dictionary<string, SocketId>();
        private const int MaxCachedSocketIds = 128;
        private ReceivePacketOptions _receiveOptions = new ReceivePacketOptions
        {
            MaxDataSizeBytes = P2PInterface.MAX_PACKET_SIZE
        };

        protected Common(EosTransport transport)
        {
            _receiveSegment = new ArraySegment<byte>(_receiveBuffer);
            channels = transport.Channels;
            this.transport = transport;

            deadSockets = new List<string>();
            diagNextHealthLogTime = Time.unscaledTime + HealthLogIntervalSeconds;

            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p != null)
            {
                var addNotifyPeerConnectionRequestOptions = new AddNotifyPeerConnectionRequestOptions
                {
                    LocalUserId = EOSSDKComponent.LocalUserProductId,
                    SocketId = null
                };

                OnIncomingConnectionRequest += OnNewConnection;
                OnRemoteConnectionClosed += OnConnectFail;
                OnPeerConnectionEstablished += OnPeerEstablishedInternal;
                OnPeerConnectionInterrupted += OnPeerInterruptedInternal;

                incomingNotificationId = p2p.AddNotifyPeerConnectionRequest(ref addNotifyPeerConnectionRequestOptions,
                    null, OnIncomingConnectionRequest);

                var addNotifyPeerConnectionClosedOptions = new AddNotifyPeerConnectionClosedOptions
                {
                    LocalUserId = EOSSDKComponent.LocalUserProductId,
                    SocketId = null
                };

                outgoingNotificationId = p2p.AddNotifyPeerConnectionClosed(ref addNotifyPeerConnectionClosedOptions,
                    null, OnRemoteConnectionClosed);

                var addNotifyPeerConnectionEstablishedOptions = new AddNotifyPeerConnectionEstablishedOptions
                {
                    LocalUserId = EOSSDKComponent.LocalUserProductId,
                    SocketId = null
                };

                establishedNotificationId = p2p.AddNotifyPeerConnectionEstablished(ref addNotifyPeerConnectionEstablishedOptions,
                    null, OnPeerConnectionEstablished);

                var addNotifyPeerConnectionInterruptedOptions = new AddNotifyPeerConnectionInterruptedOptions
                {
                    LocalUserId = EOSSDKComponent.LocalUserProductId,
                    SocketId = null
                };

                interruptedNotificationId = p2p.AddNotifyPeerConnectionInterrupted(ref addNotifyPeerConnectionInterruptedOptions,
                    null, OnPeerConnectionInterrupted);

                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Initialized P2P notifications | LocalPUID={EOSSDKComponent.LocalUserProductIdString} | incomingId={incomingNotificationId}, closedId={outgoingNotificationId}, establishedId={establishedNotificationId}, interruptedId={interruptedNotificationId}");

                if (outgoingNotificationId == 0 || incomingNotificationId == 0)
                {
                    Debug.LogError("[EosTransport] Couldn't bind notifications with P2P interface");
                }
            }
            else
            {
                Debug.LogError("[EosTransport] GetP2PInterface() returned null during Common initialization.");
            }

            incomingPackets = new Dictionary<PacketKey, List<FragmentBuffer>>();
        }

        protected void Dispose()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Dispose() | deadSockets={deadSockets?.Count ?? 0}");

            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p != null)
            {
                if (incomingNotificationId != 0)
                {
                    p2p.RemoveNotifyPeerConnectionRequest(incomingNotificationId);
                    incomingNotificationId = 0;
                }
                if (outgoingNotificationId != 0)
                {
                    p2p.RemoveNotifyPeerConnectionClosed(outgoingNotificationId);
                    outgoingNotificationId = 0;
                }
                if (establishedNotificationId != 0)
                {
                    p2p.RemoveNotifyPeerConnectionEstablished(establishedNotificationId);
                    establishedNotificationId = 0;
                }
                if (interruptedNotificationId != 0)
                {
                    p2p.RemoveNotifyPeerConnectionInterrupted(interruptedNotificationId);
                    interruptedNotificationId = 0;
                }
            }

            _p2pInterface = null;
            _socketIdCache.Clear();
            incomingPackets.Clear();
            transport.ResetIgnoreMessagesAtStartUpTimer();
        }

        protected abstract void OnNewConnection(ref OnIncomingConnectionRequestInfo result);
        protected abstract bool IsTransportSocket(SocketId socketId, ProductUserId remoteId);

        protected virtual bool ShouldLogEstablishedSocket(SocketId socketId, ProductUserId remoteId) => false;
        protected virtual void OnPeerEstablished(ProductUserId remoteId, SocketId socketId, ConnectionEstablishedType connectionType, NetworkConnectionType networkType) { }

        protected static bool IsFriendSignalSocket(SocketId socketId)
        {
            return !string.IsNullOrEmpty(socketId.SocketName) &&
                   string.Equals(socketId.SocketName, FriendSignalSocketName, StringComparison.OrdinalIgnoreCase);
        }

        private void OnPeerEstablishedInternal(ref OnPeerConnectionEstablishedInfo result)
        {
            if (!result.SocketId.HasValue || IsFriendSignalSocket(result.SocketId.Value))
            {
                return;
            }

            bool isOurs = IsTransportSocket(result.SocketId.Value, result.RemoteUserId);
            if (!isOurs && !ShouldLogEstablishedSocket(result.SocketId.Value, result.RemoteUserId))
            {
                return;
            }

            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] EOS OnPeerConnectionEstablished | Remote={result.RemoteUserId}, Socket={result.SocketId.Value.SocketName}, IsTransportSocket={isOurs}, Type={result.ConnectionType}, Route={result.NetworkType}");
            OnPeerEstablished(result.RemoteUserId, result.SocketId.Value, result.ConnectionType, result.NetworkType);
        }

        private void OnPeerInterruptedInternal(ref OnPeerConnectionInterruptedInfo result)
        {
            if (!result.SocketId.HasValue || IsFriendSignalSocket(result.SocketId.Value))
            {
                return;
            }

            bool isOurs = IsTransportSocket(result.SocketId.Value, result.RemoteUserId);
            if (!isOurs)
            {
                return;
            }

            global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] EOS OnPeerConnectionInterrupted | Remote={result.RemoteUserId}, Socket={result.SocketId.Value.SocketName}");
        }

        private void OnConnectFail(ref OnRemoteConnectionClosedInfo result)
        {
            if (result.SocketId.HasValue && IsFriendSignalSocket(result.SocketId.Value))
            {
                return;
            }

            if (ignoreAllMessages)
            {
                return;
            }

            // Only process peer connection closed notifications that belong to this transport instance
            if (!result.SocketId.HasValue || !IsTransportSocket(result.SocketId.Value, result.RemoteUserId))
            {
                return;
            }

            global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] EOS OnRemoteConnectionClosed | Remote={result.RemoteUserId}, Socket={result.SocketId.Value.SocketName}, Reason={result.Reason}");
            OnConnectionFailed(result.RemoteUserId);
        }

        protected void SendInternal(ProductUserId target, SocketId socketId, InternalMessages type)
        {
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p == null)
            {
                Debug.LogError("[EosTransport] Cannot SendInternal: GetP2PInterface() returned null!");
                return;
            }

            if (target == null || !target.IsValid() || string.IsNullOrEmpty(socketId.SocketName))
            {
                return;
            }

            var sendOptions = new SendPacketOptions
            {
                AllowDelayedDelivery = true,
                Channel = (byte)internal_ch,
                Data = new ArraySegment<byte>(new byte[] { (byte)type }),
                LocalUserId = EOSSDKComponent.LocalUserProductId,
                Reliability = PacketReliability.ReliableOrdered,
                RemoteUserId = target,
                SocketId = socketId
            };
            Result result = p2p.SendPacket(ref sendOptions);

            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] SendInternal({type}) -> Target={target}, Socket={socketId.SocketName}, Ch={internal_ch}, Result={result}");

            if (result != Result.Success)
            {
                Debug.LogError($"[EosTransport] SendInternal({type}) to {target} failed: {result}");
            }
        }

        protected void Send(ProductUserId host, SocketId socketId, ArraySegment<byte> msgBuffer, byte channel)
        {
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p == null || host == null || !host.IsValid() || string.IsNullOrEmpty(socketId.SocketName)) return;

            PacketReliability reliability = channels[channel];
            bool isReliable = reliability == PacketReliability.ReliableOrdered || reliability == PacketReliability.ReliableUnordered;

            var sendOptions = new SendPacketOptions
            {
                AllowDelayedDelivery = isReliable,
                Channel = channel,
                Data = msgBuffer,
                LocalUserId = EOSSDKComponent.LocalUserProductId,
                Reliability = reliability,
                RemoteUserId = host,
                SocketId = socketId
            };
            Result result = p2p.SendPacket(ref sendOptions);
            diagTxPackets++;

            if (result != Result.Success)
            {
                global::EOS.Core.EOSSDKManager.LogConnectionError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Send failed ({result}) on ch={channel} to {host}");
            }
        }

        private bool Receive(out ProductUserId clientProductUserId, out SocketId socketId, out int bytesWritten, byte channel)
        {
            var p2p = _p2pInterface ?? (_p2pInterface = EOSSDKComponent.GetP2PInterface());
            if (p2p == null)
            {
                clientProductUserId = null;
                socketId = default;
                bytesWritten = 0;
                return false;
            }

            _receiveOptions.LocalUserId = EOSSDKComponent.LocalUserProductId;
            _receiveOptions.RequestedChannel = channel;
            clientProductUserId = null;
            Result result = p2p.ReceivePacket(ref _receiveOptions, ref clientProductUserId, ref _receiveScratchSocketId, out byte outChannel, _receiveSegment, out uint outBytesWritten);

            if (result == Result.Success)
            {
                // Never expose the scratch struct: resolve to a stable per-name SocketId instead.
                string name = _receiveScratchSocketId.SocketName;
                if (string.IsNullOrEmpty(name))
                {
                    socketId = default;
                }
                else
                {
                    if (!_socketIdCache.TryGetValue(name, out socketId))
                    {
                        if (_socketIdCache.Count >= MaxCachedSocketIds) _socketIdCache.Clear();
                        socketId = new SocketId { SocketName = name };
                        _socketIdCache[name] = socketId;
                    }
                }
                bytesWritten = (int)outBytesWritten;
                return true;
            }

            socketId = default;

            if (result != Result.NotFound)
            {
                global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] ReceivePacket(ch={channel}) returned: {result}");
            }

            bytesWritten = 0;
            clientProductUserId = null;
            return false;
        }

        protected virtual void CloseP2PSessionWithUser(ProductUserId clientUserID, SocketId socketId)
        {
            if (string.IsNullOrEmpty(socketId.SocketName))
            {
                return;
            }

            if (deadSockets != null && !deadSockets.Contains(socketId.SocketName))
            {
                deadSockets.Add(socketId.SocketName);
            }

            ClearIncomingPacketsForUser(clientUserID);

            var p2p = EOSSDKComponent.GetP2PInterface();
            var localUserId = EOSSDKComponent.LocalUserProductId;
            if (p2p != null && localUserId != null && localUserId.IsValid() && clientUserID != null && clientUserID.IsValid())
            {
                var closeOptions = new CloseConnectionOptions
                {
                    LocalUserId = localUserId,
                    RemoteUserId = clientUserID,
                    SocketId = socketId
                };
                Result res = p2p.CloseConnection(ref closeOptions);
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] CloseConnection(User={clientUserID}, Socket={socketId.SocketName}) -> {res}");
            }
        }

        /// <summary>
        /// Force-closes ALL EOS P2P sockets to a remote peer (SocketId = null) so EOS tears down
        /// a wedged underlying WebRTC/ICE/SCTP PeerConnection (e.g., shared with EOSFriendSignal)
        /// and negotiates a clean PeerConnection on the next SendPacket.
        /// </summary>
        protected void ResetPeerConnection(ProductUserId remoteUserId, SocketId currentSocketId)
        {
            if (!string.IsNullOrEmpty(currentSocketId.SocketName) && deadSockets != null && !deadSockets.Contains(currentSocketId.SocketName))
            {
                deadSockets.Add(currentSocketId.SocketName);
            }

            ClearIncomingPacketsForUser(remoteUserId);

            var p2p = EOSSDKComponent.GetP2PInterface();
            var localUserId = EOSSDKComponent.LocalUserProductId;
            if (p2p != null && localUserId != null && localUserId.IsValid() && remoteUserId != null && remoteUserId.IsValid())
            {
                var closeAllForPeerOptions = new CloseConnectionOptions
                {
                    LocalUserId = localUserId,
                    RemoteUserId = remoteUserId,
                    SocketId = null
                };
                Result res = p2p.CloseConnection(ref closeAllForPeerOptions);
                global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] ResetPeerConnection(User={remoteUserId}, SocketId=ALL) -> {res}");
            }
        }

        protected void ClearIncomingPacketsForUser(ProductUserId userId)
        {
            if (userId == null || incomingPackets.Count == 0) return;

            _keysToRemoveBuffer.Clear();
            foreach (PacketKey key in incomingPackets.Keys)
            {
                if (key.productUserId == userId)
                {
                    _keysToRemoveBuffer.Add(key);
                }
            }

            for (int i = 0; i < _keysToRemoveBuffer.Count; i++)
            {
                incomingPackets.Remove(_keysToRemoveBuffer[i]);
            }
        }

        protected void WaitForClose(ProductUserId clientUserID, SocketId socketId)
        {
            if (string.IsNullOrEmpty(socketId.SocketName))
            {
                return;
            }

            if (transport != null && transport.isActiveAndEnabled)
            {
                transport.StartCoroutine(DelayedClose(clientUserID, socketId));
            }
            else
            {
                CloseP2PSessionWithUser(clientUserID, socketId);
            }
        }

        private IEnumerator DelayedClose(ProductUserId clientUserID, SocketId socketId)
        {
            yield return null;
            CloseP2PSessionWithUser(clientUserID, socketId);
        }

        private void LogPeriodicHealthIfDue()
        {
            float now = Time.unscaledTime;
            if (now < diagNextHealthLogTime) return;
            diagNextHealthLogTime = now + HealthLogIntervalSeconds;

            string natStr = "Unknown";
            ulong inQ = 0, outQ = 0, inBytes = 0, outBytes = 0;
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p != null)
            {
                var natOpt = new GetNATTypeOptions();
                if (p2p.GetNATType(ref natOpt, out NATType nat) == Result.Success) natStr = nat.ToString();
                var qOpt = new GetPacketQueueInfoOptions();
                if (p2p.GetPacketQueueInfo(ref qOpt, out PacketQueueInfo qInfo) == Result.Success)
                {
                    inQ = qInfo.IncomingPacketQueueCurrentPacketCount;
                    outQ = qInfo.OutgoingPacketQueueCurrentPacketCount;
                    inBytes = qInfo.IncomingPacketQueueCurrentSizeBytes;
                    outBytes = qInfo.OutgoingPacketQueueCurrentSizeBytes;
                }
            }

            int incompleteFragGroups = 0;
            foreach (var kvp in incomingPackets) incompleteFragGroups += kvp.Value.Count;

            string silentStr = diagLastRxTime >= 0f ? $"{(now - diagLastRxTime):F1}s" : "never";
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Health | tx={diagTxPackets}, rx={diagRxPackets}, sinceLastRx={silentStr}, incompleteFrags={incompleteFragGroups}, NAT={natStr}, inQ={inQ}({inBytes}B), outQ={outQ}({outBytes}B)");
        }

        public void ReceiveData()
        {
            LogPeriodicHealthIfDue();

            try
            {
                // Internal Channel, no fragmentation here
                while (transport.enabled && Receive(out ProductUserId clientUserID, out SocketId socketId, out int internalBytes, (byte)internal_ch))
                {
                    if (IsFriendSignalSocket(socketId) || (!string.IsNullOrEmpty(socketId.SocketName) && deadSockets.Contains(socketId.SocketName)))
                    {
                        continue;
                    }

                    if (internalBytes == 1)
                    {
                        InternalMessages msgType = (InternalMessages)_receiveBuffer[0];
                        global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] ReceiveData(internal) | Type={msgType}, From={clientUserID}, Socket={socketId.SocketName}");
                        OnReceiveInternalData(msgType, clientUserID, socketId);
                        if (!transport.enabled || (!transport.ServerActive() && !transport.ClientActive()))
                        {
                            return;
                        }
                    }
                    else
                    {
                        global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Incorrect package length ({internalBytes}) on internal channel from {clientUserID}");
                    }
                }

                // Insert new packet at the correct location in the incoming queue
                for (int chNum = 0; chNum < channels.Length; chNum++)
                {
                    while (transport.enabled && Receive(out ProductUserId clientUserID, out SocketId socketId, out int bytesRead, (byte)chNum))
                    {
                        if (bytesRead < Packet.headerSize)
                        {
                            continue;
                        }

                        if (IsFriendSignalSocket(socketId) || !IsTransportSocket(socketId, clientUserID))
                        {
                            continue;
                        }

                        diagRxPackets++;
                        diagLastRxTime = Time.unscaledTime;

                        PacketKey incomingPacketKey = new PacketKey
                        {
                            productUserId = clientUserID,
                            channel = (byte)chNum
                        }
                ;

                        // Fast-path: single unfragmented packet. Header is read in place and the payload is
                        // handed over as a segment of _receiveBuffer (zero allocation). The segment is ONLY valid
                        // during the OnReceiveData call (consumers must copy; Mirror's Unbatcher and the
                        // NetworkSimulator both do). _receiveBuffer is overwritten by the next Receive().
                        if (BitConverter.ToInt32(_receiveBuffer, 4) == 0 && _receiveBuffer[8] != 1)
                        {
                            OnReceiveData(new ArraySegment<byte>(_receiveBuffer, Packet.headerSize, bytesRead - Packet.headerSize), clientUserID, chNum);
                            continue;
                        }

                        // Fragmented packets must be copied: they are stored until reassembly completes.
                        Packet packet = new Packet();
                        packet.FromBytes(_receiveBuffer, bytesRead);

                        if (!incomingPackets.TryGetValue(incomingPacketKey, out List<FragmentBuffer> packetGroups))
                        {
                            packetGroups = new List<FragmentBuffer>();
                            incomingPackets.Add(incomingPacketKey, packetGroups);
                        }

                        FragmentBuffer targetGroup = null;
                        for (int i = 0; i < packetGroups.Count; i++)
                        {
                            if (packetGroups[i].Packets.Count > 0 && packetGroups[i].Packets[0].id == packet.id)
                            {
                                targetGroup = packetGroups[i];
                                break;
                            }
                        }

                        if (targetGroup == null)
                        {
                            targetGroup = new FragmentBuffer { CreatedTime = Time.unscaledTime };
                            packetGroups.Add(targetGroup);
                        }

                        int insertionIndex = -1;
                        bool isDuplicate = false;
                        for (int i = 0; i < targetGroup.Packets.Count; i++)
                        {
                            if (targetGroup.Packets[i].fragment == packet.fragment)
                            {
                                isDuplicate = true;
                                break;
                            }
                            if (targetGroup.Packets[i].fragment > packet.fragment)
                            {
                                insertionIndex = i;
                                break;
                            }
                        }

                        if (isDuplicate)
                        {
                            continue;
                        }

                        if (insertionIndex >= 0)
                        {
                            targetGroup.Packets.Insert(insertionIndex, packet);
                        }
                        else
                        {
                            targetGroup.Packets.Add(packet);
                        }
                    }
                }

                // Find fully received packets and prune timed-out incomplete unreliable fragments
                float now = Time.unscaledTime;
                _completedOrExpiredBuffers.Clear();
                foreach (KeyValuePair<PacketKey, List<FragmentBuffer>> keyValuePair in incomingPackets)
                {
                    bool isUnreliable = channels[keyValuePair.Key.channel] == PacketReliability.UnreliableUnordered;
                    List<FragmentBuffer> groups = keyValuePair.Value;

                    for (int groupIdx = 0; groupIdx < groups.Count; groupIdx++)
                    {
                        FragmentBuffer group = groups[groupIdx];
                        bool packetReady = true;
                        int packetLength = 0;
                        for (int packetIdx = 0; packetIdx < group.Packets.Count; packetIdx++)
                        {
                            Packet tempPacket = group.Packets[packetIdx];
                            if (tempPacket.fragment != packetIdx || (packetIdx == group.Packets.Count - 1 && tempPacket.moreFragments))
                            {
                                packetReady = false;
                                break;
                            }
                            packetLength += tempPacket.data.Length;
                        }

                        if (packetReady)
                        {
                            byte[] data = new byte[packetLength];
                            int dataIndex = 0;

                            for (int packetIdx = 0; packetIdx < group.Packets.Count; packetIdx++)
                            {
                                Array.Copy(group.Packets[packetIdx].data, 0, data, dataIndex, group.Packets[packetIdx].data.Length);
                                dataIndex += group.Packets[packetIdx].data.Length;
                            }

                            OnReceiveData(new ArraySegment<byte>(data), keyValuePair.Key.productUserId, keyValuePair.Key.channel);
                            _completedOrExpiredBuffers.Add(group);
                        }
                        else if (isUnreliable && (now - group.CreatedTime) >= FragmentTimeoutSeconds)
                        {
                            _completedOrExpiredBuffers.Add(group);
                        }
                    }

                    for (int i = 0; i < _completedOrExpiredBuffers.Count; i++)
                    {
                        groups.Remove(_completedOrExpiredBuffers[i]);
                    }
                    _completedOrExpiredBuffers.Clear();
                }
            }
            catch (Exception e)
            {
                global::EOS.Core.EOSSDKManager.LogConnectionError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Exception in ReceiveData(): {e}");
                Debug.LogException(e);
            }
        }

        protected abstract void OnReceiveInternalData(InternalMessages type, ProductUserId clientUserID, SocketId socketId);
        // 'data' may point into a shared buffer and is only valid for the duration of the call.
        protected abstract void OnReceiveData(ArraySegment<byte> data, ProductUserId clientUserID, int channel);
        protected abstract void OnConnectionFailed(ProductUserId remoteId);
    }
}
