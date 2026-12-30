using System;
using System.Collections.Generic;
using EOS.Auth;
using EOS.Core;
using EOS.Notification;
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;
using Epic.OnlineServices.Platform;
using UnityEngine.Assertions;

namespace EOS.Lobby
{
    /// <summary>
    /// Facade implementing ILobby by delegating to focused session, attribute, and notification services.
    /// </summary>
    public class LobbyManager : ILobby
    {
        public const string JoinCodeKey = "JOIN_CODE";
        public const string HostAddressKey = "HOST_ADDRESS";
        public const string MatchStartedKey = "MATCH_STARTED";
        public const string AllowJoinInProgressKey = "ALLOW_JOIN_IN_PROGRESS";
        public const string AllowedRejoinersKey = "ALLOWED_REJOINERS";
        public const string ReadyKey = "READY";
        public const string DisplayNameKey = "DISPLAY_NAME";
        public const string HostNameKey = "HOST_NAME";

        public static Func<string, string> ExternalDisplayNameResolver { get; set; }

        /// <summary>
        /// Optional delegate for custom lobby join code generation (e.g., 5-character short codes provided by test components).
        /// When null, CurrentLobbyId is used directly as the join code.
        /// </summary>
        public static Func<string> CustomJoinCodeGenerator { get; set; }

        public string CurrentLobbyId => _state.CurrentLobbyId;
        public string CurrentJoinCode => _state.CurrentJoinCode;
        public int CurrentMemberCount => _state.CurrentMemberCount;
        public uint CurrentMaxMembers => _state.CurrentMaxMembers > 0 ? _state.CurrentMaxMembers : _state.MaxLobbyMembers;
        public uint MaxLobbyMembers
        {
            get => _state.MaxLobbyMembers;
            set
            {
                _state.MaxLobbyMembers = Math.Max(1u, value);
                if (_boundNetworkService != null)
                {
                    _boundNetworkService.MaxConnections = (int)_state.MaxLobbyMembers;
                }
            }
        }
        public bool IsInLobby => _state.IsInLobby;
        public bool IsLobbyOwner => _state.IsLobbyOwner;
        public bool AreAllJoinersReady => _state.AreAllJoinersReady;
        public bool IsCleaningOrphan => _state.IsCleaningOrphan;
        public bool HasGameStarted => _state.HasGameStarted;
        public bool AllowJoinInProgress
        {
            get => _state.AllowJoinInProgress;
            set => _state.AllowJoinInProgress = value;
        }
        public bool UseShortJoinCode
        {
            get => _state.UseShortJoinCode;
            set => _state.UseShortJoinCode = value;
        }
        public bool IsReconnecting => _state.IsReconnecting;
        public bool HasReconnectSession => _rejoin.HasReconnectSession;
        public string ReconnectLobbyId => _rejoin.ReconnectLobbyId;
        public ProductUserId LocalProductUserId => _state.LocalProductUserId;
        public string CurrentHostAddress => _state.EffectiveHostAddress;
        public bool IsLocalReady => _attributes.IsMemberReady(_state.LocalProductUserId);

        public event Action<string> OnLobbyCreated;
        public event Action<string> OnLobbyJoined;
        public event Action OnLobbyLeft;
        public event Action<ProductUserId> OnPlayerJoined;
        public event Action<ProductUserId> OnPlayerLeft;
        public event Action<string> OnLobbyError;
        public event Action<string> OnGameStarted;
        public event Action<bool> OnReadyStatusChanged;
        public event Action OnLobbyUpdated;
        public event Action<LobbyInviteCallbackData> OnLobbyInviteReceived;
        public event Action<bool, string> OnReconnectStateChanged;

