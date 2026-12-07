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
        private const float ConnectResendIntervalSeconds = 1.5f;
        private const int MinPhaseTimeoutSeconds = 8;
        private const int MinRelayFallbackTimeoutSeconds = 10;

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
        private TaskCompletionSource<bool> connectedComplete;
        private TaskCompletionSource<bool> phaseInterrupted;
        private CancellationTokenSource cancelToken;
        private bool isDisposed;
        private bool isUsingRelayFallback;
        private bool disconnectNotified;
        private float silentSeconds;

        private Client(EosTransport transport) : base(transport)
        {
            ConnectionTimeout = TimeSpan.FromSeconds(Math.Max(MinPhaseTimeoutSeconds, transport.timeout));
        }

        public static Client CreateClient(EosTransport transport, string host)
        {
            Client c = new Client(transport);

            c.hostAddress = host;
            c.socketId = new SocketId() { SocketName = RandomString.Generate(20) };

            c.OnConnected += () => transport.OnClientConnected.Invoke();
            c.OnDisconnected += () => transport.OnClientDisconnected.Invoke();
            c.OnReceivedData += (data, channel) => transport.OnClientDataReceived.Invoke(new ArraySegment<byte>(data), channel);

            return c;
        }

        public async void Connect(string host)
        {
            cancelToken = new CancellationTokenSource();
            float startTime = Time.unscaledTime;

            try
            {
                hostProductId = ProductUserId.FromString(host);
                if (hostProductId == null || !hostProductId.IsValid())
                {
                    throw new FormatException($"Invalid ProductUserId: '{host}'");
                }

                serverId = hostProductId;
                connectedComplete = new TaskCompletionSource<bool>();
                OnConnected += SetConnectedComplete;

                bool startWithRelayFallback = transport.enableRelayFallback && transport.ShouldUseRelayFallbackForHost(host);
                if (startWithRelayFallback)
                {
                    isUsingRelayFallback = true;
                    transport.ApplyRelayControl(RelayControl.ForceRelays);
                    Debug.Log($"[EosTransport/Client] Connecting to host {host} using ForceRelays (cached fallback, Socket: {socketId.SocketName}).");
                    await RunHandshakePhaseAsync(host, TimeSpan.FromSeconds(Math.Max(MinRelayFallbackTimeoutSeconds, transport.timeout)), cancelToken.Token);
                }
                else
                {
                    transport.ApplyRelayControl(transport.relayControl);
                    Debug.Log($"[EosTransport/Client] Connecting to host {host} (RelayControl: {transport.relayControl}, Timeout: {ConnectionTimeout.TotalSeconds:F0}s, Socket: {socketId.SocketName}).");
                    bool connectedPhase1 = await RunHandshakePhaseAsync(host, ConnectionTimeout, cancelToken.Token);

                    if (!connectedPhase1 && !isDisposed && !cancelToken.IsCancellationRequested && !Connected &&
                        transport.enableRelayFallback && transport.relayControl != RelayControl.ForceRelays)
                    {
                        float elapsedPhase1 = Time.unscaledTime - startTime;
                        Debug.LogWarning($"[EosTransport/Client] Handshake to host {host} did not complete after {elapsedPhase1:F1}s. Retrying with ForceRelays on a fresh socket...");

                                CloseP2PSessionWithUser(hostProductId, socketId);
                                socketId = new SocketId { SocketName = RandomString.Generate(20) };
                                isUsingRelayFallback = true;
                                transport.ApplyRelayControl(RelayControl.ForceRelays);
                                transport.RecordRelayFallbackForHost(host);

                                TimeSpan phase2Timeout = TimeSpan.FromSeconds(Math.Max(MinRelayFallbackTimeoutSeconds, transport.timeout));
                                await RunHandshakePhaseAsync(host, phase2Timeout, cancelToken.Token);
                            }
                        }

                        OnConnected -= SetConnectedComplete;

                        if (!isDisposed && !cancelToken.IsCancellationRequested && !Connected)
                        {
                            float totalElapsed = Time.unscaledTime - startTime;
                            Debug.LogError($"[EosTransport/Client] Connection to host {host} timed out after {totalElapsed:F1}s (ForceRelays: {isUsingRelayFallback}). Please verify the host is currently running and reachable.");
                            Error = true;
                            CloseP2PSessionWithUser(hostProductId, socketId);
                            NotifyDisconnectedOnce();
                        }
                    }
            catch (OperationCanceledException)
            {
                // Connection cancelled by Disconnect()
            }
            catch (FormatException)
            {
                Debug.LogError("[EosTransport/Client] Connection string was not in the right format. Expected a valid ProductUserId.");
                Error = true;
                NotifyDisconnectedOnce();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[EosTransport/Client] Connect exception: {ex.Message}");
                Error = true;
                NotifyDisconnectedOnce();
            }
            finally
            {
                    OnConnected -= SetConnectedComplete;
            }
        }

        private async Task<bool> RunHandshakePhaseAsync(string host, TimeSpan phaseTimeout, CancellationToken token)
        {
            phaseInterrupted = new TaskCompletionSource<bool>();
            float deadline = Time.unscaledTime + (float)phaseTimeout.TotalSeconds;
            int resendIntervalMs = Mathf.RoundToInt(ConnectResendIntervalSeconds * 1000f);

            while (!isDisposed && !token.IsCancellationRequested && !Connected)
            {
                float remainingSec = deadline - Time.unscaledTime;
                if (remainingSec <= 0f)
                {
                    break;
                }

                SendInternal(hostProductId, socketId, InternalMessages.CONNECT);

                int waitMs = Math.Min(resendIntervalMs, Math.Max(50, Mathf.RoundToInt(remainingSec * 1000f)));
                Task delayTask = Task.Delay(waitMs, token);
                Task completed = await Task.WhenAny(connectedComplete.Task, phaseInterrupted.Task, delayTask);

                if (completed == connectedComplete.Task || Connected)
                {
                    return true;
                }

                if (completed == phaseInterrupted.Task)
                {
                    return false;
                }
            }

            return Connected;
        }

        public void UpdateInactivityWatchdog(float deltaTime)
        {
            if (!Connected || isDisposed || transport.clientInactivityTimeout <= 0f)
            {
                return;
            }

            // Clamp per-frame delta so a single synchronous scene-load stall never falsely trips the watchdog.
            silentSeconds += Mathf.Min(Mathf.Max(0f, deltaTime), 0.5f);
            if (silentSeconds >= transport.clientInactivityTimeout)
            {
                Debug.LogWarning($"[EosTransport/Client] No packets received from host {hostAddress} for {silentSeconds:F1}s. Disconnecting stalled P2P session.");
                Connected = false;
                Error = true;
                CloseP2PSessionWithUser(hostProductId, socketId);
                NotifyDisconnectedOnce();
            }
        }

        public void Disconnect()
        {
            if (isDisposed) return;

            isDisposed = true;
            bool wasConnected = Connected;
            Connected = false;
            cancelToken?.Cancel();

                ProductUserId targetHost = hostProductId ?? serverId;
            SocketId currentSocket = socketId;
            serverId = null;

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
        }

        private void SetConnectedComplete() => connectedComplete?.TrySetResult(true);

        private void NotifyDisconnectedOnce()
        {
            if (isDisposed || disconnectNotified) return;
            disconnectNotified = true;
            OnDisconnected?.Invoke();
        }

        protected override void OnReceiveData(byte[] data, ProductUserId clientUserId, int channel)
        {
                if (isDisposed || ignoreAllMessages)
                {
                    return;
                }

            if (clientUserId != hostProductId)
            {
                Debug.LogWarning($"[EosTransport/Client] Ignored data packet from unexpected peer {clientUserId}.");
                return;
            }

            silentSeconds = 0f;
            OnReceivedData?.Invoke(data, channel);
        }

        protected override bool IsTransportSocket(SocketId remoteSocketId, ProductUserId remoteId)
        {
            if (string.IsNullOrEmpty(remoteSocketId.SocketName) || string.IsNullOrEmpty(socketId.SocketName)) return false;
            return string.Equals(remoteSocketId.SocketName, socketId.SocketName, StringComparison.OrdinalIgnoreCase);
        }

        protected override void OnNewConnection(ref OnIncomingConnectionRequestInfo result)
        {
            // Ignore incoming requests on sockets that do not belong to this Mirror client (e.g., EOSFriendSignalChannel)
            if (isDisposed || !result.SocketId.HasValue || string.IsNullOrEmpty(socketId.SocketName) ||
                !string.Equals(result.SocketId.Value.SocketName, socketId.SocketName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

                if (deadSockets.Contains(result.SocketId.Value.SocketName))
                {
                    Debug.LogWarning("[EosTransport/Client] Ignoring incoming connection request from dead socket.");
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
                    if (res != Result.Success)
                    {
                        Debug.LogWarning($"[EosTransport/Client] AcceptConnection from host {result.RemoteUserId} returned: {res}");
                    }
                }
                else
                {
                    Debug.LogError("[EosTransport/Client] Cannot AcceptConnection: GetP2PInterface() returned null!");
                }
            }
            else
            {
                Debug.LogWarning($"[EosTransport/Client] P2P Acceptance Request from unknown host ID. Expected: {hostProductId}, Received: {result.RemoteUserId}");
            }
        }

        protected override void OnReceiveInternalData(InternalMessages type, ProductUserId clientUserId, SocketId incomingSocketId)
        {
                if (isDisposed || ignoreAllMessages)
                {
                    return;
                }

            if (clientUserId != hostProductId || !IsTransportSocket(incomingSocketId, clientUserId))
            {
                return;
            }

            silentSeconds = 0f;

            switch (type)
            {
                case InternalMessages.ACCEPT_CONNECT:
                    if (Connected)
                    {
                        return;
                    }
                    Connected = true;
                    Debug.Log($"[EosTransport/Client] Connection established with host {hostAddress} (ForceRelays: {isUsingRelayFallback}, Socket: {socketId.SocketName}).");
                    OnConnected?.Invoke();
                    break;
                case InternalMessages.DISCONNECT:
                    Connected = false;
                    Debug.Log($"[EosTransport/Client] Received DISCONNECT from host {hostAddress}.");
                    CloseP2PSessionWithUser(hostProductId, socketId);
                    NotifyDisconnectedOnce();
                    break;
                default:
#if UNITY_EDITOR
                    Debug.LogWarning($"[EosTransport/Client] Received unknown message type: {type}");
#endif
                    break;
            }
        }

        public void Send(byte[] data, int channelId)
        {
            if (isDisposed || hostProductId == null) return;
            Send(hostProductId, socketId, data, (byte)channelId);
        }

        protected override void OnConnectionFailed(ProductUserId remoteId)
        {
            if (isDisposed) return;

            // During Phase 1 handshake (before Connected), let Connect() escalate immediately to ForceRelays instead of aborting Mirror.
            if (!Connected && !isUsingRelayFallback && transport.enableRelayFallback &&
                transport.relayControl != RelayControl.ForceRelays && phaseInterrupted != null)
            {
                phaseInterrupted.TrySetResult(true);
                return;
            }

            Connected = false;
            Error = true;
            NotifyDisconnectedOnce();
        }

        public void EosNotInitialized()
        {
            Error = true;
            NotifyDisconnectedOnce();
        }
    }
}