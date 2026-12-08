using System;
using UnityEngine;
using Epic.OnlineServices.P2P;
using Epic.OnlineServices;
#if MIRROR
using Mirror;
#endif
using Epic.OnlineServices.Metrics;
using System.Collections;

namespace EpicTransport
{
#if MIRROR
    /// <summary>
    /// EOS Transport following the Mirror transport standard
    /// </summary>
    public class EosTransport : Transport
    {
        private const string EPIC_SCHEME = "epic";

        private Client client;
        private Server server;

        private Common activeNode;

        [SerializeField]
        public PacketReliability[] Channels = new PacketReliability[2] { PacketReliability.ReliableOrdered, PacketReliability.UnreliableUnordered };

        [Tooltip("Timeout for connecting in seconds.")]
        public int timeout = 8;

        /* [NEW FIX COMMENTED OUT] Relay fallback & inactivity watchdogs
        public int timeout = 15;
        public bool enableRelayFallback = true;
        public float clientInactivityTimeout = 12.0f;
        public float serverInactivityTimeout = 15.0f;
        private string relayFallbackHost = string.Empty;
        */

        [Tooltip("The max fragments used in fragmentation before throwing an error.")]
        public int maxFragments = 55;

        public float ignoreCachedMessagesAtStartUpInSeconds = 2.0f;
        private float ignoreCachedMessagesTimer = 0.0f;
        private bool? diagLastIgnoreState = null;

        public RelayControl relayControl = RelayControl.AllowRelays;

        /// <summary>
        /// Optional predicate to whitelist incoming P2P connections.
        /// If assigned, any remote ProductUserId returning false is rejected immediately via CloseConnection.
        /// </summary>
        public Func<ProductUserId, bool> ConnectionFilter;

        /// <summary>
        /// Cryptographically random socket identifier assigned per match session to prevent packet bleed across matches.
        /// </summary>
        public string MatchSessionSocketName { get; private set; } = string.Empty;

        [Header("Info")]
        [Tooltip("This will display your Epic Account ID when you start or connect to a server.")]
        public ProductUserId productUserId;

        private int packetId = 0;

        private void Awake()
        {
            Debug.Assert(Channels != null && Channels.Length > 0, "No channel configured for EOS Transport.");
            Debug.Assert(Channels.Length < byte.MaxValue, "Too many channels configured for EOS Transport");

            if (Channels[0] != PacketReliability.ReliableOrdered)
            {
                Debug.LogWarning("EOS Transport Channel[0] is not ReliableOrdered, Mirror expects Channel 0 to be ReliableOrdered, only change this if you know what you are doing.");
            }
            if (Channels[1] != PacketReliability.UnreliableUnordered)
            {
                Debug.LogWarning("EOS Transport Channel[1] is not UnreliableUnordered, Mirror expects Channel 1 to be UnreliableUnordered, only change this if you know what you are doing.");
            }

            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] Awake | timeout={timeout}s, ignoreCachedMessagesAtStartUpInSeconds={ignoreCachedMessagesAtStartUpInSeconds}s, relayControl={relayControl}");

            StartCoroutine("FetchEpicAccountId");
            StartCoroutine("ChangeRelayStatus");
        }

