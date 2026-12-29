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
        private const float EstablishedWithoutAcceptTimeoutSeconds = 4.0f;
        private const int PeerResetSettleDelayMs = 350;
        private const int MinPhaseTimeoutSeconds = 8;
        private const int MinPhase2TimeoutSeconds = 10;

        public SocketId socketId;
        public ProductUserId serverId;

        public bool Connected { get; private set; }
        public bool Error { get; private set; }

        private event Action<ArraySegment<byte>, int> OnReceivedData;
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
        private bool isInPhase2;
        private bool isUsingRelayFallback;
        private bool disconnectNotified;
        private float peerEstablishedAtTime = -1f;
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
            c.OnReceivedData += (data, channel) => transport.OnClientDataReceived.Invoke(data, channel);

            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] CreateClient | Host={host}, Socket={c.socketId.SocketName}, Timeout={c.ConnectionTimeout.TotalSeconds:F0}s, LocalPUID={EOSSDKComponent.LocalUserProductIdString}");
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
                RelayControl phase1Relay = startWithRelayFallback ? RelayControl.ForceRelays : transport.relayControl;
                isUsingRelayFallback = phase1Relay == RelayControl.ForceRelays;
                transport.ApplyRelayControl(phase1Relay);

                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect Phase 1 | Host={host}, Relay={phase1Relay}, Timeout={ConnectionTimeout.TotalSeconds:F0}s, Socket={socketId.SocketName}");
                bool connectedPhase1 = await RunHandshakePhaseAsync(ConnectionTimeout, allowWedgedPeerFastAbort: true, cancelToken.Token);

                if (!connectedPhase1 && !isDisposed && !cancelToken.IsCancellationRequested && !Connected)
                {
                    float elapsedPhase1 = Time.unscaledTime - startTime;
                    bool hadEstablishedWithoutAccept = peerEstablishedAtTime >= 0f;
                    isInPhase2 = true;

                    global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Phase 1 did not receive ACCEPT_CONNECT after {elapsedPhase1:F1}s (peerEstablishedWithoutAccept={hadEstablishedWithoutAccept}). Resetting PeerConnection (SocketId=ALL) and retrying on fresh socket...");

                    // Force EOS to tear down any wedged shared WebRTC PeerConnection (e.g., from EOSFriendSignal) and rebuild fresh.
                    ResetPeerConnection(hostProductId, socketId);

                    await Task.Delay(PeerResetSettleDelayMs, cancelToken.Token);

                    if (!isDisposed && !cancelToken.IsCancellationRequested && !Connected)
                    {
                        socketId = new SocketId { SocketName = RandomString.Generate(20) };
                        peerEstablishedAtTime = -1f;

                        if (transport.enableRelayFallback && transport.relayControl != RelayControl.ForceRelays)
                        {
                            isUsingRelayFallback = true;
                            transport.ApplyRelayControl(RelayControl.ForceRelays);
                            transport.RecordRelayFallbackForHost(host);
                        }

                        TimeSpan phase2Timeout = TimeSpan.FromSeconds(Math.Max(MinPhase2TimeoutSeconds, transport.timeout));
                        global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect Phase 2 | Host={host}, ForceRelays={isUsingRelayFallback}, Timeout={phase2Timeout.TotalSeconds:F0}s, FreshSocket={socketId.SocketName}");
                        await RunHandshakePhaseAsync(phase2Timeout, allowWedgedPeerFastAbort: false, cancelToken.Token);
                    }
                }

                OnConnected -= SetConnectedComplete;

                    if (!isDisposed && !cancelToken.IsCancellationRequested && !Connected)
                    {
                        float totalElapsed = Time.unscaledTime - startTime;
                        Debug.LogError($"[EosTransport/Client] Connection to host {host} timed out after {totalElapsed:F1}s (ForceRelays: {isUsingRelayFallback}, Socket: {socketId.SocketName}).");
                        Error = true;
                        CloseP2PSessionWithUser(hostProductId, socketId);
                        NotifyDisconnectedOnce();
                    }
                else if (Connected)
                            {
                                float totalElapsed = Time.unscaledTime - startTime;
                                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect() succeeded in {totalElapsed:F2}s (Phase2={isInPhase2}, ForceRelays={isUsingRelayFallback}, Socket={socketId.SocketName})");
                            }
            }
            catch (OperationCanceledException)
            {
                float elapsed = Time.unscaledTime - startTime;
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Connect() cancelled after {elapsed:F2}s");
            }
            catch (FormatException)
            {
                Debug.LogError($"[EosTransport/Client] Connection string '{host}' was not in the right format. Expected a valid ProductUserId.");
                Error = true;
                NotifyDisconnectedOnce();
            }
            catch (Exception ex)
            {
                Debug.LogError($"[EosTransport/Client] Connect exception: {ex}");
                Error = true;
                NotifyDisconnectedOnce();
            }
            finally
            {
                    OnConnected -= SetConnectedComplete;
            }
        }

        private async Task<bool> RunHandshakePhaseAsync(TimeSpan phaseTimeout, bool allowWedgedPeerFastAbort, CancellationToken token)
        {
            phaseInterrupted = new TaskCompletionSource<bool>();
            peerEstablishedAtTime = -1f;
            float deadline = Time.unscaledTime + (float)phaseTimeout.TotalSeconds;
            int resendIntervalMs = Mathf.RoundToInt(ConnectResendIntervalSeconds * 1000f);

            while (!isDisposed && !token.IsCancellationRequested && !Connected)
            {
                float now = Time.unscaledTime;
                float remainingSec = deadline - now;
                if (remainingSec <= 0f)
                {
                    break;
                }

                // If EOS claimed Connection Established (e.g., on an already-established PeerConnection)
                // yet zero ACCEPT_CONNECT arrived for 4s, the underlying WebRTC tunnel is wedged — abort Phase 1 early to reset it!
                if (allowWedgedPeerFastAbort && peerEstablishedAtTime >= 0f && (now - peerEstablishedAtTime) >= EstablishedWithoutAcceptTimeoutSeconds)
                {
                    global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Wedged PeerConnection detected: EOS established socket {socketId.SocketName} {(now - peerEstablishedAtTime):F1}s ago, but no ACCEPT_CONNECT received.");
                    return false;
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

        protected override void OnPeerEstablished(ProductUserId remoteId, SocketId establishedSocket, ConnectionEstablishedType connectionType, NetworkConnectionType networkType)
        {
            if (isDisposed || Connected || remoteId != hostProductId || !IsTransportSocket(establishedSocket, remoteId))
            {
                return;
            }

            peerEstablishedAtTime = Time.unscaledTime;
            // Immediately push a CONNECT packet right after the socket transitions to established.
            SendInternal(hostProductId, socketId, InternalMessages.CONNECT);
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
                global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] No packets received from host {hostAddress} for {silentSeconds:F1}s. Resetting stalled P2P session and disconnecting.");
                Connected = false;
                Error = true;
                ResetPeerConnection(hostProductId, socketId);
                NotifyDisconnectedOnce();
            }
        }

        public void Disconnect()
        {
            if (isDisposed) return;

            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Disconnect() | Host={hostAddress}, Socket={socketId.SocketName}, Connected={Connected}");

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

        protected override void OnReceiveData(ArraySegment<byte> data, ProductUserId clientUserId, int channel)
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
                    global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] AcceptConnection from host {result.RemoteUserId} (Socket={result.SocketId.Value.SocketName}) -> {res}");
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
                    global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] ACCEPT_CONNECT received -> Connection established! (ForceRelays={isUsingRelayFallback}, Socket={socketId.SocketName})");
                    OnConnected?.Invoke();
                    break;
                case InternalMessages.DISCONNECT:
                    Connected = false;
                    global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] DISCONNECT received from host {hostAddress}.");
                    CloseP2PSessionWithUser(hostProductId, socketId);
                    NotifyDisconnectedOnce();
                    break;
                default:
                    Debug.LogWarning($"[EosTransport/Client] Received unknown message type: {type}");
                    break;
            }
        }

        public void Send(ArraySegment<byte> data, int channelId)
        {
            if (isDisposed || hostProductId == null) return;
            Send(hostProductId, socketId, data, (byte)channelId);
        }

        protected override void OnConnectionFailed(ProductUserId remoteId)
        {
            if (isDisposed) return;

            // During Phase 1 handshake (before Connected), let Connect() immediately reset the PeerConnection and run Phase 2.
            if (!Connected && !isInPhase2 && phaseInterrupted != null)
            {
                global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][Client] Phase 1 closed/failed early for {remoteId} -> escalating immediately to Phase 2.");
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
