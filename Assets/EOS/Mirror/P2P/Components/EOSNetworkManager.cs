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
        /* [NEW FIX COMMENTED OUT] private Coroutine _switchHostCoroutine; */

        public static EOSNetworkManager Instance => singleton as EOSNetworkManager;

        public event Action OnUnexpectedClientDisconnect;
        public Func<NetworkConnectionToClient, string> CustomDisplayNameResolver { get; set; }
        public Func<string, string> CustomAddressDisplayNameResolver { get; set; }
        public Func<string, bool> ConnectionValidator { get; set; }

        bool INetworkSessionService.IsServerActive => NetworkServer.active;
        bool INetworkSessionService.IsClientConnected => NetworkClient.isConnected;
        bool INetworkSessionService.IsClientActive => NetworkClient.active;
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
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StartEosHost(targetScene='{targetScene}') | ServerActive={NetworkServer.active}, ClientActive={NetworkClient.active}, maxConnections={maxConnections}");
            /* [NEW FIX COMMENTED OUT] CancelSwitchHostRoutine(); */
            onlineScene = targetScene;
            StartHost();
        }

        public void StartEosClient(string hostProductUserId)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StartEosClient(host='{hostProductUserId}') | ServerActive={NetworkServer.active}, ClientActive={NetworkClient.active}, ClientConnected={NetworkClient.isConnected}, TransportClientActive={_eosTransport?.ClientActive()}, TransportServerActive={_eosTransport?.ServerActive()}");

            if (string.IsNullOrEmpty(hostProductUserId))
            {
                Debug.LogWarning("[EOSNetworkManager] StartEosClient called with null or empty hostProductUserId.");
                return;
            }

            /* [NEW FIX COMMENTED OUT]
            CancelSwitchHostRoutine();
            if (NetworkServer.active || NetworkClient.active || (_eosTransport != null && (_eosTransport.ClientActive() || _eosTransport.ServerActive())))
            {
                _switchHostCoroutine = StartCoroutine(SwitchHostRoutine(hostProductUserId));
                return;
            }
            */

            if (NetworkServer.active || NetworkClient.active)
            {
                Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] Starting SwitchHostRoutine for host='{hostProductUserId}'");
                StartCoroutine(SwitchHostRoutine(hostProductUserId));
                return;
            }

            networkAddress = hostProductUserId;
            StartClient();
        }

        public void ConnectToHost(string hostProductUserId) => StartEosClient(hostProductUserId);

        /* [NEW FIX COMMENTED OUT]
        private void CancelSwitchHostRoutine()
        {
            if (_switchHostCoroutine != null)
            {
                StopCoroutine(_switchHostCoroutine);
                _switchHostCoroutine = null;
                _isVoluntaryDisconnect = false;
            }
        }
        */

        private System.Collections.IEnumerator SwitchHostRoutine(string hostProductUserId)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] SwitchHostRoutine BEGIN -> target='{hostProductUserId}' | ServerActive={NetworkServer.active}, ClientActive={NetworkClient.active}, ClientConnected={NetworkClient.isConnected}");
            _isVoluntaryDisconnect = true;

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

            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] SwitchHostRoutine post-wait | ClientActive={NetworkClient.active}, ServerActive={NetworkServer.active}, TransportClientActive={_eosTransport?.ClientActive()}, TransportServerActive={_eosTransport?.ServerActive()}");

            if (NetworkClient.active)
            {
                NetworkClient.Shutdown();
            }
            if (NetworkServer.active)
            {
                NetworkServer.Shutdown();
            }

            /* [NEW FIX COMMENTED OUT]
            if (_eosTransport.ClientActive() || _eosTransport.ServerActive())
            {
                _eosTransport.Shutdown();
            }
            */

            yield return null;

            offlineScene = savedOfflineScene;
            _isVoluntaryDisconnect = false;

            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] SwitchHostRoutine calling StartClient() -> host='{hostProductUserId}'");
            networkAddress = hostProductUserId;
            StartClient();
        }

        public void StopNetwork()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StopNetwork() | ServerActive={NetworkServer.active}, ClientActive={NetworkClient.active}, ClientConnected={NetworkClient.isConnected}, TransportClientActive={_eosTransport?.ClientActive()}, TransportServerActive={_eosTransport?.ServerActive()}");
            /* [NEW FIX COMMENTED OUT] CancelSwitchHostRoutine(); */
            _isVoluntaryDisconnect = true;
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

            /* [NEW FIX COMMENTED OUT]
            if (_eosTransport.ClientActive() || _eosTransport.ServerActive())
            {
                _eosTransport.Shutdown();
            }
            */

            if (_eosTransport != null && (_eosTransport.ClientActive() || _eosTransport.ServerActive()))
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StopNetwork() finished Mirror stop, BUT EosTransport is STILL ACTIVE! (ClientActive={_eosTransport.ClientActive()}, ServerActive={_eosTransport.ServerActive()})");
            }

            if (!string.IsNullOrEmpty(offlineScene))
            {
                string currentScene = SceneManager.GetActiveScene().name;
                string targetSceneName = System.IO.Path.GetFileNameWithoutExtension(offlineScene);

                if (currentScene != offlineScene && currentScene != targetSceneName)
                {
                    Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StopNetwork() loading offlineScene='{offlineScene}' (current='{currentScene}')");
                    SceneManager.LoadScene(offlineScene);
                }
            }
        }

        public bool StartMatch(string sceneName)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] StartMatch('{sceneName}') | ServerActive={NetworkServer.active}");
            if (NetworkServer.active)
            {
                ServerChangeScene(sceneName);
                return true;
            }
            return false;
        }

        public override void OnStartClient()
        {
            base.OnStartClient();
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnStartClient | networkAddress='{networkAddress}'");
        }

        public override void OnClientConnect()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnClientConnect | clientLoadedScene={clientLoadedScene}, ready={NetworkClient.ready}, localPlayer={NetworkClient.localPlayer != null}");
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
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnClientSceneChanged | scene='{SceneManager.GetActiveScene().name}', isConnected={NetworkClient.isConnected}, ready={NetworkClient.ready}");
            base.OnClientSceneChanged();
        }

        public override void OnClientDisconnect()
        {
            base.OnClientDisconnect();

            bool wasVoluntary = _isVoluntaryDisconnect;
            _isVoluntaryDisconnect = false;

            Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnClientDisconnect | host='{networkAddress}', wasVoluntary={wasVoluntary}, scene='{SceneManager.GetActiveScene().name}'");

            if (wasVoluntary)
            {
                return;
            }

            OnUnexpectedClientDisconnect?.Invoke();
        }

        public override void OnStopClient()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnStopClient | TransportClientActive={_eosTransport?.ClientActive()}");
            base.OnStopClient();
            _isVoluntaryDisconnect = false;
        }

        public override void OnStartServer()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnStartServer | onlineScene='{onlineScene}', offlineScene='{offlineScene}', activeScene='{SceneManager.GetActiveScene().name}'");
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
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnServerConnect | connId={conn.connectionId}, address='{conn.address}', totalConns={NetworkServer.connections.Count}");
        }

        public override void OnServerReady(NetworkConnectionToClient conn)
        {
            base.OnServerReady(conn);
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnServerReady | connId={conn.connectionId}, address='{conn.address}'");
        }

        public override void OnServerDisconnect(NetworkConnectionToClient conn)
        {
            Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnServerDisconnect | connId={conn.connectionId}, address='{conn.address}'");
            base.OnServerDisconnect(conn);
        }

        public override void OnServerSceneChanged(string sceneName)
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnServerSceneChanged | scene='{sceneName}'");
            base.OnServerSceneChanged(sceneName);
        }

        private bool ValidateTransportConnection(Epic.OnlineServices.ProductUserId remoteUserId)
        {
            if (remoteUserId == null || !remoteUserId.IsValid())
            {
                Debug.LogWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] ValidateTransportConnection -> FALSE (null/invalid PUID)");
                return false;
            }

            bool result = ConnectionValidator == null || ConnectionValidator.Invoke(remoteUserId.ToString());
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] ValidateTransportConnection({remoteUserId}) -> {result}");
            return result;
        }

        public override void OnStopServer()
        {
            Debug.Log($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EOSNetworkManager] OnStopServer | TransportServerActive={_eosTransport?.ServerActive()}");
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