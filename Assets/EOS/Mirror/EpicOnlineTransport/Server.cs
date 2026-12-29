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
        private event Action<int, ArraySegment<byte>, int> OnReceivedData;
        private event Action<int> OnDisconnected;
        private event Action<int, Exception> OnReceivedError;

        private BidirectionalDictionary<ProductUserId, int> epicToMirrorIds;
        private Dictionary<ProductUserId, SocketId> epicToSocketIds;
        private Dictionary<ProductUserId, float> silentSecondsByUser;
        private readonly List<ProductUserId> userKeysBuffer = new List<ProductUserId>();
        private readonly List<ProductUserId> timedOutUsersBuffer = new List<ProductUserId>();
        private int maxConnections;
        private int nextConnectionID;
        private bool isDisposed;

        public static Server CreateServer(EosTransport transport, int maxConnections)
        {
            Server s = new Server(transport, maxConnections);

            s.OnConnected += (id) => transport.OnServerConnected.Invoke(id);
            s.OnDisconnected += (id) => transport.OnServerDisconnected.Invoke(id);
            s.OnReceivedData += (id, data, channel) => transport.OnServerDataReceived.Invoke(id, data, channel);
            s.OnReceivedError += (id, exception) => transport.OnServerTransportException?.Invoke(id, exception);

            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] CreateServer | maxConnections={maxConnections}, Initialized={EOSSDKComponent.Initialized}, LocalPUID={EOSSDKComponent.LocalUserProductIdString}");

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
            silentSecondsByUser = new Dictionary<ProductUserId, float>();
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

        protected override bool ShouldLogEstablishedSocket(SocketId socketId, ProductUserId remoteId)
        {
            return !isDisposed && !IsFriendSignalSocket(socketId);
        }

        protected override void OnNewConnection(ref OnIncomingConnectionRequestInfo result)
        {
            try
            {
                if (isDisposed)
                {
                    return;
                }

                // Ignore friend signal socket requests completely (handled by EOSFriendSignalChannel)
                    if (!result.SocketId.HasValue || IsFriendSignalSocket(result.SocketId.Value))
                    {
                        return;
                    }

                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] OnIncomingConnectionRequest | Remote={result.RemoteUserId}, Socket={result.SocketId.Value.SocketName}, activeClients={epicToMirrorIds.Count}/{maxConnections}");

                    if (deadSockets.Contains(result.SocketId.Value.SocketName))
                    {
                        global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Ignoring request from dead socket {result.SocketId.Value.SocketName}.");
                        return;
                    }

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
                                        Debug.LogError($"[EosTransport/Server] Exception in ConnectionFilter for {result.RemoteUserId}: {filterEx.Message}");
                                        isWhitelisted = false;
                                    }

                                    if (!isWhitelisted)
                                    {
                                        global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] [Security] Dropped unauthorized P2P request from {result.RemoteUserId}");

                                        var closeOptions = new CloseConnectionOptions
                        {
                                    LocalUserId = EOSSDKComponent.LocalUserProductId,
                            RemoteUserId = result.RemoteUserId,
                            SocketId = result.SocketId
                        }
                            ;
                            EOSSDKComponent.GetP2PInterface()?.CloseConnection(ref closeOptions);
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
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] AcceptConnection from {result.RemoteUserId} (Socket={result.SocketId.Value.SocketName}) -> {acceptResult}");
            }
            else
            {
                Debug.LogError("[EosTransport/Server] Cannot AcceptConnection: GetP2PInterface() returned null!");
            }
        }
            catch (Exception ex)
            {
                Debug.LogError($"[EosTransport/Server] Exception in OnNewConnection: {ex.Message}");
            }
}

