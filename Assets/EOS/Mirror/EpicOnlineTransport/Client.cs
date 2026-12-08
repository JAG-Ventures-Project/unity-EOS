using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using System;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace EpicTransport
{
    public class Client : Common
    {
        /* [NEW FIX COMMENTED OUT] Two-phase handshake constants & state
        private const float ConnectResendIntervalSeconds = 1.5f;
        private const int MinPhaseTimeoutSeconds = 8;
        private const int MinRelayFallbackTimeoutSeconds = 10;
        private TaskCompletionSource<bool> phaseInterrupted;
        private bool isUsingRelayFallback;
        private bool disconnectNotified;
        private float silentSeconds;
        */

        public SocketId socketId;
        public ProductUserId serverId;

        public bool Connected { get; private set; }
        public bool Error { get; private set; }

        private event Action<byte[], int> OnReceivedData;
        private event Action OnConnected;
        public event Action OnDisconnected;

        private TimeSpan ConnectionTimeout;

        public bool isConnecting = false;
        public string hostAddress = "";
        private ProductUserId hostProductId = null;
        private TaskCompletionSource<Task> connectedComplete;
        private CancellationTokenSource cancelToken;
        private bool isDisposed;

        private Client(EosTransport transport) : base(transport)
        {
            ConnectionTimeout = TimeSpan.FromSeconds(Math.Max(1, transport.timeout));
        }

        public static Client CreateClient(EosTransport transport, string host)
        {
            Client c = new Client(transport);

            c.hostAddress = host;
            c.socketId = new SocketId() { SocketName = RandomString.Generate(20) };

            c.OnConnected += () => transport.OnClientConnected.Invoke();
            c.OnDisconnected += () => transport.OnClientDisconnected.Invoke();
            c.OnReceivedData += (data, channel) => transport.OnClientDataReceived.Invoke(new ArraySegment<byte>(data), channel);

            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] CreateClient | Host={host}, Socket={c.socketId.SocketName}, Timeout={c.ConnectionTimeout.TotalSeconds:F0}s, LocalPUID={EOSSDKComponent.LocalUserProductIdString}");
            return c;
        }

        public async void Connect(string host)
        {
            cancelToken = new CancellationTokenSource();
            float connectStartTime = Time.unscaledTime;

            try
            {
                hostProductId = ProductUserId.FromString(host);
                serverId = hostProductId;
                connectedComplete = new TaskCompletionSource<Task>();

                OnConnected += SetConnectedComplete;

                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect() sending single CONNECT | Host={host}, HostValid={hostProductId != null && hostProductId.IsValid()}, LocalPUID={EOSSDKComponent.LocalUserProductIdString}, Socket={socketId.SocketName}, Timeout={ConnectionTimeout.TotalSeconds:F0}s");
                SendInternal(hostProductId, socketId, InternalMessages.CONNECT);

                /* [NEW FIX COMMENTED OUT] Two-phase handshake with periodic CONNECT resend (1.5s) and ForceRelays fallback
                bool startWithRelayFallback = transport.enableRelayFallback && transport.ShouldUseRelayFallbackForHost(host);
                if (startWithRelayFallback)
                {
                    isUsingRelayFallback = true;
                    transport.ApplyRelayControl(RelayControl.ForceRelays);
                    await RunHandshakePhaseAsync(host, TimeSpan.FromSeconds(Math.Max(MinRelayFallbackTimeoutSeconds, transport.timeout)), cancelToken.Token);
                }
                else
                {
                    transport.ApplyRelayControl(transport.relayControl);
                    bool connectedPhase1 = await RunHandshakePhaseAsync(host, ConnectionTimeout, cancelToken.Token);
                    if (!connectedPhase1 && !isDisposed && !cancelToken.IsCancellationRequested && !Connected &&
                        transport.enableRelayFallback && transport.relayControl != RelayControl.ForceRelays)
                    {
                        CloseP2PSessionWithUser(hostProductId, socketId);
                        socketId = new SocketId { SocketName = RandomString.Generate(20) };
                        isUsingRelayFallback = true;
                        transport.ApplyRelayControl(RelayControl.ForceRelays);
                        transport.RecordRelayFallbackForHost(host);
                        await RunHandshakePhaseAsync(host, TimeSpan.FromSeconds(Math.Max(MinRelayFallbackTimeoutSeconds, transport.timeout)), cancelToken.Token);
                    }
                }
                */

                Task connectedCompleteTask = connectedComplete.Task;

                if (await Task.WhenAny(connectedCompleteTask, Task.Delay(ConnectionTimeout, cancelToken.Token)) != connectedCompleteTask)
                {
                    OnConnected -= SetConnectedComplete;
                    float elapsed = Time.unscaledTime - connectStartTime;
                    Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect() wait finished WITHOUT connectedComplete | Elapsed={elapsed:F2}s, isDisposed={isDisposed}, cancelled={cancelToken.IsCancellationRequested}, Connected={Connected}, ignoreAllMessages={ignoreAllMessages}, rx={diagRxPackets}, tx={diagTxPackets}");
                    if (!isDisposed && !cancelToken.IsCancellationRequested && !Connected)
                    {
                        Debug.LogError($"[EosTransport/Client] Connection to host {host} timed out after {ConnectionTimeout.TotalSeconds:F0}s. Please verify the host is currently running and the Product User ID is correct.");
                        OnConnectionFailed(hostProductId);
                    }
                }
                else
                {
                    float elapsed = Time.unscaledTime - connectStartTime;
                    Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect() completed successfully in {elapsed:F2}s (Socket={socketId.SocketName})");
                }

                OnConnected -= SetConnectedComplete;
            }
            catch (OperationCanceledException)
            {
                float elapsed = Time.unscaledTime - connectStartTime;
                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect() cancelled after {elapsed:F2}s (Disconnect called)");
            }
            catch (FormatException)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connection string '{host}' was not in the right format. Did you enter a ProductId?");
                Error = true;
                OnConnectionFailed(hostProductId);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect() exception: {ex}");
                Error = true;
                OnConnectionFailed(hostProductId);
            }
            finally
            {
                if (Error)
                {
                    Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect() finally block calling OnConnectionFailed(null) because Error=true");
                    OnConnectionFailed(null);
                }
            }
        }

        /* [NEW FIX COMMENTED OUT] Client-side inactivity watchdog
        public void UpdateInactivityWatchdog(float deltaTime)
        {
            if (!Connected || isDisposed || transport.clientInactivityTimeout <= 0f) return;
            silentSeconds += Mathf.Min(Mathf.Max(0f, deltaTime), 0.5f);
            if (silentSeconds >= transport.clientInactivityTimeout)
            {
                Connected = false;
                Error = true;
                CloseP2PSessionWithUser(hostProductId, socketId);
                OnDisconnected?.Invoke();
            }
        }
        */

        public void Disconnect()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Disconnect() called | Host={hostAddress}, Socket={socketId.SocketName}, Connected={Connected}, isDisposed={isDisposed}, serverIdNull={serverId == null}");

            isDisposed = true;
            cancelToken?.Cancel();

            if (serverId != null)
            {
                CloseP2PSessionWithUser(serverId, socketId);

                serverId = null;
            }
            else
            {
                Dispose();
                return;
            }

            SendInternal(hostProductId, socketId, InternalMessages.DISCONNECT);

            Dispose();

            WaitForClose(hostProductId, socketId);

            /* [NEW FIX COMMENTED OUT] Send DISCONNECT before CloseConnection
            if (wasConnected && targetHost != null && targetHost.IsValid() && !string.IsNullOrEmpty(currentSocket.SocketName))
            {
                SendInternal(targetHost, currentSocket, InternalMessages.DISCONNECT);
                Dispose();
                WaitForClose(targetHost, currentSocket);
            }
            else
            {
                Dispose();
                if (targetHost != null && targetHost.IsValid() && !string.IsNullOrEmpty(currentSocket.SocketName))
                {
                    CloseP2PSessionWithUser(targetHost, currentSocket);
                }
            }
            */
        }

        private void SetConnectedComplete() => connectedComplete.TrySetResult(connectedComplete.Task);

        protected override void OnReceiveData(byte[] data, ProductUserId clientUserId, int channel)
        {
            if (ignoreAllMessages)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] OnReceiveData DROPPED because ignoreAllMessages=true | From={clientUserId}, Ch={channel}, Bytes={data?.Length ?? 0}");
                return;
            }

            if (clientUserId != hostProductId)
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Received a message from an unknown peer {clientUserId} (expected {hostProductId})");
                return;
            }

            OnReceivedData.Invoke(data, channel);
        }

        protected override bool IsTransportSocket(SocketId remoteSocketId, ProductUserId remoteId)
        {
            if (string.IsNullOrEmpty(remoteSocketId.SocketName) || string.IsNullOrEmpty(socketId.SocketName)) return false;
            return string.Equals(remoteSocketId.SocketName, socketId.SocketName, StringComparison.OrdinalIgnoreCase);
        }

        protected override void OnNewConnection(ref OnIncomingConnectionRequestInfo result)
        {
            if (result.SocketId.HasValue && IsFriendSignalSocket(result.SocketId.Value))
            {
                return;
            }

            string incomingSocket = result.SocketId.HasValue ? (string)result.SocketId.Value.SocketName : "<null>";
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] OnIncomingConnectionRequest | Remote={result.RemoteUserId}, IncomingSocket={incomingSocket}, ExpectedSocket={socketId.SocketName}, ignoreAllMessages={ignoreAllMessages}, isDisposed={isDisposed}");

            // Ignore incoming requests on sockets that do not belong to this Mirror client (e.g., EOSFriendSignalChannel)
            if (!result.SocketId.HasValue || string.IsNullOrEmpty(socketId.SocketName) || !string.Equals(result.SocketId.Value.SocketName, socketId.SocketName, StringComparison.OrdinalIgnoreCase))
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Ignoring OnIncomingConnectionRequest due to socket mismatch (Incoming={incomingSocket}, Expected={socketId.SocketName})");
                return;
            }

            if (ignoreAllMessages)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] DROPPING incoming connection request because ignoreAllMessages is true! (Remote={result.RemoteUserId}, Socket={incomingSocket})");
                return;
            }

            if (deadSockets.Contains(result.SocketId.Value.SocketName))
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Received incoming connection request from dead socket {incomingSocket}");
                return;
            }

            if (hostProductId == result.RemoteUserId)
            {
                var p2p = EOSSDKComponent.GetP2PInterface();
                if (p2p != null)
                {
                    var acceptOptions = new AcceptConnectionOptions
                    {
                        LocalUserId = EOSSDKComponent.LocalUserProductId,
                        RemoteUserId = result.RemoteUserId,
                        SocketId = result.SocketId
                    };
                    Result res = p2p.AcceptConnection(ref acceptOptions);
                    Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] AcceptConnection from host {result.RemoteUserId} (Socket={incomingSocket}) result={res}");
                }
                else
                {
                    Debug.LogError("[EosTransport/Client] Cannot AcceptConnection: GetP2PInterface() returned null!");
                }
            }
            else
            {
                Debug.LogError($"[EosTransport/Client] P2P Acceptance Request from unknown host ID. Expected: {hostProductId}, Received: {result.RemoteUserId}");
            }
        }

        protected override void OnReceiveInternalData(InternalMessages type, ProductUserId clientUserId, SocketId socketId)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] OnReceiveInternalData | Type={type}, From={clientUserId}, Socket={socketId.SocketName}, ExpectedSocket={this.socketId.SocketName}, ignoreAllMessages={ignoreAllMessages}, Connected={Connected}, isDisposed={isDisposed}");

            if (ignoreAllMessages)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] DROPPING internal message {type} because ignoreAllMessages=true!");
                return;
            }

            switch (type)
            {
                case InternalMessages.ACCEPT_CONNECT:
                    Connected = true;
                    Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] ACCEPT_CONNECT received -> Connection established! Invoking OnConnected.");
                    OnConnected.Invoke();
                    break;
                case InternalMessages.DISCONNECT:
                    Connected = false;
                    Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] DISCONNECT received from {clientUserId} -> Invoking OnDisconnected.");
                    OnDisconnected.Invoke();
                    break;
                default:
                    Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Received unknown internal message type: {type}");
                    break;
            }
        }

        public void Send(byte[] data, int channelId) => Send(hostProductId, socketId, data, (byte)channelId);

        protected override void OnConnectionFailed(ProductUserId remoteId)
        {
            Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] OnConnectionFailed | Remote={remoteId}, isDisposed={isDisposed}, Connected={Connected}, Error={Error}");
            if (isDisposed) return;
            OnDisconnected.Invoke();
        }

        public void EosNotInitialized()
        {
            Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] EosNotInitialized() -> Invoking OnDisconnected.");
            OnDisconnected.Invoke();
        }
    }
}
