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

        [Tooltip("Timeout per connection handshake phase in seconds.")]
        public int timeout = 15;

        [Tooltip("Automatically retry using Epic ForceRelays if Phase 1 handshake times out or stalls on a wedged peer.")]
        public bool enableRelayFallback = true;

        [Tooltip("Disconnect client if no packets arrive from the host for this many seconds (0 to disable).")]
        public float clientInactivityTimeout = 12.0f;

        [Tooltip("Disconnect a remote client on the host if no packets arrive from it for this many seconds (0 to disable).")]
        public float serverInactivityTimeout = 15.0f;

        [Tooltip("The max fragments used in fragmentation before throwing an error.")]
        public int maxFragments = 55;

        [Tooltip("Legacy startup delay field kept for prefab compatibility; no longer drops incoming P2P connections.")]
        public float ignoreCachedMessagesAtStartUpInSeconds = 0.0f;

        public RelayControl relayControl = RelayControl.AllowRelays;
        private string relayFallbackHost = string.Empty;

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

        internal bool ShouldUseRelayFallbackForHost(string host)
        {
            return !string.IsNullOrEmpty(host) &&
                   !string.IsNullOrEmpty(relayFallbackHost) &&
                   string.Equals(relayFallbackHost, host, StringComparison.OrdinalIgnoreCase);
        }

        internal void RecordRelayFallbackForHost(string host)
        {
            relayFallbackHost = host ?? string.Empty;
        }

        internal void ApplyRelayControl(RelayControl control)
        {
            var p2p = EOSSDKComponent.GetP2PInterface();
            if (p2p == null) return;

            var setRelayControlOptions = new SetRelayControlOptions
            {
                RelayControl = control
            };
            Result res = p2p.SetRelayControl(ref setRelayControlOptions);
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ApplyRelayControl({control}) -> {res}");
        }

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

            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] Awake | timeout={timeout}s, enableRelayFallback={enableRelayFallback}, clientInactivity={clientInactivityTimeout}s, serverInactivity={serverInactivityTimeout}s, relayControl={relayControl}");

            StartCoroutine("FetchEpicAccountId");
            StartCoroutine("ChangeRelayStatus");
        }

        public override void ClientEarlyUpdate()
        {
                EOSSDKComponent.Tick();

            if (client == null)
            {
                return;
            }

            client.ignoreAllMessages = false;

                if (!client.isConnecting)
                {
                        client.isConnecting = true;
                    if (EOSSDKComponent.Initialized)
                    {
                        client.Connect(client.hostAddress);
                    }
                    else
                    {
                        Debug.LogError("[EosTransport] EOS not initialized.");
                        client.EosNotInitialized();
                    }
                }

                if (enabled && client != null)
                {
                    client.ReceiveData();
                    client?.UpdateInactivityWatchdog(Time.unscaledDeltaTime);
                }
        }

        public override void ClientLateUpdate() { }

        public override void ServerEarlyUpdate()
        {
            EOSSDKComponent.Tick();

                if (server == null)
                {
                    return;
                }

                server.ignoreAllMessages = false;

            if (enabled && server != null)
            {
                server.ReceiveData();
                server?.UpdateInactivityWatchdog(Time.unscaledDeltaTime);
            }
        }

        public override void ServerLateUpdate() { }

        public override bool ClientConnected() => ClientActive() && client.Connected;
        public override void ClientConnect(string address)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ClientConnect('{address}') | Initialized={EOSSDKComponent.Initialized}, ServerActive={ServerActive()}, ClientActive={ClientActive()}");

            if (!EOSSDKComponent.Initialized)
            {
                Debug.LogError("EOS not initialized. Client could not be started.");
                OnClientDisconnected.Invoke();
                return;
            }

            StartCoroutine("FetchEpicAccountId");

            if (ServerActive())
            {
                Debug.LogError("Transport already running as server!");
                return;
            }

            if (ClientActive() && client.Error)
            {
                client.Disconnect();
                client = null;
                activeNode = null;
            }

                if (!ClientActive())
                {
                    if (!ShouldUseRelayFallbackForHost(address))
                    {
                        relayFallbackHost = string.Empty;
                    }

                    client = Client.CreateClient(this, address);
                    activeNode = client;

                    if (EOSSDKComponent.CollectPlayerMetrics)
                    {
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
                    Debug.LogError("[EosTransport] Client already running!");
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
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ClientDisconnect() | ClientActive={ClientActive()}");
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
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ServerStart() | Initialized={EOSSDKComponent.Initialized}, ClientActive={ClientActive()}, ServerActive={ServerActive()}");

            if (!EOSSDKComponent.Initialized)
            {
                Debug.LogError("EOS not initialized. Server could not be started.");
                return;
            }

            StartCoroutine("FetchEpicAccountId");

            if (ClientActive())
            {
                Debug.LogError("Transport already running as client!");
                return;
            }

            if (!ServerActive())
            {
                relayFallbackHost = string.Empty;
                ApplyRelayControl(relayControl);

                MatchSessionSocketName = RandomString.Generate(20);
                server = Server.CreateServer(this, NetworkManager.singleton.maxConnections);
                activeNode = server;

                if (EOSSDKComponent.CollectPlayerMetrics)
                {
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
                Debug.LogError("Server already started!");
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
        public override void ServerDisconnect(int connectionId) => server?.Disconnect(connectionId);
        public override string ServerGetClientAddress(int connectionId) => ServerActive() ? server.ServerGetClientAddress(connectionId) : string.Empty;
        public override void ServerStop()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] ServerStop() | ServerActive={ServerActive()}");
            if (ServerActive())
            {
                Shutdown();
            }
        }

        private void Send(int channelId, ArraySegment<byte> segment, int connectionId = int.MinValue)
        {
            Packet[] packets = GetPacketArray(channelId, segment);

            for (int i = 0; i < packets.Length; i++)
            {
                if (connectionId == int.MinValue)
                {
                    if (client == null)
                    {
                        OnClientDisconnected.Invoke();
                        return;
                    }

                    client.Send(packets[i].ToBytes(), channelId);
                }
                else if (server != null)
                        {
                            server.SendAll(connectionId, packets[i].ToBytes(), channelId);
                        }
            }

            packetId++;
        }

        private Packet[] GetPacketArray(int channelId, ArraySegment<byte> segment)
        {
            int maxSingleSize = GetMaxSinglePacketSize(channelId);
            int packetCount = Mathf.CeilToInt((float)segment.Count / (float)maxSingleSize);
            Packet[] packets = new Packet[packetCount];

                for (int i = 0; i < segment.Count; i += maxSingleSize)
                {
                    int fragment = i / maxSingleSize;
                    int chunkLength = (segment.Count - i) > maxSingleSize ? maxSingleSize : (segment.Count - i);

                    packets[fragment] = new Packet();
                    packets[fragment].id = packetId;
                    packets[fragment].fragment = fragment;
                    packets[fragment].moreFragments = (segment.Count - i) > maxSingleSize;
                    packets[fragment].data = new byte[chunkLength];
                    Array.Copy(segment.Array, segment.Offset + i, packets[fragment].data, 0, chunkLength);
                }

            return packets;
        }

        public override void Shutdown()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] Shutdown() | serverNotNull={server != null}, clientNotNull={client != null}");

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

            Server serverToShutdown = server;
            Client clientToDisconnect = client;
            server = null;
            client = null;
            activeNode = null;

            try
            {
                serverToShutdown?.Shutdown();
            }
            catch (Exception ex)
            {
                Debug.LogError("[EosTransport] Server shutdown error: " + ex.Message);
            }

            try
            {
                clientToDisconnect?.Disconnect();
            }
            catch (Exception ex)
            {
                Debug.LogError("[EosTransport] Client disconnect error: " + ex.Message);
            }
        }

        public int GetMaxSinglePacketSize(int channelId) => P2PInterface.MAX_PACKET_SIZE - 10;

        public override int GetMaxPacketSize(int channelId) => P2PInterface.MAX_PACKET_SIZE * maxFragments;

        public override int GetBatchThreshold(int channelId) => P2PInterface.MAX_PACKET_SIZE;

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
            ApplyRelayControl(relayControl);

            var queryNatOptions = new QueryNATTypeOptions();
            p2p.QueryNATType(ref queryNatOptions, null, (ref OnQueryNATTypeCompleteInfo info) =>
            {
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EosTransport] QueryNATType complete | Result={info.ResultCode}, NATType={info.NATType}");
            });
        }

        public void ResetIgnoreMessagesAtStartUpTimer()
        {
        }

        private void OnDestroy()
        {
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