protected override void OnReceiveInternalData(InternalMessages type, ProductUserId clientUserId, SocketId socketId)
{
        if (isDisposed || ignoreAllMessages)
        {
            return;
        }

    switch (type)
    {
        case InternalMessages.CONNECT:
            if (epicToMirrorIds.TryGetValue(clientUserId, out int existingConnId))
            {
                if (epicToSocketIds.TryGetValue(clientUserId, out SocketId existingSocket) &&
                    string.Equals(existingSocket.SocketName, socketId.SocketName, StringComparison.OrdinalIgnoreCase))
                {
                    // Idempotent resend of CONNECT on the same socket during handshake: re-send ACCEPT_CONNECT without tearing down Mirror conn.
                    silentSecondsByUser[clientUserId] = 0f;
                    SendInternal(clientUserId, socketId, InternalMessages.ACCEPT_CONNECT);
                    return;
                }

                // Client reconnected on a new socket without sending clean DISCONNECT
                global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Replacing stale connId={existingConnId} for {clientUserId} with new socket {socketId.SocketName}");
                if (!string.IsNullOrEmpty(existingSocket.SocketName))
                {
                    CloseP2PSessionWithUser(clientUserId, existingSocket);
                }
                epicToMirrorIds.Remove(clientUserId);
                epicToSocketIds.Remove(clientUserId);
                silentSecondsByUser.Remove(clientUserId);
                OnDisconnected.Invoke(existingConnId);
            }

                if (epicToMirrorIds.Count >= maxConnections)
                {
                    Debug.LogError($"[EosTransport/Server] Reached max connections ({epicToMirrorIds.Count}/{maxConnections}).");
                    SendInternal(clientUserId, socketId, InternalMessages.DISCONNECT);
                    WaitForClose(clientUserId, socketId);
                    return;
                }

            SendInternal(clientUserId, socketId, InternalMessages.ACCEPT_CONNECT);

            int connectionId = nextConnectionID++;
            epicToMirrorIds.Add(clientUserId, connectionId);
            epicToSocketIds[clientUserId] = socketId;
            silentSecondsByUser[clientUserId] = 0f;
            OnConnected.Invoke(connectionId);

            clientUserId.ToString(out Utf8String clientUserIdString);
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Client {clientUserIdString} CONNECTED (connId={connectionId}, Socket={socketId.SocketName})");
            break;

        case InternalMessages.DISCONNECT:
            if (epicToMirrorIds.TryGetValue(clientUserId, out int connId))
            {
                if (epicToSocketIds.TryGetValue(clientUserId, out SocketId activeSocket) &&
                    !string.IsNullOrEmpty(activeSocket.SocketName) &&
                    !string.Equals(activeSocket.SocketName, socketId.SocketName, StringComparison.OrdinalIgnoreCase))
                {
                    // Stale DISCONNECT from a previously replaced socket; ignore.
                    return;
                }

                epicToMirrorIds.Remove(clientUserId);
                epicToSocketIds.Remove(clientUserId);
                silentSecondsByUser.Remove(clientUserId);
                CloseP2PSessionWithUser(clientUserId, socketId);
                OnDisconnected.Invoke(connId);
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Client {clientUserId} disconnected cleanly (connId={connId}).");
            }
            break;

        default:
            Debug.LogWarning($"[EosTransport/Server] Received unknown message type: {type}");
            break;
    }
}

protected override void OnReceiveData(ArraySegment<byte> data, ProductUserId clientUserId, int channel)
{
        if (isDisposed || ignoreAllMessages)
        {
            return;
        }

    if (epicToMirrorIds.TryGetValue(clientUserId, out int connectionId))
    {
        silentSecondsByUser[clientUserId] = 0f;
        OnReceivedData.Invoke(connectionId, data, channel);
    }
    else
    {
        epicToSocketIds.TryGetValue(clientUserId, out SocketId socketId);
        CloseP2PSessionWithUser(clientUserId, socketId);

        clientUserId.ToString(out Utf8String productId);
        Debug.LogWarning($"[EosTransport/Server] Data received from unknown client {productId}.");
        OnReceivedError.Invoke(-1, new Exception("ERROR Unknown product ID"));
    }
}

