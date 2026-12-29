using System;
using System.Collections.Generic;
#if MIRROR
using Mirror;
#endif
using UnityEngine;
using UnityEngine.SceneManagement;
using EpicTransport;
using EOS.Auth;
using EOS.Core;

namespace EOS.P2P
{
#if MIRROR
    [RequireComponent(typeof(EosTransport))]
    [DisallowMultipleComponent]
    public class EOSNetworkManager : NetworkManager, INetworkSessionService
    {
        [Header("Reconnection")]
        [Tooltip("When enabled, clients who disconnect, crash, or log out mid-match automatically rejoin if the match is still active.")]
        [SerializeField] private bool autoRejoinMatch = true;

        private bool _isVoluntaryDisconnect;
        private Coroutine _switchHostCoroutine;

        public static EOSNetworkManager Instance => singleton as EOSNetworkManager;

        public event Action OnUnexpectedClientDisconnect;
        public Func<NetworkConnectionToClient, string> CustomDisplayNameResolver { get; set; }
        public Func<string, string> CustomAddressDisplayNameResolver { get; set; }
        public Func<string, bool> ConnectionValidator { get; set; }

        bool INetworkSessionService.IsServerActive => NetworkServer.active;
        bool INetworkSessionService.IsClientConnected => NetworkClient.isConnected;
        bool INetworkSessionService.IsClientActive => NetworkClient.active;
        string INetworkSessionService.CurrentHostAddress
        {
            get
            {
                if (NetworkServer.active) return ConnectManager.Instance?.LocalProductUserIdString;
                if (NetworkClient.isConnected || NetworkClient.active) return networkAddress;
                return null;
            }
        }
        bool INetworkSessionService.AutoRejoinMatch => autoRejoinMatch;
        int INetworkSessionService.MaxConnections
        {
            get => maxConnections;
            set => maxConnections = Mathf.Max(1, value);
        }
        void INetworkSessionService.StartHost(string targetScene) => StartEosHost(targetScene);
        void INetworkSessionService.StartClient(string hostAddress) => StartEosClient(hostAddress);
        void INetworkSessionService.StopNetwork() => StopNetwork();
        bool INetworkSessionService.IsPlayerInSession(string productUserId, string displayName) => IsPlayerInSession(productUserId, displayName);

        private EosTransport _eosTransport;

        public override void OnValidate()
        {
            base.OnValidate();
#if UNITY_EDITOR
            if (UnityEditor.EditorUtility.IsPersistent(this))
            {
                return;
            }

            if (playerPrefab == null) Debug.LogWarning("[EOSNetworkManager] Player Prefab is null!", this);
            if (string.IsNullOrEmpty(offlineScene)) Debug.LogWarning("[EOSNetworkManager] Offline Scene is null!", this);
            if (string.IsNullOrEmpty(onlineScene)) Debug.LogWarning("[EOSNetworkManager] Online Scene is null!", this);
#endif
        }

        public override void Awake()
        {
            base.Awake();
            if (singleton != this)
            {
                DestroyImmediate(this);
                return;
            }

            TryGetComponent(out _eosTransport);
            NetworkService.Current = this;
            SessionAuthCoordinator.OnBeforeLogout += HandleBeforeLogout;
        }

        public override void OnDestroy()
        {
            SessionAuthCoordinator.OnBeforeLogout -= HandleBeforeLogout;
            base.OnDestroy();
            if (NetworkService.Current == (INetworkSessionService)this)
            {
                NetworkService.Current = new NullNetworkSessionService();
            }
        }

        private void HandleBeforeLogout()
        {
            if (!NetworkServer.active && !NetworkClient.active) return;

            _isVoluntaryDisconnect = true;
            string savedOfflineScene = offlineScene;
            offlineScene = string.Empty;

            if (NetworkServer.active && NetworkClient.isConnected)
            {
                StopHost();
            }
            else
            {
                if (NetworkClient.active) StopClient();
                if (NetworkServer.active) StopServer();
            }

            offlineScene = savedOfflineScene;
        }

        #region Connection Handlers

        public void StartEosHost(string targetScene = null)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StartEosHost(targetScene='{targetScene}') | ServerActive={NetworkServer.active}, ClientActive={NetworkClient.active}, maxConnections={maxConnections}");
            CancelSwitchHostRoutine();
            _isVoluntaryDisconnect = false;
            onlineScene = targetScene;
            StartHost();
        }

