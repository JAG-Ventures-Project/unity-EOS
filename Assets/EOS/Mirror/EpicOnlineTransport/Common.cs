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
        private const float HealthLogIntervalSeconds = 5.0f;

        private OnIncomingConnectionRequestCallback OnIncomingConnectionRequest;
        ulong incomingNotificationId = 0;
        private OnRemoteConnectionClosedCallback OnRemoteConnectionClosed;
        ulong outgoingNotificationId = 0;
        // Read-only diagnostic callbacks (zero behavior change) to observe EOS P2P established/interrupted events in builds.
        private OnPeerConnectionEstablishedCallback OnPeerConnectionEstablished;
        ulong establishedNotificationId = 0;
        private OnPeerConnectionInterruptedCallback OnPeerConnectionInterrupted;
        ulong interruptedNotificationId = 0;

        protected readonly EosTransport transport;

        protected List<string> deadSockets;
        public bool ignoreAllMessages = false;

        // Diagnostic traffic counters (read-only observation)
        protected int diagTxPackets = 0;
        protected int diagRxPackets = 0;
        protected float diagLastRxTime = -1f;
        private float diagNextHealthLogTime = 0f;

        // Mapping from PacketKey to a List of Packet Lists (OLD CODE RESTORED)
        protected Dictionary<PacketKey, List<List<Packet>>> incomingPackets = new Dictionary<PacketKey, List<List<Packet>>>();
        private readonly List<List<Packet>> _emptyPacketLists = new List<List<Packet>>();
        private readonly byte[] _receiveBuffer = new byte[P2PInterface.MAX_PACKET_SIZE];
        private readonly ArraySegment<byte> _receiveSegment;

        /* [NEW FIX COMMENTED OUT] Fragment expiry wrapper & buffer cleanup
        private const float FragmentTimeoutSeconds = 5.0f;
        protected sealed class FragmentBuffer
        {
            public readonly List<Packet> Packets = new List<Packet>();
            public float CreatedTime;
        }
        protected Dictionary<PacketKey, List<FragmentBuffer>> incomingPackets = new Dictionary<PacketKey, List<FragmentBuffer>>();
        private readonly List<FragmentBuffer> _completedOrExpiredBuffers = new List<FragmentBuffer>();
        private readonly List<PacketKey> _keysToRemoveBuffer = new List<PacketKey>();
        */

        protected Common(EosTransport transport)
        {
            _receiveSegment = new ArraySegment<byte>(_receiveBuffer);
            channels = transport.Channels;

            deadSockets = new List<string>();
            diagNextHealthLogTime = Time.unscaledTime + HealthLogIntervalSeconds;

            var addNotifyPeerConnectionRequestOptions = new AddNotifyPeerConnectionRequestOptions
            {
                LocalUserId = EOSSDKComponent.LocalUserProductId,
                SocketId = null
            };

            OnIncomingConnectionRequest += OnNewConnection;
            OnRemoteConnectionClosed += OnConnectFail;
            OnPeerConnectionEstablished += OnPeerEstablishedDiag;
            OnPeerConnectionInterrupted += OnPeerInterruptedDiag;

            var p2p = EOSSDKComponent.GetP2PInterface();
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

            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Initialized Common P2P notifications | LocalPUID={EOSSDKComponent.LocalUserProductIdString} | incomingId={incomingNotificationId}, closedId={outgoingNotificationId}, establishedId={establishedNotificationId}, interruptedId={interruptedNotificationId}");

            if (outgoingNotificationId == 0 || incomingNotificationId == 0)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Couldn't bind notifications with P2P interface");
            }

            incomingPackets = new Dictionary<PacketKey, List<List<Packet>>>();

            this.transport = transport;
        }

        protected void Dispose()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Dispose() called | incomingId={incomingNotificationId}, closedId={outgoingNotificationId}, establishedId={establishedNotificationId}, interruptedId={interruptedNotificationId}, deadSocketsCount={deadSockets?.Count ?? 0}");

            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p != null)
            {
                p2p.RemoveNotifyPeerConnectionRequest(incomingNotificationId);
                p2p.RemoveNotifyPeerConnectionClosed(outgoingNotificationId);
                if (establishedNotificationId != 0) p2p.RemoveNotifyPeerConnectionEstablished(establishedNotificationId);
                if (interruptedNotificationId != 0) p2p.RemoveNotifyPeerConnectionInterrupted(interruptedNotificationId);
            }

            transport.ResetIgnoreMessagesAtStartUpTimer();
        }

        protected abstract void OnNewConnection(ref OnIncomingConnectionRequestInfo result);
        protected abstract bool IsTransportSocket(SocketId socketId, ProductUserId remoteId);

        protected static bool IsFriendSignalSocket(SocketId socketId)
        {
            return !string.IsNullOrEmpty(socketId.SocketName) &&
                   string.Equals(socketId.SocketName, FriendSignalSocketName, StringComparison.OrdinalIgnoreCase);
        }

        private void OnPeerEstablishedDiag(ref OnPeerConnectionEstablishedInfo result)
        {
            if (result.SocketId.HasValue && IsFriendSignalSocket(result.SocketId.Value))
            {
                return;
            }

            string sockName = result.SocketId.HasValue ? (string)result.SocketId.Value.SocketName : "<null>";
            bool isOurs = result.SocketId.HasValue && IsTransportSocket(result.SocketId.Value, result.RemoteUserId);
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] EOS OnPeerConnectionEstablished | Remote={result.RemoteUserId}, Socket={sockName}, IsTransportSocket={isOurs}, Type={result.ConnectionType}, Route={result.NetworkType}, ignoreAllMessages={ignoreAllMessages}");
        }

        private void OnPeerInterruptedDiag(ref OnPeerConnectionInterruptedInfo result)
        {
            if (result.SocketId.HasValue && IsFriendSignalSocket(result.SocketId.Value))
            {
                return;
            }

            string sockName = result.SocketId.HasValue ? (string)result.SocketId.Value.SocketName : "<null>";
            bool isOurs = result.SocketId.HasValue && IsTransportSocket(result.SocketId.Value, result.RemoteUserId);
            Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] EOS OnPeerConnectionInterrupted | Remote={result.RemoteUserId}, Socket={sockName}, IsTransportSocket={isOurs}, ignoreAllMessages={ignoreAllMessages}");
        }

        private void OnConnectFail(ref OnRemoteConnectionClosedInfo result)
        {
            if (result.SocketId.HasValue && IsFriendSignalSocket(result.SocketId.Value))
            {
                return;
            }

            string sockName = result.SocketId.HasValue ? (string)result.SocketId.Value.SocketName : "<null>";
            bool isOurs = result.SocketId.HasValue && IsTransportSocket(result.SocketId.Value, result.RemoteUserId);
            Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] EOS OnRemoteConnectionClosed | Remote={result.RemoteUserId}, Socket={sockName}, Reason={result.Reason}, ignoreAllMessages={ignoreAllMessages}, IsTransportSocket={isOurs}");

            if (ignoreAllMessages)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] OnRemoteConnectionClosed IGNORED because ignoreAllMessages=true!");
                return;
            }

            // Only process peer connection closed notifications that belong to this transport instance
            if (!result.SocketId.HasValue || !isOurs)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] OnRemoteConnectionClosed IGNORED because IsTransportSocket=false (Socket={sockName})");
                return;
            }

            OnConnectionFailed(result.RemoteUserId);

            Debug.LogWarning($"[EosTransport] Peer connection closed for {result.RemoteUserId} (Socket: {result.SocketId.Value.SocketName}, Reason: {result.Reason})");
        }

        protected void SendInternal(ProductUserId target, SocketId socketId, InternalMessages type)
        {
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p == null)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Cannot SendInternal({type}): GetP2PInterface() returned null!");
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

            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] SendInternal({type}) -> Target={target}, Socket={socketId.SocketName}, Ch={internal_ch}, Result={result}");

            if (result != Result.Success)
            {
                Debug.LogError($"[EosTransport] SendInternal({type}) to {target} failed: {result}");
            }
        }

        protected void Send(ProductUserId host, SocketId socketId, byte[] msgBuffer, byte channel)
        {
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p == null)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Send() aborted: GetP2PInterface() is null");
                return;
            }

            /* [NEW FIX COMMENTED OUT] AllowDelayedDelivery = false on unreliable channels
            PacketReliability reliability = channels[channel];
            bool isReliable = reliability == PacketReliability.ReliableOrdered || reliability == PacketReliability.ReliableUnordered;
            */

            var sendOptions = new SendPacketOptions
            {
                AllowDelayedDelivery = true,
                Channel = channel,
                Data = new ArraySegment<byte>(msgBuffer),
                LocalUserId = EOSSDKComponent.LocalUserProductId,
                Reliability = channels[channel],
                RemoteUserId = host,
                SocketId = socketId
            };
            Result result = p2p.SendPacket(ref sendOptions);
            diagTxPackets++;

            if (result != Result.Success)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Send failed {result} | Target={host}, Socket={socketId.SocketName}, Ch={channel}, Bytes={msgBuffer?.Length ?? 0}");
            }
        }

        private bool Receive(out ProductUserId clientProductUserId, out SocketId socketId, out int bytesWritten, byte channel)
        {
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p == null)
            {
                clientProductUserId = null;
                socketId = default;
                bytesWritten = 0;
                return false;
            }

            var receiveOptions = new ReceivePacketOptions
            {
                LocalUserId = EOSSDKComponent.LocalUserProductId,
                MaxDataSizeBytes = P2PInterface.MAX_PACKET_SIZE,
                RequestedChannel = channel
            };
            clientProductUserId = null;
            socketId = default;
            Result result = p2p.ReceivePacket(ref receiveOptions, ref clientProductUserId, ref socketId, out byte outChannel, _receiveSegment, out uint outBytesWritten);

            if (result == Result.Success)
            {
                bytesWritten = (int)outBytesWritten;
                return true;
            }

            if (result != Result.NotFound)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] ReceivePacket(ch={channel}) returned non-NotFound error: {result}");
            }

            bytesWritten = 0;
            clientProductUserId = null;
            return false;
        }

        protected virtual void CloseP2PSessionWithUser(ProductUserId clientUserID, SocketId socketId)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] CloseP2PSessionWithUser(OLD: deadSockets-only) | User={clientUserID}, Socket={socketId.SocketName}, ignoreAllMessages={ignoreAllMessages}");

            if (string.IsNullOrEmpty(socketId.SocketName))
            {
                Debug.LogWarning("Socket ID == null | " + ignoreAllMessages);
                return;
            }

            if (deadSockets == null)
            {
                Debug.LogWarning("DeadSockets == null");
                return;
            }

            if (deadSockets.Contains(socketId.SocketName))
            {
                return;
            }
            else
            {
                deadSockets.Add(socketId.SocketName);
            }

            /* [NEW FIX COMMENTED OUT] Real P2PInterface.CloseConnection + incoming packet cleanup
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
                p2p.CloseConnection(ref closeOptions);
            }
            */
        }

        protected void WaitForClose(ProductUserId clientUserID, SocketId socketId)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] WaitForClose scheduled | User={clientUserID}, Socket={socketId.SocketName}");
            transport.StartCoroutine(DelayedClose(clientUserID, socketId));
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
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Health | tx={diagTxPackets}, rx={diagRxPackets}, sinceLastRx={silentStr}, ignoreAll={ignoreAllMessages}, incompleteFrags={incompleteFragGroups}, NAT={natStr}, inQ={inQ}({inBytes}B), outQ={outQ}({outBytes}B)");
        }

        public void ReceiveData()
        {
            LogPeriodicHealthIfDue();

            try
            {
                // Internal Channel, no fragmentation here
                while (transport.enabled && Receive(out ProductUserId clientUserID, out SocketId socketId, out int internalBytes, (byte)internal_ch))
                {
                    if (internalBytes == 1)
                    {
                        InternalMessages msgType = (InternalMessages)_receiveBuffer[0];
                        Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] ReceiveData(internal) | Type={msgType}, From={clientUserID}, Socket={socketId.SocketName}, ignoreAllMessages={ignoreAllMessages}");
                        OnReceiveInternalData(msgType, clientUserID, socketId);
                        return; // Wait one frame (OLD CODE RESTORED)
                    }
                    else
                    {
                        Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Incorrect package length ({internalBytes}) on internal channel from {clientUserID} (Socket={socketId.SocketName})");
                    }
                }

                // Insert new packet at the correct location in the incoming queue
                for (int chNum = 0; chNum < channels.Length; chNum++)
                {
                    while (transport.enabled && Receive(out ProductUserId clientUserID, out SocketId socketId, out int bytesRead, (byte)chNum))
                    {
                        diagRxPackets++;
                        diagLastRxTime = Time.unscaledTime;

                        // Diagnostic-only check: log if a data packet came from a non-transport/stale socket (OLD CODE still processes it!)
                        if (!IsTransportSocket(socketId, clientUserID))
                        {
                            Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Data packet on ch={chNum} from {clientUserID} had UNEXPECTED Socket={socketId.SocketName} (bytes={bytesRead})");
                        }

                        PacketKey incomingPacketKey = new PacketKey();
                        incomingPacketKey.productUserId = clientUserID;
                        incomingPacketKey.channel = (byte)chNum;

                        Packet packet = new Packet();
                        packet.FromBytes(_receiveBuffer, bytesRead);

                        // Fast-path: single unfragmented packet (avoids queue allocation & reassembly overhead)
                        if (packet.fragment == 0 && !packet.moreFragments)
                        {
                            OnReceiveData(packet.data, clientUserID, chNum);
                            continue;
                        }

                        if (!incomingPackets.ContainsKey(incomingPacketKey))
                        {
                            incomingPackets.Add(incomingPacketKey, new List<List<Packet>>());
                        }

                        int packetListIndex = incomingPackets[incomingPacketKey].Count;
                        for (int i = 0; i < incomingPackets[incomingPacketKey].Count; i++)
                        {
                            if (incomingPackets[incomingPacketKey][i][0].id == packet.id)
                            {
                                packetListIndex = i;
                                break;
                            }
                        }

                        if (packetListIndex == incomingPackets[incomingPacketKey].Count)
                        {
                            incomingPackets[incomingPacketKey].Add(new List<Packet>());
                        }

                        int insertionIndex = -1;

                        for (int i = 0; i < incomingPackets[incomingPacketKey][packetListIndex].Count; i++)
                        {
                            if (incomingPackets[incomingPacketKey][packetListIndex][i].fragment > packet.fragment)
                            {
                                insertionIndex = i;
                                break;
                            }
                        }

                        if (insertionIndex >= 0)
                        {
                            incomingPackets[incomingPacketKey][packetListIndex].Insert(insertionIndex, packet);
                        }
                        else
                        {
                            incomingPackets[incomingPacketKey][packetListIndex].Add(packet);
                        }
                    }
                }

                // Find fully received packets
                _emptyPacketLists.Clear();
                foreach (KeyValuePair<PacketKey, List<List<Packet>>> keyValuePair in incomingPackets)
                {
                    for (int packetList = 0; packetList < keyValuePair.Value.Count; packetList++)
                    {
                        bool packetReady = true;
                        int packetLength = 0;
                        for (int packet = 0; packet < keyValuePair.Value[packetList].Count; packet++)
                        {
                            Packet tempPacket = keyValuePair.Value[packetList][packet];
                            if (tempPacket.fragment != packet || (packet == keyValuePair.Value[packetList].Count - 1 && tempPacket.moreFragments))
                            {
                                packetReady = false;
                            }
                            else
                            {
                                packetLength += tempPacket.data.Length;
                            }
                        }

                        if (packetReady)
                        {
                            byte[] data = new byte[packetLength];
                            int dataIndex = 0;

                            for (int packet = 0; packet < keyValuePair.Value[packetList].Count; packet++)
                            {
                                Array.Copy(keyValuePair.Value[packetList][packet].data, 0, data, dataIndex, keyValuePair.Value[packetList][packet].data.Length);
                                dataIndex += keyValuePair.Value[packetList][packet].data.Length;
                            }

                            OnReceiveData(data, keyValuePair.Key.productUserId, keyValuePair.Key.channel);

                            if (transport.ServerActive() || transport.ClientActive())
                            {
                                _emptyPacketLists.Add(keyValuePair.Value[packetList]);
                            }
                        }
                    }

                    for (int i = 0; i < _emptyPacketLists.Count; i++)
                    {
                        keyValuePair.Value.Remove(_emptyPacketLists[i]);
                    }
                    _emptyPacketLists.Clear();
                }
            }
            catch (Exception e)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][{GetType().Name}] Exception in ReceiveData(): {e}");
                Debug.LogException(e);
            }
        }

        protected abstract void OnReceiveInternalData(InternalMessages type, ProductUserId clientUserID, SocketId socketId);
        protected abstract void OnReceiveData(byte[] data, ProductUserId clientUserID, int channel);
        protected abstract void OnConnectionFailed(ProductUserId remoteId);
    }
}