        private void LogIgnoreStateTransition(string caller, bool currentIgnore)
        {
            if (diagLastIgnoreState != currentIgnore)
            {
                diagLastIgnoreState = currentIgnore;
                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] {caller}: activeNode({activeNode?.GetType().Name}).ignoreAllMessages -> {currentIgnore} (timer={ignoreCachedMessagesTimer:F2}/{ignoreCachedMessagesAtStartUpInSeconds:F2}s)");
            }
        }

        public override void ClientEarlyUpdate()
        {
            EOSSDKComponent.Tick();

            if (activeNode != null)
            {
                ignoreCachedMessagesTimer += Time.deltaTime;

                if (ignoreCachedMessagesTimer <= ignoreCachedMessagesAtStartUpInSeconds)
                {
                    activeNode.ignoreAllMessages = true;
                    LogIgnoreStateTransition("ClientEarlyUpdate", true);
                }
                else
                {
                    activeNode.ignoreAllMessages = false;
                    LogIgnoreStateTransition("ClientEarlyUpdate", false);

                    if (client != null && !client.isConnecting)
                    {
                        Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ClientEarlyUpdate triggering client.Connect('{client.hostAddress}') | Initialized={EOSSDKComponent.Initialized}, timer={ignoreCachedMessagesTimer:F2}s");
                        if (EOSSDKComponent.Initialized)
                        {
                            client.Connect(client.hostAddress);
                        }
                        else
                        {
                            Debug.LogError("EOS not initialized");
                            client.EosNotInitialized();
                        }
                        client.isConnecting = true;
                    }
                }
            }

            if (enabled)
            {
                activeNode?.ReceiveData();
            }
        }

        public override void ClientLateUpdate() { }

        public override void ServerEarlyUpdate()
        {
            EOSSDKComponent.Tick();

            if (activeNode != null)
            {
                ignoreCachedMessagesTimer += Time.deltaTime;

                if (ignoreCachedMessagesTimer <= ignoreCachedMessagesAtStartUpInSeconds)
                {
                    activeNode.ignoreAllMessages = true;
                    LogIgnoreStateTransition("ServerEarlyUpdate", true);
                }
                else
                {
                    activeNode.ignoreAllMessages = false;
                    LogIgnoreStateTransition("ServerEarlyUpdate", false);
                }
            }

            if (enabled)
            {
                activeNode?.ReceiveData();
            }
        }

        public override void ServerLateUpdate() { }

        public override bool ClientConnected() => ClientActive() && client.Connected;
        public override void ClientConnect(string address)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ClientConnect('{address}') called | Initialized={EOSSDKComponent.Initialized}, ServerActive={ServerActive()}, ClientActive={ClientActive()}, clientError={(client != null ? client.Error.ToString() : "null")}, clientConnecting={(client != null ? client.isConnecting.ToString() : "null")}, ignoreTimer={ignoreCachedMessagesTimer:F2}s");

            if (!EOSSDKComponent.Initialized)
            {
                Debug.LogError("EOS not initialized. Client could not be started.");
                OnClientDisconnected.Invoke();
                return;
            }

            StartCoroutine("FetchEpicAccountId");

            if (ServerActive())
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ClientConnect BLOCKED: Transport already running as server!");
                return;
            }

            /* [NEW FIX COMMENTED OUT] Clean up errored client before recreating
            if (ClientActive() && client.Error)
            {
                client.Disconnect();
                client = null;
                activeNode = null;
            }
            */

            if (!ClientActive() || client.Error)
            {
                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] Creating Client for host {address} (replacingErrored={ClientActive()})");

                diagLastIgnoreState = null;
                client = Client.CreateClient(this, address);
                activeNode = client;

                if (EOSSDKComponent.CollectPlayerMetrics)
                {
                    // Start Metrics collection session
                    BeginPlayerSessionOptions sessionOptions = new BeginPlayerSessionOptions();
                    if (EOSSDKComponent.LocalUserAccountId != null)
                    {
                        sessionOptions.AccountId = EOSSDKComponent.LocalUserAccountId;
                    }
                    else if (!string.IsNullOrEmpty(EOSSDKComponent.LocalUserProductIdString))
                    {
                        sessionOptions.AccountId = (Utf8String)EOSSDKComponent.LocalUserProductIdString;
                    }
                    sessionOptions.ControllerType = UserControllerType.Unknown;
                    sessionOptions.DisplayName = EOSSDKComponent.DisplayName;
                    sessionOptions.GameSessionId = null;
                    sessionOptions.ServerIp = null;
                    Result result = EOSSDKComponent.GetMetricsInterface().BeginPlayerSession(ref sessionOptions);
                    if (result != Result.Success)
                    {
                        Debug.LogWarning("[EosTransport] BeginPlayerSession result: " + result);
                    }
                }
            }
            else
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ClientConnect BLOCKED: Client already running! (existingHost={client.hostAddress}, Connected={client.Connected}, isConnecting={client.isConnecting}, Error={client.Error})");
            }
        }

        public override void ClientConnect(Uri uri)
        {
            if (uri.Scheme != EPIC_SCHEME)
                throw new ArgumentException($"Invalid url {uri}, use {EPIC_SCHEME}://EpicAccountId instead", nameof(uri));

            ClientConnect(uri.Host);
        }

        public override void ClientSend(ArraySegment<byte> segment, int channelId)
        {
            Send(channelId, segment);
        }

        public override void ClientDisconnect()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ClientDisconnect() called | ClientActive={ClientActive()}");
            if (ClientActive())
            {
                Shutdown();
                OnClientDisconnected?.Invoke();
            }
        }
        public bool ClientActive() => client != null;

        public override bool ServerActive() => server != null;
        public override void ServerStart()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ServerStart() called | Initialized={EOSSDKComponent.Initialized}, ClientActive={ClientActive()}, ServerActive={ServerActive()}, ignoreTimer={ignoreCachedMessagesTimer:F2}s");

            if (!EOSSDKComponent.Initialized)
            {
                Debug.LogError("EOS not initialized. Server could not be started.");
                return;
            }

            StartCoroutine("FetchEpicAccountId");

            if (ClientActive())
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ServerStart BLOCKED: Transport already running as client!");
                return;
            }

            if (!ServerActive())
            {
                diagLastIgnoreState = null;
                MatchSessionSocketName = RandomString.Generate(20);
                server = Server.CreateServer(this, NetworkManager.singleton.maxConnections);
                activeNode = server;

                if (EOSSDKComponent.CollectPlayerMetrics)
                {
                    // Start Metrics collection session
                    BeginPlayerSessionOptions sessionOptions = new BeginPlayerSessionOptions();
                    if (EOSSDKComponent.LocalUserAccountId != null)
                    {
                        sessionOptions.AccountId = EOSSDKComponent.LocalUserAccountId;
                    }
                    else if (!string.IsNullOrEmpty(EOSSDKComponent.LocalUserProductIdString))
                    {
                        sessionOptions.AccountId = (Utf8String)EOSSDKComponent.LocalUserProductIdString;
                    }
                    sessionOptions.ControllerType = UserControllerType.Unknown;
                    sessionOptions.DisplayName = EOSSDKComponent.DisplayName;
                    sessionOptions.GameSessionId = null;
                    sessionOptions.ServerIp = null;
                    Result result = EOSSDKComponent.GetMetricsInterface().BeginPlayerSession(ref sessionOptions);
                    if (result != Result.Success)
                    {
                        Debug.LogWarning("[EosTransport] Server BeginPlayerSession result: " + result);
                    }
                }
            }
            else
            {
                Debug.LogError($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ServerStart BLOCKED: Server already started!");
            }
        }

        public override Uri ServerUri()
        {
            UriBuilder epicBuilder = new UriBuilder
            {
                Scheme = EPIC_SCHEME,
                Host = EOSSDKComponent.LocalUserProductIdString
            };

            return epicBuilder.Uri;
        }

        public override void ServerSend(int connectionId, ArraySegment<byte> segment, int channelId)
        {
            if (ServerActive())
            {
                Send(channelId, segment, connectionId);
            }
        }
        public override void ServerDisconnect(int connectionId)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ServerDisconnect(connId={connectionId}) | ServerActive={ServerActive()}");
            server.Disconnect(connectionId);
        }
        public override string ServerGetClientAddress(int connectionId) => ServerActive() ? server.ServerGetClientAddress(connectionId) : string.Empty;
        public override void ServerStop()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ServerStop() called | ServerActive={ServerActive()}");
            if (ServerActive())
            {
                Shutdown();
            }
        }

        private void Send(int channelId, ArraySegment<byte> segment, int connectionId = int.MinValue)
        {
            if (segment.Offset != 0)
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] Send() received NON-ZERO segment.Offset={segment.Offset} (Count={segment.Count})!");
            }

            Packet[] packets = GetPacketArray(channelId, segment);

            for (int i = 0; i < packets.Length; i++)
            {
                if (connectionId == int.MinValue)
                {
                    if (client == null)
                    {
                        Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] Send() found client==null -> invoking OnClientDisconnected");
                        OnClientDisconnected.Invoke();
                        return;
                    }

                    client.Send(packets[i].ToBytes(), channelId);
                }
                else
                {
                    server.SendAll(connectionId, packets[i].ToBytes(), channelId);
                }
            }

            packetId++;
        }

        private Packet[] GetPacketArray(int channelId, ArraySegment<byte> segment)
        {
            int packetCount = Mathf.CeilToInt((float)segment.Count / (float)GetMaxSinglePacketSize(channelId));
            Packet[] packets = new Packet[packetCount];

            for (int i = 0; i < segment.Count; i += GetMaxSinglePacketSize(channelId))
            {
                int fragment = i / GetMaxSinglePacketSize(channelId);

                packets[fragment] = new Packet();
                packets[fragment].id = packetId;
                packets[fragment].fragment = fragment;
                packets[fragment].moreFragments = (segment.Count - i) > GetMaxSinglePacketSize(channelId);
                packets[fragment].data = new byte[segment.Count - i > GetMaxSinglePacketSize(channelId) ? GetMaxSinglePacketSize(channelId) : segment.Count - i];
                // OLD CODE RESTORED (new fix used segment.Offset + i):
                Array.Copy(segment.Array, i, packets[fragment].data, 0, packets[fragment].data.Length);
            }

            return packets;
        }

        public override void Shutdown()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] Shutdown() called | serverNotNull={server != null}, clientNotNull={client != null}, activeNode={activeNode?.GetType().Name ?? "null"}");

            try
            {
                if (EOSSDKComponent.Initialized && EOSSDKComponent.CollectPlayerMetrics)
                {
                    var metrics = EOSSDKComponent.GetMetricsInterface();
                    if (metrics != null)
                    {
                        EndPlayerSessionOptions endSessionOptions = new EndPlayerSessionOptions();
                        bool hasId = false;
                        if (EOSSDKComponent.LocalUserAccountId != null)
                        {
                            endSessionOptions.AccountId = EOSSDKComponent.LocalUserAccountId;
                            hasId = true;
                        }
                        else if (!string.IsNullOrEmpty(EOSSDKComponent.LocalUserProductIdString))
                        {
                            endSessionOptions.AccountId = (Utf8String)EOSSDKComponent.LocalUserProductIdString;
                            hasId = true;
                        }

                        if (hasId)
                        {
                            metrics.EndPlayerSession(ref endSessionOptions);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[EosTransport] Shutdown metrics error: " + ex.Message);
            }

            /* [NEW FIX COMMENTED OUT] Nulling references before try/catch Shutdown
            Server serverToShutdown = server;
            Client clientToDisconnect = client;
            server = null;
            client = null;
            activeNode = null;
            */

            server?.Shutdown();
            client?.Disconnect();

            server = null;
            client = null;
            activeNode = null;
            diagLastIgnoreState = null;

            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] Shutdown() finished cleanly.");
        }

        public int GetMaxSinglePacketSize(int channelId) => P2PInterface.MAX_PACKET_SIZE - 10; // 1159 bytes, we need to remove 10 bytes for the packet header (id (4 bytes) + fragment (4 bytes) + more fragments (1 byte)) 

        public override int GetMaxPacketSize(int channelId) => P2PInterface.MAX_PACKET_SIZE * maxFragments;

        public override int GetBatchThreshold(int channelId) => P2PInterface.MAX_PACKET_SIZE; // Use P2PInterface.MAX_PACKET_SIZE as everything above will get fragmentated and will be counter effective to batching

        public override bool Available()
        {
            try
            {
                return EOSSDKComponent.Initialized;
            }
            catch
            {
                return false;
            }
        }

        private IEnumerator FetchEpicAccountId()
        {
            while (!EOSSDKComponent.Initialized)
            {
                yield return null;
            }

            productUserId = EOSSDKComponent.LocalUserProductId;
        }

        private IEnumerator ChangeRelayStatus()
        {
            while (!EOSSDKComponent.Initialized)
            {
                yield return null;
            }

            var p2p = EOSSDKComponent.GetP2PInterface();
            var setRelayControlOptions = new SetRelayControlOptions
            {
                RelayControl = relayControl
            };

            Result relayRes = p2p.SetRelayControl(ref setRelayControlOptions);
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] SetRelayControl({relayControl}) result={relayRes}");

            var queryNatOptions = new QueryNATTypeOptions();
            p2p.QueryNATType(ref queryNatOptions, null, (ref OnQueryNATTypeCompleteInfo info) =>
            {
                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] QueryNATType complete | Result={info.ResultCode}, NATType={info.NATType}");
            });
        }

        public void ResetIgnoreMessagesAtStartUpTimer()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ResetIgnoreMessagesAtStartUpTimer() (was {ignoreCachedMessagesTimer:F2}s -> 0s)");
            ignoreCachedMessagesTimer = 0;
            diagLastIgnoreState = null;
        }

        private void OnDestroy()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] OnDestroy() | activeNode={activeNode?.GetType().Name ?? "null"}");
            if (activeNode != null)
            {
                Shutdown();
            }
        }
    }
#else
    /// <summary>
    /// Stub fallback when Mirror is not installed.
    /// </summary>
    public class EosTransport : MonoBehaviour
    {
    }
#endif
}