public void UpdateInactivityWatchdog(float deltaTime)
{
    if (isDisposed || transport.serverInactivityTimeout <= 0f || silentSecondsByUser.Count == 0)
    {
        return;
    }

    float clampedDelta = Mathf.Min(Mathf.Max(0f, deltaTime), 0.5f);
    userKeysBuffer.Clear();
    timedOutUsersBuffer.Clear();

    foreach (ProductUserId userId in silentSecondsByUser.Keys)
    {
        userKeysBuffer.Add(userId);
    }

    for (int i = 0; i < userKeysBuffer.Count; i++)
    {
        ProductUserId userId = userKeysBuffer[i];
        float elapsed = silentSecondsByUser[userId] + clampedDelta;
        silentSecondsByUser[userId] = elapsed;

        if (elapsed >= transport.serverInactivityTimeout)
        {
            timedOutUsersBuffer.Add(userId);
        }
    }

    for (int i = 0; i < timedOutUsersBuffer.Count; i++)
    {
        ProductUserId userId = timedOutUsersBuffer[i];
        if (!epicToMirrorIds.TryGetValue(userId, out int connId))
        {
            silentSecondsByUser.Remove(userId);
            continue;
        }

        epicToSocketIds.TryGetValue(userId, out SocketId socketId);
        global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Client {userId} (connId={connId}) inactive for {transport.serverInactivityTimeout:F1}s. Closing stalled P2P session.");

        epicToMirrorIds.Remove(userId);
        epicToSocketIds.Remove(userId);
        silentSecondsByUser.Remove(userId);
        CloseP2PSessionWithUser(userId, socketId);
        OnDisconnected.Invoke(connId);
    }
}

public void Disconnect(int connectionId)
{
    if (epicToMirrorIds.TryGetValue(connectionId, out ProductUserId userId))
    {
        epicToSocketIds.TryGetValue(userId, out SocketId socketId);
        global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Disconnect(connId={connectionId}) -> User={userId}, Socket={socketId.SocketName}");
        SendInternal(userId, socketId, InternalMessages.DISCONNECT);
        epicToMirrorIds.Remove(userId);
        epicToSocketIds.Remove(userId);
        silentSecondsByUser.Remove(userId);
        WaitForClose(userId, socketId);
    }
    else
    {
        Debug.LogWarning("Trying to disconnect unknown connection id: " + connectionId);
    }
}

public void Shutdown()
{
    if (isDisposed) return;
    isDisposed = true;

    global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Shutdown() | activeClients={epicToMirrorIds.Count}");

    // Snapshot active peers before mutating dictionaries to avoid InvalidOperationException.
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
        silentSecondsByUser.Remove(userId);
        WaitForClose(userId, socketId);
    }

    silentSecondsByUser.Clear();
    epicToSocketIds.Clear();
    ignoreAllMessages = true;
    Dispose();
}

public void SendAll(int connectionId, ArraySegment<byte> data, int channelId)
{
    if (isDisposed) return;

    if (epicToMirrorIds.TryGetValue(connectionId, out ProductUserId userId))
    {
        epicToSocketIds.TryGetValue(userId, out SocketId socketId);
        Send(userId, socketId, data, (byte)channelId);
    }
    else
    {
        Debug.LogError("Trying to send on unknown connection: " + connectionId);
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
        if (isDisposed || ignoreAllMessages)
        {
            return;
        }

    if (epicToMirrorIds.TryGetValue(remoteId, out int connId))
    {
        epicToSocketIds.TryGetValue(remoteId, out SocketId socketId);
        epicToMirrorIds.Remove(remoteId);
        epicToSocketIds.Remove(remoteId);
        silentSecondsByUser.Remove(remoteId);
        CloseP2PSessionWithUser(remoteId, socketId);
        OnDisconnected.Invoke(connId);
        global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Server] Peer connection closed, removed user {remoteId} (connId={connId})");
    }
}
    }
}
