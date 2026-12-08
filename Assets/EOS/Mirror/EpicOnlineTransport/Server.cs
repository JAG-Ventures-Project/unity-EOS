using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using System;
using System.Collections.Generic;
using UnityEngine;

namespace EpicTransport
{
    public class Server : Common
    {
        private event Action<int> OnConnected;
        private event Action<int, byte[], int> OnReceivedData;
        private event Action<int> OnDisconnected;
        private event Action<int, Exception> OnReceivedError;

        private BidirectionalDictionary<ProductUserId, int> epicToMirrorIds;
        private Dictionary<ProductUserId, SocketId> epicToSocketIds;
        private int maxConnections;
        private int nextConnectionID;

        /* [NEW FIX COMMENTED OUT] Per-client inactivity watchdog & disposed guard
        private Dictionary<ProductUserId, float> silentSecondsByUser;
        private readonly List<ProductUserId> userKeysBuffer = new List<ProductUserId>();
        private readonly List<ProductUserId> timedOutUsersBuffer = new List<ProductUserId>();
        private bool isDisposed;
        */

        public static Server CreateServer(EosTransport transport, int maxConnections)
        {
            Server s = new Server(transport, maxConnections);

            s.OnConnected += (id) => transport.OnServerConnected.Invoke(id);
            s.OnDisconnected += (id) => transport.OnServerDisconnected.Invoke(id);
            s.OnReceivedData += (id, data, channel) => transport.OnServerDataReceived.Invoke(id, new ArraySegment<byte>(data), channel);
            s.OnReceivedError += (id, exception) => transport.OnServerTransportException?.Invoke(id, exception);

            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] CreateServer | maxConnections={maxConnections}, Initialized={EOSSDKComponent.Initialized}, LocalPUID={EOSSDKComponent.LocalUserProductIdString}");

            if (!EOSSDKComponent.Initialized)
            {
                Debug.LogError("EOS not initialized.");
            }

            return s;
        }

        private Server(EosTransport transport, int maxConnections) : base(transport)
        {
            this.maxConnections = maxConnections;
            epicToMirrorIds = new BidirectionalDictionary<ProductUserId, int>();
            epicToSocketIds = new Dictionary<ProductUserId, SocketId>();
            nextConnectionID = 1;
        }