        private readonly PlatformInterface _platformHandle;
        private readonly LobbyInterface _lobbyHandle;
        private readonly LobbySessionState _state = new();
        private readonly LobbyAttributeService _attributes;
        private readonly LobbyNotificationListener _notifications;
        private readonly LobbySessionService _sessions;
        private readonly LobbyRejoinService _rejoin;
        private INetworkSessionService _boundNetworkService;
        private Action _pendingLogoutCallback;
        private (ProductUserId UserId, string LobbyId, string HostAddress, string JoinCode) _preservedLogoutRejoin;

        private static LobbyManager _instance;
        public static LobbyManager Instance => _instance ??=
            (EOSSDKManager.PlatformInterface != null
                ? new LobbyManager(EOSSDKManager.PlatformInterface)
                : null);

        public LobbyManager(PlatformInterface platformInterface = null)
        {
            _platformHandle = platformInterface ?? EOSSDKManager.PlatformInterface;
            Assert.IsNotNull(_platformHandle, "[LobbyManager] PlatformInterface must not be null.");

            _lobbyHandle = _platformHandle.GetLobbyInterface();
            Assert.IsNotNull(_lobbyHandle, "[LobbyManager] LobbyInterface failed to initialize.");

            _attributes = new LobbyAttributeService(
                _lobbyHandle,
                _state,
                CompleteOperation,
                HandleReadyStatusChanged);

            _notifications = new LobbyNotificationListener(_lobbyHandle, _state, _attributes);
            _notifications.OnInviteReceived += HandleLobbyInviteReceived;
            _notifications.OnLobbyUpdated += HandleLobbyUpdated;
            _notifications.OnGameStarted += HandleGameStarted;
            _notifications.OnPlayerJoined += HandlePlayerJoined;
            _notifications.OnPlayerLeft += HandlePlayerLeft;
            _notifications.OnUnexpectedLeft += HandleUnexpectedLobbyLeft;
            _notifications.OnDisconnected += HandleLobbyDisconnected;

            _sessions = new LobbySessionService(
                _lobbyHandle,
                _state,
                _attributes,
                _notifications,
                HandleLobbyCreated,
                HandleLobbyJoined,
                HandleLobbyLeft,
                HandleGameStarted,
                CompleteOperation,
                CompleteOperation);

            _rejoin = new LobbyRejoinService(_state, _sessions, _notifications);
            _rejoin.OnReconnectStateChanged += HandleReconnectStateChanged;
            _sessions.SetOrphanMatchHandler(_rejoin.SaveReconnectSession);

            _notifications.SubscribeToInviteNotifications();
            EOSSDKManager.OnShutdown += Dispose;
            SessionAuthCoordinator.BeforeLogoutAsync = HandleBeforeLogoutAsync;

            NetworkService.OnCurrentChanged += BindNetworkService;
            BindNetworkService(NetworkService.Current);
        }

        private void BindNetworkService(INetworkSessionService service)
        {
            if (_boundNetworkService != null)
            {
                _boundNetworkService.OnUnexpectedClientDisconnect -= HandleNetworkDisconnect;
                if (_boundNetworkService.ConnectionValidator == ValidateIncomingP2PConnection)
                {
                    _boundNetworkService.ConnectionValidator = null;
                }
            }

            _boundNetworkService = service;
            _boundNetworkService.OnUnexpectedClientDisconnect -= HandleNetworkDisconnect;
            _boundNetworkService.OnUnexpectedClientDisconnect += HandleNetworkDisconnect;
            _boundNetworkService.ConnectionValidator = ValidateIncomingP2PConnection;
            _boundNetworkService.MaxConnections = (int)CurrentMaxMembers;
        }

