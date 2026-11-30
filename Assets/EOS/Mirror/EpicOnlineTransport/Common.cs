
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

        private OnIncomingConnectionRequestCallback OnIncomingConnectionRequest;
        ulong incomingNotificationId = 0;
        private OnRemoteConnectionClosedCallback OnRemoteConnectionClosed;
        ulong outgoingNotificationId = 0;

        protected readonly EosTransport transport;

        protected List<string> deadSockets;
        public bool ignoreAllMessages = false;

        // Mapping from PacketKey to a List of Packet Lists
        protected Dictionary<PacketKey, List<List<Packet>>> incomingPackets = new Dictionary<PacketKey, List<List<Packet>>>();
        private readonly List<List<Packet>> _emptyPacketLists = new List<List<Packet>>();
        private readonly byte[] _receiveBuffer = new byte[P2PInterface.MAX_PACKET_SIZE];
        private readonly ArraySegment<byte> _receiveSegment;

        protected Common(EosTransport transport)
        {
            _receiveSegment = new ArraySegment<byte>(_receiveBuffer);
            channels = transport.Channels;

            deadSockets = new List<string>();

            var addNotifyPeerConnectionRequestOptions = new AddNotifyPeerConnectionRequestOptions
            {
                LocalUserId = EOSSDKComponent.LocalUserProductId,
                SocketId = null
            };

            OnIncomingConnectionRequest += OnNewConnection;
            OnRemoteConnectionClosed += OnConnectFail;

            incomingNotificationId = EOSSDKComponent.GetP2PInterface().AddNotifyPeerConnectionRequest(ref addNotifyPeerConnectionRequestOptions,
                null, OnIncomingConnectionRequest);

            var addNotifyPeerConnectionClosedOptions = new AddNotifyPeerConnectionClosedOptions
            {
                LocalUserId = EOSSDKComponent.LocalUserProductId,
                SocketId = null
            };

            outgoingNotificationId = EOSSDKComponent.GetP2PInterface().AddNotifyPeerConnectionClosed(ref addNotifyPeerConnectionClosedOptions,
                null, OnRemoteConnectionClosed);

            if (outgoingNotificationId == 0 || incomingNotificationId == 0)
            {
                Debug.LogError("Couldn't bind notifications with P2P interface");
            }

            incomingPackets = new Dictionary<PacketKey, List<List<Packet>>>();

            this.transport = transport;

        }

        protected void Dispose()
        {
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p != null)
            {
                p2p.RemoveNotifyPeerConnectionRequest(incomingNotificationId);
                p2p.RemoveNotifyPeerConnectionClosed(outgoingNotificationId);
            }

            transport.ResetIgnoreMessagesAtStartUpTimer();
        }

        protected abstract void OnNewConnection(ref OnIncomingConnectionRequestInfo result);
        protected abstract bool IsTransportSocket(SocketId socketId, ProductUserId remoteId);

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

            OnConnectionFailed(result.RemoteUserId);

            Debug.LogWarning($"[EosTransport] Peer connection closed for {result.RemoteUserId} (Socket: {result.SocketId.Value.SocketName}, Reason: {result.Reason})");
        }

        protected void SendInternal(ProductUserId target, SocketId socketId, InternalMessages type)
        {
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p == null)
            {
                Debug.LogError("[EosTransport] Cannot SendInternal: GetP2PInterface() returned null!");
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

            if (result != Result.Success)
            {
                Debug.LogError($"[EosTransport] SendInternal({type}) to {target} failed: {result}");
            }
}


protected void Send(ProductUserId host, SocketId socketId, byte[] msgBuffer, byte channel)
{
    var p2p = EOSSDKComponent.GetP2PInterface();
    if (p2p == null) return;


    var sendOptions = new SendPacketOptions
    {
        AllowDelayedDelivery = true,
        Channel = channel,
        Data = new ArraySegment<byte>(msgBuffer),
        LocalUserId = EOSSDKComponent.LocalUserProductId,
        Reliability = channels[channel],
        RemoteUserId = host,
        SocketId = socketId
}
;
Result result = p2p.SendPacket(ref sendOptions);

if (result != Result.Success)
{
    Debug.LogError("Send failed " + result);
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
}
;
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
}


protected void WaitForClose(ProductUserId clientUserID, SocketId socketId) => transport.StartCoroutine(DelayedClose(clientUserID, socketId));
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
                    if (internalBytes == 1)
                    {
                        OnReceiveInternalData((InternalMessages)_receiveBuffer[0], clientUserID, socketId);
                        return; // Wait one frame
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
                    else
                    {
                        // Inactive transport
                    }
                }
                else
                {
                    // Packet assembly incomplete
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
        Debug.LogException(e);
    }
}

protected abstract void OnReceiveInternalData(InternalMessages type, ProductUserId clientUserID, SocketId socketId);
protected abstract void OnReceiveData(byte[] data, ProductUserId clientUserID, int channel);
protected abstract void OnConnectionFailed(ProductUserId remoteId);
    }
}