        protected override bool IsTransportSocket(SocketId remoteSocketId, ProductUserId remoteId)
        {
            if (string.IsNullOrEmpty(remoteSocketId.SocketName) || remoteId == null) return false;
            if (epicToSocketIds.TryGetValue(remoteId, out SocketId expectedSocket) && !string.IsNullOrEmpty(expectedSocket.SocketName))
            {
                return string.Equals(remoteSocketId.SocketName, expectedSocket.SocketName, StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        protected override void OnNewConnection(ref OnIncomingConnectionRequestInfo result)
        {
            try
            {
                // Ignore friend signal socket requests completely (handled by EOSFriendSignalChannel)
                if (!result.SocketId.HasValue || string.Equals(result.SocketId.Value.SocketName, "EOSFriendSignal", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] OnIncomingConnectionRequest | Remote={result.RemoteUserId}, Socket={result.SocketId.Value.SocketName}, ignoreAllMessages={ignoreAllMessages}, activeClients={epicToMirrorIds.Count}/{maxConnections}");

                // OLD CODE RESTORED (new fix removed this startup cooldown drop):
                if (ignoreAllMessages)
                {
                    Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] DROPPING incoming P2P request from {result.RemoteUserId} (Socket={result.SocketId.Value.SocketName}) because ignoreAllMessages=true (startup cooldown)!");
                    return;
                }
                else
                {
                    if (deadSockets.Contains(result.SocketId.Value.SocketName))
                    {
                        Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] DROPPING incoming request from dead socket {result.SocketId.Value.SocketName} (Remote={result.RemoteUserId})");
                        return;
                    }
                    else
                    {
                        // Whitelist verification before AcceptConnection (Anti-Hijacking / Anti-Packet Injection)
                        if (transport.ConnectionFilter != null)
                        {
                            bool isWhitelisted = false;
                            try
                            {
                                isWhitelisted = transport.ConnectionFilter.Invoke(result.RemoteUserId);
                            }
                            catch (Exception filterEx)
                            {
                                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Exception in ConnectionFilter for {result.RemoteUserId}: {filterEx.Message}");
                                isWhitelisted = false;
                            }

                            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] ConnectionFilter({result.RemoteUserId}) -> {isWhitelisted}");

                            if (!isWhitelisted)
                            {
                                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] [Security] DROPPED unauthorized P2P connection request from {result.RemoteUserId} (Socket={result.SocketId.Value.SocketName})");

                                var closeOptions = new CloseConnectionOptions
                                {
                                    LocalUserId = EOSSDKComponent.LocalUserProductId,
                                    RemoteUserId = result.RemoteUserId,
                                    SocketId = result.SocketId
                                };
                                Result closeRes = EOSSDKComponent.GetP2PInterface()?.CloseConnection(ref closeOptions) ?? Result.InvalidState;
                                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Rejected peer CloseConnection result={closeRes}");
                                return;
                            }
                        }

                        var p2p = EOSSDKComponent.GetP2PInterface();
                        if (p2p != null)
                        {
                            var acceptOptions = new AcceptConnectionOptions
                            {
                                LocalUserId = EOSSDKComponent.LocalUserProductId,
                                RemoteUserId = result.RemoteUserId,
                                SocketId = result.SocketId
                            };
                            Result acceptResult = p2p.AcceptConnection(ref acceptOptions);
                            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] AcceptConnection from {result.RemoteUserId} (Socket={result.SocketId.Value.SocketName}) result={acceptResult}");
                        }
                        else
                        {
                            Debug.LogError("[EosTransport/Server] Cannot AcceptConnection: GetP2PInterface() returned null!");
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Exception in OnNewConnection: {ex}");
            }
        }

        protected override void OnReceiveInternalData(InternalMessages type, ProductUserId clientUserId, SocketId socketId)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] OnReceiveInternalData | Type={type}, From={clientUserId}, Socket={socketId.SocketName}, ignoreAllMessages={ignoreAllMessages}, currentClients={epicToMirrorIds.Count}/{maxConnections}");

            if (ignoreAllMessages)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] DROPPING internal {type} from {clientUserId} because ignoreAllMessages=true!");
                return;
            }

            switch (type)
            {
                case InternalMessages.CONNECT:
                    if (epicToMirrorIds.Count >= maxConnections)
                    {
                        Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Reached max connections ({epicToMirrorIds.Count}/{maxConnections}). Sending DISCONNECT to {clientUserId}");
                        SendInternal(clientUserId, socketId, InternalMessages.DISCONNECT);
                        return;
                    }

                    /* [NEW FIX COMMENTED OUT] Idempotent CONNECT resend on same socket & closing old socket on replacement
                    if (epicToMirrorIds.TryGetValue(clientUserId, out int existingConnId))
                    {
                        if (epicToSocketIds.TryGetValue(clientUserId, out SocketId existingSocket) &&
                            string.Equals(existingSocket.SocketName, socketId.SocketName, StringComparison.OrdinalIgnoreCase))
                        {
                            SendInternal(clientUserId, socketId, InternalMessages.ACCEPT_CONNECT);
                            return;
                        }
                        if (!string.IsNullOrEmpty(existingSocket.SocketName))
                        {
                            CloseP2PSessionWithUser(clientUserId, existingSocket);
                        }
                    }
                    */

                    // Clean up stale connection if client reconnected without sending clean DISCONNECT (e.g. crash / Alt+F4)
                    if (epicToMirrorIds.TryGetValue(clientUserId, out int oldConnId))
                    {
                        epicToSocketIds.TryGetValue(clientUserId, out SocketId oldSocket);
                        Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Replacing existing connId={oldConnId} (oldSocket={oldSocket.SocketName}) for {clientUserId} with newSocket={socketId.SocketName}");
                        OnDisconnected.Invoke(oldConnId);
                        epicToMirrorIds.Remove(clientUserId);
                        epicToSocketIds.Remove(clientUserId);
                    }

                    SendInternal(clientUserId, socketId, InternalMessages.ACCEPT_CONNECT);

                    int connectionId = nextConnectionID++;
                    epicToMirrorIds.Add(clientUserId, connectionId);
                    epicToSocketIds[clientUserId] = socketId;
                    OnConnected.Invoke(connectionId);

                    clientUserId.ToString(out Utf8String clientUserIdString);
                    Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Client {clientUserIdString} CONNECTED -> connId={connectionId}, Socket={socketId.SocketName}, totalClients={epicToMirrorIds.Count}");
                    break;
                case InternalMessages.DISCONNECT:
                    if (epicToMirrorIds.TryGetValue(clientUserId, out int connId))
                    {
                        epicToSocketIds.TryGetValue(clientUserId, out SocketId activeSocket);
                        Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Client {clientUserId} sent DISCONNECT | connId={connId}, msgSocket={socketId.SocketName}, activeSocket={activeSocket.SocketName}");
                        OnDisconnected.Invoke(connId);
                        epicToMirrorIds.Remove(clientUserId);
                        epicToSocketIds.Remove(clientUserId);
                    }
                    else
                    {
                        Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Received DISCONNECT from unknown ProductUserId {clientUserId} (Socket={socketId.SocketName})");
                        OnReceivedError.Invoke(-1, new Exception("ERROR Unknown Product User ID"));
                    }

                    break;
                default:
                    Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Received unknown internal message type: {type}");
                    break;
            }
        }

        protected override void OnReceiveData(byte[] data, ProductUserId clientUserId, int channel)
        {
            if (ignoreAllMessages)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] OnReceiveData DROPPED because ignoreAllMessages=true | From={clientUserId}, Ch={channel}");
                return;
            }

            if (epicToMirrorIds.TryGetValue(clientUserId, out int connectionId))
            {
                OnReceivedData.Invoke(connectionId, data, channel);
            }
            else
            {
                SocketId socketId;
                epicToSocketIds.TryGetValue(clientUserId, out socketId);
                CloseP2PSessionWithUser(clientUserId, socketId);

                clientUserId.ToString(out Utf8String productId);

                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Data received from unknown epic client {productId} (Ch={channel}, Bytes={data?.Length ?? 0})");
                OnReceivedError.Invoke(-1, new Exception("ERROR Unknown product ID"));
            }
        }

        public void Disconnect(int connectionId)
        {
            if (epicToMirrorIds.TryGetValue(connectionId, out ProductUserId userId))
            {
                SocketId socketId;
                epicToSocketIds.TryGetValue(userId, out socketId);
                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Disconnect(connId={connectionId}) -> User={userId}, Socket={socketId.SocketName}");
                SendInternal(userId, socketId, InternalMessages.DISCONNECT);
                epicToMirrorIds.Remove(userId);
                epicToSocketIds.Remove(userId);
                /* [NEW FIX COMMENTED OUT] WaitForClose(userId, socketId); */
            }
            else
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Trying to disconnect unknown connection id: {connectionId}");
            }
        }

        public void Shutdown()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Shutdown() starting | remainingClientsInEpicToMirrorIds={epicToMirrorIds.Count}");

            /* [NEW FIX COMMENTED OUT] Snapshot peers before iterating so Shutdown cannot throw InvalidOperationException
            var activePeers = new List<(ProductUserId userId, SocketId socketId)>(epicToMirrorIds.Count);
            foreach (KeyValuePair<ProductUserId, int> client in epicToMirrorIds)
            {
                epicToSocketIds.TryGetValue(client.Key, out SocketId socketId);
                activePeers.Add((client.Key, socketId));
            }
            for (int i = 0; i < activePeers.Count; i++)
            {
                var (userId, socketId) = activePeers[i];
                SendInternal(userId, socketId, InternalMessages.DISCONNECT);
                epicToMirrorIds.Remove(userId);
                epicToSocketIds.Remove(userId);
                WaitForClose(userId, socketId);
            }
            */

            foreach (KeyValuePair<ProductUserId, int> client in epicToMirrorIds)
            {
                Disconnect(client.Value);
                SocketId socketId;
                epicToSocketIds.TryGetValue(client.Key, out socketId);
                WaitForClose(client.Key, socketId);
            }

            ignoreAllMessages = true;
            ReceiveData();

            Dispose();
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Shutdown() finished cleanly.");
        }

        public void SendAll(int connectionId, byte[] data, int channelId)
        {
            if (epicToMirrorIds.TryGetValue(connectionId, out ProductUserId userId))
            {
                SocketId socketId;
                epicToSocketIds.TryGetValue(userId, out socketId);
                Send(userId, socketId, data, (byte)channelId);
            }
            else
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Trying to send on unknown connection: {connectionId}");
                OnReceivedError.Invoke(connectionId, new Exception("ERROR Unknown Connection"));
            }
        }

        public string ServerGetClientAddress(int connectionId)
        {
            if (epicToMirrorIds.TryGetValue(connectionId, out ProductUserId userId))
            {
                userId.ToString(out Utf8String userIdString);
                return userIdString;
            }
            else
            {
                Debug.LogError("Trying to get info on unknown connection: " + connectionId);
                OnReceivedError.Invoke(connectionId, new Exception("ERROR Unknown Connection"));
                return string.Empty;
            }
        }

        protected override void OnConnectionFailed(ProductUserId remoteId)
        {
            Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] OnConnectionFailed | Remote={remoteId}, ignoreAllMessages={ignoreAllMessages}, knownClient={epicToMirrorIds.Contains(remoteId)}");

            if (ignoreAllMessages)
            {
                return;
            }

            if (epicToMirrorIds.TryGetValue(remoteId, out int connId))
            {
                OnDisconnected.Invoke(connId);
                epicToMirrorIds.Remove(remoteId);
                epicToSocketIds.Remove(remoteId);
                Debug.LogWarning($"[EosTransport/Server] Peer connection closed, removed user {remoteId} (connId: {connId})");
            }
        }
    }
}