        private void HandleLobbyCreated(string code) => OnLobbyCreated?.Invoke(code);
        private void HandleLobbyJoined(string host) => OnLobbyJoined?.Invoke(host);
        private void HandleLobbyLeft() => OnLobbyLeft?.Invoke();
        private void HandleGameStarted(string host) => OnGameStarted?.Invoke(host);
        private void HandleReadyStatusChanged(bool ready) => OnReadyStatusChanged?.Invoke(ready);
        private void HandleLobbyUpdated() => OnLobbyUpdated?.Invoke();
        private void HandleLobbyInviteReceived(LobbyInviteCallbackData invite) => OnLobbyInviteReceived?.Invoke(invite);
        private void HandlePlayerJoined(ProductUserId userId) => OnPlayerJoined?.Invoke(userId);
        private void HandlePlayerLeft(ProductUserId userId) => OnPlayerLeft?.Invoke(userId);
        private void HandleReconnectStateChanged(bool isReconnecting, string message) => OnReconnectStateChanged?.Invoke(isReconnecting, message);

        // AI implementation: Server-authoritative P2P connection whitelist check when AllowJoinInProgress is false.
        private bool ValidateIncomingP2PConnection(string productUserId)
        {
            if (!_state.IsInLobby || !_state.IsLobbyOwner || !_state.HasGameStarted || _state.AllowJoinInProgress)
            {
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyManager] ValidateIncomingP2PConnection({productUserId}) -> ALLOW (bypass: IsInLobby={_state.IsInLobby}, IsOwner={_state.IsLobbyOwner}, HasGameStarted={_state.HasGameStarted}, AllowJIP={_state.AllowJoinInProgress})");
                return true;
            }

            if (_state.IsRejoinAllowed(productUserId))
            {
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyManager] ValidateIncomingP2PConnection({productUserId}) -> ALLOW (whitelisted, count={_state.AllowedRejoiners.Count})");
                return true;
            }