        public void StartEosClient(string hostProductUserId)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StartEosClient(host='{hostProductUserId}') | ServerActive={NetworkServer.active}, ClientActive={NetworkClient.active}, ClientConnected={NetworkClient.isConnected}, TransportClientActive={_eosTransport?.ClientActive()}, TransportServerActive={_eosTransport?.ServerActive()}");

            if (string.IsNullOrEmpty(hostProductUserId))
            {
                Debug.LogWarning("[EOSNetworkManager] StartEosClient called with null or empty hostProductUserId.");
                return;
            }

            CancelSwitchHostRoutine();
            _isVoluntaryDisconnect = false;

            if (NetworkServer.active || NetworkClient.active || (_eosTransport != null && (_eosTransport.ClientActive() || _eosTransport.ServerActive())))
            {
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] Starting SwitchHostRoutine for host='{hostProductUserId}'");
                _switchHostCoroutine = StartCoroutine(SwitchHostRoutine(hostProductUserId));
                return;
            }

            networkAddress = hostProductUserId;
            StartClient();
        }

        public void ConnectToHost(string hostProductUserId) => StartEosClient(hostProductUserId);

        private void CancelSwitchHostRoutine()
        {
            if (_switchHostCoroutine != null)
            {
                StopCoroutine(_switchHostCoroutine);
                _switchHostCoroutine = null;
                _isVoluntaryDisconnect = false;
            }
        }

        private System.Collections.IEnumerator SwitchHostRoutine(string hostProductUserId)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] SwitchHostRoutine BEGIN -> target='{hostProductUserId}' | ServerActive={NetworkServer.active}, ClientActive={NetworkClient.active}, ClientConnected={NetworkClient.isConnected}");
            _isVoluntaryDisconnect = NetworkServer.active || NetworkClient.active || NetworkClient.isConnected;

            string savedOfflineScene = offlineScene;
            offlineScene = string.Empty;

            try
            {
                if (NetworkServer.active && NetworkClient.isConnected)
                {
                    StopHost();
                }
                else if (NetworkClient.active)
                {
                    StopClient();
                }
                else if (NetworkServer.active)
                {
                    StopServer();
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[EOSNetworkManager] Exception while stopping previous network session: {ex.Message}");
            }

            // Wait for Mirror and transport to cleanly finish shutting down
            float timeout = Time.unscaledTime + 2.0f;
            while ((NetworkClient.active || NetworkServer.active) && Time.unscaledTime < timeout)
            {
                yield return null;
            }

            if (NetworkClient.active)
            {
                NetworkClient.Shutdown();
            }
            if (NetworkServer.active)
            {
                NetworkServer.Shutdown();
            }
            if (_eosTransport != null && (_eosTransport.ClientActive() || _eosTransport.ServerActive()))
            {
                _eosTransport.Shutdown();
            }

            yield return null;

            offlineScene = savedOfflineScene;
            _isVoluntaryDisconnect = false;
            _switchHostCoroutine = null;

            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] SwitchHostRoutine calling StartClient() -> host='{hostProductUserId}'");
            networkAddress = hostProductUserId;
            StartClient();
        }

        public void StopNetwork()
        {
            bool wasActive = NetworkServer.active || NetworkClient.active || NetworkClient.isConnected;
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StopNetwork() | wasActive={wasActive}, ServerActive={NetworkServer.active}, ClientActive={NetworkClient.active}, ClientConnected={NetworkClient.isConnected}, TransportClientActive={_eosTransport?.ClientActive()}, TransportServerActive={_eosTransport?.ServerActive()}");
            CancelSwitchHostRoutine();

            // Only mark voluntary disconnect when Mirror is actually stopping an active session;
            // otherwise _isVoluntaryDisconnect would leak as true into the next StartClient()!
            _isVoluntaryDisconnect = wasActive;

            if (NetworkServer.active && NetworkClient.isConnected)
            {
                StopHost();
            }
            else
            {
                if (NetworkClient.active || NetworkClient.isConnected)
                {
                    StopClient();
                }
                if (NetworkServer.active)
                {
                    StopServer();
                }
            }

            if (_eosTransport != null && (_eosTransport.ClientActive() || _eosTransport.ServerActive()))
            {
                _eosTransport.Shutdown();
            }

            if (!NetworkServer.active && !NetworkClient.active && !NetworkClient.isConnected)
            {
                _isVoluntaryDisconnect = false;
            }

            if (!string.IsNullOrEmpty(offlineScene))
            {
                string currentScene = SceneManager.GetActiveScene().name;
                string targetSceneName = System.IO.Path.GetFileNameWithoutExtension(offlineScene);

                if (currentScene != offlineScene && currentScene != targetSceneName)
                {
                    global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StopNetwork() loading offlineScene='{offlineScene}' (current='{currentScene}')");
                    SceneManager.LoadScene(offlineScene);
                }
            }
        }

        public bool StartMatch(string sceneName)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StartMatch('{sceneName}') | ServerActive={NetworkServer.active}");
            if (NetworkServer.active)
            {
                ServerChangeScene(sceneName);
                return true;
            }
            return false;
        }

        public override void OnStartClient()
        {
            _isVoluntaryDisconnect = false;
            base.OnStartClient();
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnStartClient | networkAddress='{networkAddress}'");
        }

        public override void OnClientConnect()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnClientConnect | clientLoadedScene={clientLoadedScene}, ready={NetworkClient.ready}, localPlayer={NetworkClient.localPlayer != null}");
            // Mirror architecture: OnClientConnect handles Ready & AddPlayer only when no scene is loaded.
            // When an online scene is used (like GameScene), Mirror's OnClientSceneChanged will
            // trigger Ready and AddPlayer once the scene load finishes.
            if (!clientLoadedScene)
            {
                if (!NetworkClient.ready)
                {
                    NetworkClient.Ready();
                }

                if (autoCreatePlayer && NetworkClient.localPlayer == null)
                {
                    NetworkClient.AddPlayer();
                }
            }
        }

        public override void OnClientSceneChanged()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnClientSceneChanged | scene='{SceneManager.GetActiveScene().name}', isConnected={NetworkClient.isConnected}, ready={NetworkClient.ready}");
            base.OnClientSceneChanged();
        }

        public override void OnClientDisconnect()
        {
            base.OnClientDisconnect();

            bool wasVoluntary = _isVoluntaryDisconnect;
            _isVoluntaryDisconnect = false;

            global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnClientDisconnect | host='{networkAddress}', wasVoluntary={wasVoluntary}, scene='{SceneManager.GetActiveScene().name}'");

            if (wasVoluntary)
            {
                return;
            }

            OnUnexpectedClientDisconnect?.Invoke();
        }

        public override void OnStopClient()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnStopClient | TransportClientActive={_eosTransport?.ClientActive()}");
            base.OnStopClient();
            _isVoluntaryDisconnect = false;
        }

        public override void OnStartServer()
        {
            _isVoluntaryDisconnect = false;
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnStartServer | onlineScene='{onlineScene}', offlineScene='{offlineScene}', activeScene='{SceneManager.GetActiveScene().name}'");
            base.OnStartServer();
            _eosTransport.ConnectionFilter = ValidateTransportConnection;

            if (string.IsNullOrEmpty(networkSceneName) || networkSceneName == offlineScene)
            {
                string activePath = UnityEngine.SceneManagement.SceneManager.GetActiveScene().path;
                networkSceneName = !string.IsNullOrEmpty(activePath) ? activePath : UnityEngine.SceneManagement.SceneManager.GetActiveScene().name;
            }
        }

        public override void OnServerConnect(NetworkConnectionToClient conn)
        {
            base.OnServerConnect(conn);
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnServerConnect | connId={conn.connectionId}, address='{conn.address}', totalConns={NetworkServer.connections.Count}");
        }

        public override void OnServerReady(NetworkConnectionToClient conn)
        {
            base.OnServerReady(conn);
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnServerReady | connId={conn.connectionId}, address='{conn.address}'");
        }

        public override void OnServerDisconnect(NetworkConnectionToClient conn)
        {
            global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnServerDisconnect | connId={conn.connectionId}, address='{conn.address}'");
            base.OnServerDisconnect(conn);
        }

        public override void OnServerSceneChanged(string sceneName)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnServerSceneChanged | scene='{sceneName}'");
            base.OnServerSceneChanged(sceneName);
        }

        private bool ValidateTransportConnection(Epic.OnlineServices.ProductUserId remoteUserId)
        {
            if (remoteUserId == null || !remoteUserId.IsValid())
            {
                global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] ValidateTransportConnection -> FALSE (null/invalid PUID)");
                return false;
            }

            bool result = ConnectionValidator == null || ConnectionValidator.Invoke(remoteUserId.ToString());
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] ValidateTransportConnection({remoteUserId}) -> {result}");
            return result;
        }

        public override void OnStopServer()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnStopServer | TransportServerActive={_eosTransport?.ServerActive()}");
            base.OnStopServer();
            _isVoluntaryDisconnect = false;
        }

        #endregion

        #region Server-Authoritative Spawning Overrides
        public override void OnServerAddPlayer(NetworkConnectionToClient conn)
        {
            Transform startPos = GetStartPosition();
            GameObject playerInstance = startPos != null
                ? Instantiate(playerPrefab, startPos.position, startPos.rotation)
                : Instantiate(playerPrefab);

            string playerName = GetPlayerDisplayName(conn);
            playerInstance.name = $"{playerPrefab.name} [{playerName}]";
            NetworkServer.AddPlayerForConnection(conn, playerInstance);
        }

        public string GetPlayerDisplayName(NetworkConnectionToClient conn)
        {
            if (CustomDisplayNameResolver != null)
            {
                string resolvedName = CustomDisplayNameResolver.Invoke(conn);
                if (!string.IsNullOrWhiteSpace(resolvedName))
                {
                    return resolvedName;
                }
            }

            if (CustomAddressDisplayNameResolver != null && !string.IsNullOrEmpty(conn.address))
            {
                string resolvedName = CustomAddressDisplayNameResolver.Invoke(conn.address);
                if (!string.IsNullOrWhiteSpace(resolvedName))
                {
                    return resolvedName;
                }
            }

            if (conn is LocalConnectionToClient || conn.connectionId == 0)
            {
                return !string.IsNullOrWhiteSpace(EOSSDKManager.LocalDisplayName)
                    ? EOSSDKManager.LocalDisplayName
                    : "Host";
            }

            return !string.IsNullOrEmpty(conn.address)
                ? conn.address
                : $"Player {conn.connectionId}";
        }
        #endregion

        public bool IsPlayerInSession(string productUserId, string displayName = null)
        {
            if (!NetworkServer.active && !NetworkClient.isConnected) return false;

            // If we are a client connected to host
            if (!string.IsNullOrEmpty(productUserId) && string.Equals(networkAddress, productUserId, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // If server active, check all connections
            if (NetworkServer.active)
            {
                foreach (var conn in NetworkServer.connections.Values)
                {
                    if (conn == null) continue;
                    if (!string.IsNullOrEmpty(productUserId) && string.Equals(conn.address, productUserId, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                    if (!string.IsNullOrEmpty(displayName))
                    {
                        string name = GetPlayerDisplayName(conn);
                        if (string.Equals(name, displayName, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }

            // On client side in Mirror, check NetworkClient.spawned player game objects
            if (NetworkClient.isConnected)
            {
                foreach (var identity in NetworkClient.spawned.Values)
                {
                    if (identity == null) continue;
                    if (!string.IsNullOrEmpty(displayName) && identity.gameObject.name.IndexOf(displayName, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

    }
#else
    [DisallowMultipleComponent]
    public class EOSNetworkManager : MonoBehaviour, INetworkSessionService
    {
        public static EOSNetworkManager Instance => null;

        public event Action OnUnexpectedClientDisconnect;

        bool INetworkSessionService.IsServerActive => false;
        bool INetworkSessionService.IsClientConnected => false;
        bool INetworkSessionService.IsClientActive => false;
        string INetworkSessionService.CurrentHostAddress => null;
        bool INetworkSessionService.AutoRejoinMatch => false;
        int INetworkSessionService.MaxConnections { get; set; }
        void INetworkSessionService.StartHost(string targetScene) => StartEosHost(targetScene);
        void INetworkSessionService.StartClient(string hostAddress) => StartEosClient(hostAddress);
        void INetworkSessionService.StopNetwork() => StopNetwork();
        Func<string, string> INetworkSessionService.CustomAddressDisplayNameResolver { get; set; }
        Func<string, bool> INetworkSessionService.ConnectionValidator { get; set; }
        bool INetworkSessionService.IsPlayerInSession(string productUserId, string displayName) => false;
        public bool IsPlayerInSession(string productUserId, string displayName = null) => false;

        public void StartEosHost(string targetScene = null)
        {
            Debug.LogWarning("[EOSNetworkManager] Mirror is not installed. StartEosHost skipped.");
        }

        public void StartEosClient(string hostProductUserId)
        {
            Debug.LogWarning("[EOSNetworkManager] Mirror is not installed. StartEosClient skipped.");
        }

        public void ConnectToHost(string hostProductUserId) => StartEosClient(hostProductUserId);

        public void StopNetwork()
        {
        }

        public bool StartMatch(string sceneName)
        {
            Debug.LogWarning("[EOSNetworkManager] Mirror is not installed. StartMatch skipped.");
            return false;
        }
    }
#endif
}