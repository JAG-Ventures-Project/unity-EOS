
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

        protected readonly EosTransport transport;

        protected List<string> deadSockets;
        public bool ignoreAllMessages = false;

        // Mapping from PacketKey to a List of FragmentBuffers
        protected Dictionary<PacketKey, List<FragmentBuffer>> incomingPackets = new Dictionary<PacketKey, List<FragmentBuffer>>();
        private readonly List<FragmentBuffer> _completedOrExpiredBuffers = new List<FragmentBuffer>();
        private readonly List<PacketKey> _keysToRemoveBuffer = new List<PacketKey>();
        private readonly byte[] _receiveBuffer = new byte[P2PInterface.MAX_PACKET_SIZE];
        private readonly ArraySegment<byte> _receiveSegment;

        protected Common(EosTransport transport)
        {
            _receiveSegment = new ArraySegment<byte>(_receiveBuffer);
            channels = transport.Channels;
            this.transport = transport;

            deadSockets = new List<string>();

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
            OnPeerConnectionEstablished += OnPeerEstablished;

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
    }

    incomingPackets.Clear();
    transport.ResetIgnoreMessagesAtStartUpTimer();
}

protected abstract void OnNewConnection(ref OnIncomingConnectionRequestInfo result);
protected abstract bool IsTransportSocket(SocketId socketId, ProductUserId remoteId);

protected static bool IsFriendSignalSocket(SocketId socketId)
{
    return !string.IsNullOrEmpty(socketId.SocketName) &&
           string.Equals(socketId.SocketName, FriendSignalSocketName, StringComparison.OrdinalIgnoreCase);
}

private void OnPeerEstablished(ref OnPeerConnectionEstablishedInfo result)
{
    if (!result.SocketId.HasValue || IsFriendSignalSocket(result.SocketId.Value))
    {
        return;
    }

    if (!IsTransportSocket(result.SocketId.Value, result.RemoteUserId) && !ShouldLogEstablishedSocket(result.SocketId.Value, result.RemoteUserId))
    {
        return;
    }

    Debug.Log($"[EosTransport] P2P established with {result.RemoteUserId} (Socket: {result.SocketId.Value.SocketName}, Type: {result.ConnectionType}, Route: {result.NetworkType})");
}

protected virtual bool ShouldLogEstablishedSocket(SocketId socketId, ProductUserId remoteId) => false;

private void OnConnectFail(ref OnRemoteConnectionClosedInfo result)
{
    if (ignoreAllMessages)
    {
        return;
    }

    // Only process peer connection closed notifications that belong to this transport instance
    if (!result.SocketId.HasValue || !IsTransportSocket(result.SocketId.Value, result.RemoteUserId))
    {
        return;
    }

    Debug.LogWarning($"[EosTransport] Peer connection closed for {result.RemoteUserId} (Socket: {result.SocketId.Value.SocketName}, Reason: {result.Reason})");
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
}
;
Result result = p2p.SendPacket(ref sendOptions);

if (result != Result.Success)
{
    Debug.LogError($"[EosTransport] SendInternal({type}) to {target} failed: {result}");
}
        }

        protected void Send(ProductUserId host, SocketId socketId, byte[] msgBuffer, byte channel)
{
    var p2p = EOSSDKComponent.GetP2PInterface();
    if (p2p == null || host == null || !host.IsValid() || string.IsNullOrEmpty(socketId.SocketName)) return;

    PacketReliability reliability = channels[channel];
    bool isReliable = reliability == PacketReliability.ReliableOrdered || reliability == PacketReliability.ReliableUnordered;

    var sendOptions = new SendPacketOptions
    {
        AllowDelayedDelivery = isReliable,
        Channel = channel,
        Data = new ArraySegment<byte>(msgBuffer),
        LocalUserId = EOSSDKComponent.LocalUserProductId,
        Reliability = reliability,
        RemoteUserId = host,
        SocketId = socketId
    };
    Result result = p2p.SendPacket(ref sendOptions);

    if (result != Result.Success)
    {
        Debug.LogError($"[EosTransport] Send failed ({result}) on channel {channel} to {host}");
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
            if (res != Result.Success && res != Result.NotFound)
            {
                Debug.LogWarning($"[EosTransport] CloseConnection for {clientUserID} (Socket: {socketId.SocketName}) returned {res}");
            }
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

public void ReceiveData()
{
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
                OnReceiveInternalData((InternalMessages)_receiveBuffer[0], clientUserID, socketId);
                if (!transport.enabled || (!transport.ServerActive() && !transport.ClientActive()))
                {
                    return;
                }
            }
            else
            {
#if UNITY_EDITOR
                Debug.LogWarning("[EosTransport] Incorrect package length on internal channel.");
#endif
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

                    PacketKey incomingPacketKey = new PacketKey
                    {
                        productUserId = clientUserID,
                        channel = (byte)chNum
                    };

                    Packet packet = new Packet();
                    packet.FromBytes(_receiveBuffer, bytesRead);

                            // Fast-path: single unfragmented packet (avoids queue allocation & reassembly overhead)
                            if (packet.fragment == 0 && !packet.moreFragments)
                            {
                                OnReceiveData(packet.data, clientUserID, chNum);
                                continue;
                            }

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

                            OnReceiveData(data, keyValuePair.Key.productUserId, keyValuePair.Key.channel);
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
                    Debug.LogException(e);
                }
        }

protected abstract void OnReceiveInternalData(InternalMessages type, ProductUserId clientUserID, SocketId socketId);
protected abstract void OnReceiveData(byte[] data, ProductUserId clientUserID, int channel);
protected abstract void OnConnectionFailed(ProductUserId remoteId);
    }
}