            // Fallback: allow users currently in the active EOS lobby even if they joined right as StartGame snapshotted.
            ProductUserId puid = ProductUserId.FromString(productUserId);
            if (puid != null && puid.IsValid() && _state.TryCopyCurrentDetails(_lobbyHandle, out LobbyDetails details))
            {
                bool isMember = LobbySessionState.IsUserMemberOfLobby(details, puid);
                details.Release();
                if (isMember)
                {
                    _state.AllowedRejoiners.Add(productUserId);
                    global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyManager] ValidateIncomingP2PConnection({productUserId}) -> ALLOW (live lobby member fallback)");
                    return true;
                }
            }

            global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyManager] ValidateIncomingP2PConnection({productUserId}) -> DENY (AllowedRejoinersCount={_state.AllowedRejoiners.Count})");
            return false;
        }

        private void HandleLobbyDisconnected(string error)
        {
            global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyManager] HandleLobbyDisconnected | error='{error}'");
            if (!_rejoin.HandleLobbyDisconnected())
            {
                OnLobbyLeft?.Invoke();
                OnLobbyError?.Invoke(error);
            }
        }

        private void HandleBeforeLogoutAsync(Action onComplete)
        {
            bool preserveRejoin = !_state.IsLobbyOwner && (_state.HasGameStarted || _state.IsReconnecting);
            if (preserveRejoin)
            {
                ProductUserId localPuid = _state.LocalProductUserId ?? ConnectManager.Instance?.LocalProductUserId;
                string lobbyId = _state.IsInLobby ? _state.CurrentLobbyId : _state.PendingRejoinLobbyId;
                string hostAddress = _state.IsInLobby ? _state.CurrentHostAddress : _state.PendingRejoinHostAddress;
                string joinCode = _state.IsInLobby ? _state.CurrentJoinCode : _state.PendingRejoinJoinCode;
                _preservedLogoutRejoin = (localPuid, lobbyId, hostAddress, joinCode);
            }
            else
            {
                _preservedLogoutRejoin = default;
            }

            _rejoin.CancelReconnect(clearPreferences: !preserveRejoin, leaveOrphanLobby: false);
            _state.ClearLastSession();
            _pendingLogoutCallback = onComplete;
            _sessions.LeaveLobby(HandleLogoutLeaveCompleted, notifyLeft: false);
        }

        private void HandleLogoutLeaveCompleted(bool success)
        {
            if (_preservedLogoutRejoin.UserId != null && !string.IsNullOrEmpty(_preservedLogoutRejoin.LobbyId))
            {
                LobbyPreferences.SetInLobby(
                    _preservedLogoutRejoin.UserId,
                    _preservedLogoutRejoin.LobbyId,
                    isOwner: false,
                    inMatch: true,
                    _preservedLogoutRejoin.HostAddress,
                    _preservedLogoutRejoin.JoinCode);
            }
            _preservedLogoutRejoin = default;

            Action callback = _pendingLogoutCallback;
            _pendingLogoutCallback = null;
            callback?.Invoke();
        }

        private void HandleUnexpectedLobbyLeft(string error)
        {
            _rejoin.CancelReconnect(clearPreferences: true);
            _sessions.ResetState();
            OnLobbyLeft?.Invoke();

            if (NetworkService.Current.IsClientActive || NetworkService.Current.IsServerActive)
            {
                NetworkService.Current.StopNetwork();
            }

            if (OnLobbyError != null)
            {
                OnLobbyError.Invoke(error);
            }
            else if (!string.IsNullOrEmpty(error))
            {
                NotificationManager.Show(error, NotificationType.Warning);
            }
        }

        public void CreateLobby(uint maxMembers, Action<bool, string> onComplete = null)
        {
            if (_state.IsReconnecting) _rejoin.CancelReconnect(clearPreferences: true);
            _sessions.CreateLobby(maxMembers, onComplete);
        }

        public void CheckAndCleanOrphanLobbyOnLogin(Action onComplete = null)
            => _sessions.CheckAndCleanOrphanLobbyOnLogin(onComplete);

        public void JoinLobbyByCode(string joinCode, Action<bool, string> onComplete = null)
        {
            if (_state.IsReconnecting) _rejoin.CancelReconnect(clearPreferences: true);
            _sessions.JoinLobbyByCode(joinCode, onComplete);
        }

        public void JoinLobbyByInvite(string inviteId, Action<bool, string> onComplete = null)
        {
            if (_state.IsReconnecting) _rejoin.CancelReconnect(clearPreferences: true);
            _sessions.JoinLobbyByInvite(inviteId, onComplete);
        }

        public void SendInvite(ProductUserId targetUserId, Action<bool, string> onComplete = null)
            => _sessions.SendInvite(targetUserId, onComplete);

        public void RejectInvite(string inviteId, Action<bool, string> onComplete = null)
            => _sessions.RejectInvite(inviteId, onComplete);

        public void LeaveLobby(Action<bool> onComplete = null)
        {
            if (_state.IsInLobby && !_state.IsLobbyOwner)
            {
                _state.SetLastSession(_state.CurrentLobbyId, _state.CurrentHostAddress, _state.CurrentJoinCode);
            }
            _rejoin.CancelReconnect(clearPreferences: true, leaveOrphanLobby: false);
            _sessions.LeaveLobby(onComplete);
        }

        public bool IsRejoinAllowed(string productUserId)
            => _state.IsRejoinAllowed(productUserId);

        public void CancelReconnect()
        {
            _rejoin.CancelReconnect(clearPreferences: true);
        }

        public void TryReconnectToLastSession(Action<bool, string> onComplete = null)
        {
            _rejoin.TryReconnectToLastSession(onComplete);
        }

        public void KickMember(ProductUserId targetUserId, Action<bool, string> onComplete = null)
            => _sessions.KickMember(targetUserId, onComplete);

        public void StartGame(Action<bool, string> onComplete = null)
            => _attributes.StartGame(onComplete);

        public void SetReadyStatus(bool isReady, Action<bool, string> onComplete = null)
            => _attributes.SetReadyStatus(isReady, onComplete);

        public void ToggleReadyStatus(Action<bool, string> onComplete = null)
            => _attributes.ToggleReadyStatus(onComplete);

        public void ResetLocalReadyStatus(Action<bool, string> onComplete = null)
            => _attributes.ResetLocalReadyStatus(onComplete);

        public void ResetMatchState(Action<bool, string> onComplete = null)
            => _attributes.ResetMatchState(onComplete);

        public void SetLocalMemberDisplayName(string displayName, Action<bool, string> onComplete = null)
            => _attributes.SetLocalMemberDisplayName(displayName, onComplete);

        public List<ProductUserId> GetCurrentMemberUserIds()
            => _attributes.GetCurrentMemberUserIds();

        public string GetMemberDisplayName(ProductUserId userId)
            => _attributes.GetMemberDisplayName(userId);

        public string ResolveDisplayName(string address)
            => _attributes.ResolveDisplayName(address);

        public bool IsMemberReady(ProductUserId userId)
            => _attributes.IsMemberReady(userId);

        public bool UpdateAndCheckReadyStatus()
            => _attributes.UpdateAndCheckReadyStatus();

        public void HandleNetworkDisconnect()
        {
            _rejoin.HandleUnexpectedNetworkDisconnect();
        }

        private void CompleteOperation(Action<bool, string> onComplete, bool success, string resultOrError = null)
        {
            if (!success)
            {
                OnLobbyError?.Invoke(resultOrError);
            }

            onComplete?.Invoke(success, resultOrError);
        }

        private void CompleteOperation(Action<bool> onComplete, bool success, string error = null)
        {
            if (!success)
            {
                OnLobbyError?.Invoke(error);
            }

            onComplete?.Invoke(success);
        }

        public void Dispose()
        {
            EOSSDKManager.OnShutdown -= Dispose;
            if (SessionAuthCoordinator.BeforeLogoutAsync == HandleBeforeLogoutAsync)
            {
                SessionAuthCoordinator.BeforeLogoutAsync = null;
            }
            NetworkService.OnCurrentChanged -= BindNetworkService;
            _rejoin.OnReconnectStateChanged -= HandleReconnectStateChanged;
            _rejoin.Dispose();

            if (_boundNetworkService != null)
            {
                _boundNetworkService.OnUnexpectedClientDisconnect -= HandleNetworkDisconnect;
                if (_boundNetworkService.ConnectionValidator == ValidateIncomingP2PConnection)
                {
                    _boundNetworkService.ConnectionValidator = null;
                }
                _boundNetworkService = null;
            }

            _instance = null;
            _notifications.Dispose();

            if (_state.IsLobbyOwner)
            {
                if (IsInLobby && _state.LocalProductUserId != null)
                {
                    var destroyOptions = new DestroyLobbyOptions
                    {
                        LobbyId = _state.CurrentLobbyId,
                        LocalUserId = _state.LocalProductUserId
                    };
                    _lobbyHandle.DestroyLobby(ref destroyOptions, _state.LocalProductUserId, HandleDisposeDestroyLobbyCallback);
                }
                else
                {
                    LobbyPreferences.ClearInLobby(_state.LocalProductUserId);
                }
                return;
            }

            bool preserveRejoin = _state.HasGameStarted || _state.IsReconnecting;
            if (preserveRejoin)
            {
                if (IsInLobby && _state.LocalProductUserId != null)
                {
                    var leaveOptions = new LeaveLobbyOptions
                    {
                        LobbyId = _state.CurrentLobbyId,
                        LocalUserId = _state.LocalProductUserId
                    };
                    _lobbyHandle.LeaveLobby(ref leaveOptions, null, null);
                }
                return;
            }

            LobbyPreferences.ClearInLobby(_state.LocalProductUserId);

            if (IsInLobby)
            {
                LeaveLobby();
            }
        }

        private static void HandleDisposeDestroyLobbyCallback(ref DestroyLobbyCallbackInfo data)
        {
            if (data.ResultCode == Result.Success && data.ClientData is ProductUserId puid)
            {
                LobbyPreferences.ClearInLobby(puid);
            }
        }
    }
}
