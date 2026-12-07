using System;
using EOS.Core;
using UnityEngine;
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using Epic.OnlineServices.Platform;

namespace EOS.Auth
{
    /// <summary>
    /// Core manager for the EOS Connect Interface.
    /// Responsible for ProductUserId session state and connecting across all external providers.
    /// </summary>
    public class ConnectManager
    {
        private static ConnectManager _instance;
        public static ConnectManager Instance => _instance ??=
            (EOSSDKManager.PlatformInterface != null
                ? new ConnectManager(EOSSDKManager.PlatformInterface)
                : null);

        public ProductUserId LocalProductUserId { get; private set; } = null;
        public string LocalProductUserIdString =>
            (LocalProductUserId != null && LocalProductUserId.IsValid()) ? LocalProductUserId.ToString() : string.Empty;
        public bool IsLoggedIn => LocalProductUserId != null && LocalProductUserId.IsValid();
        public static event Action<ProductUserId> OnLoginSuccess;

        public static void TriggerLoginSuccess(ProductUserId localUserId)
        {
            if (_instance != null)
            {
                _instance.LocalProductUserId = localUserId;
            }
            OnLoginSuccess?.Invoke(localUserId);
        }

        private readonly ConnectInterface _connectInterface;
        private ulong _authExpirationNotificationId = Common.INVALID_NOTIFICATIONID;
        private ExternalCredentialType? _activeCredentialType;
        private string _activeDisplayName;
        private bool _isRefreshingAuth;
        private int _sessionGeneration;
        private int _refreshGeneration;

        public ConnectManager(PlatformInterface platformInterface = null)
        {
            var platform = platformInterface ?? EOSSDKManager.PlatformInterface;
            _connectInterface = platform?.GetConnectInterface();

            var options = new AddNotifyAuthExpirationOptions();
            _authExpirationNotificationId = _connectInterface.AddNotifyAuthExpiration(ref options, this, OnAuthExpiration);

            EOSSDKManager.OnShutdown += HandleShutdown;
        }

        private void HandleShutdown()
        {
            EOSSDKManager.OnShutdown -= HandleShutdown;
            _sessionGeneration++;
            _isRefreshingAuth = false;
            _activeCredentialType = null;
            _activeDisplayName = null;
            LocalProductUserId = null;

            if (_authExpirationNotificationId != Common.INVALID_NOTIFICATIONID)
            {
                _connectInterface.RemoveNotifyAuthExpiration(_authExpirationNotificationId);
                _authExpirationNotificationId = Common.INVALID_NOTIFICATIONID;
            }

            _instance = null;
        }

        #region Provider Login Links

        public void LoginWithSteam(bool rememberMe, Action<bool, string> onComplete)
            => SteamLoginManager.LoginWithSteam(rememberMe, onComplete);

        public void LoginWithSteam(string steamTicketHex, string displayName, Action<bool, string> onComplete)
            => SteamLoginManager.LoginWithTicket(steamTicketHex, displayName, false, onComplete);

        public void LoginWithEpic(bool rememberMe, Action<bool, string> onComplete)
            => EpicLoginManager.LoginWithEpic(rememberMe, onComplete);

        public void LoginWithEpic(string epicAuthToken, Action<bool, string> onComplete)
        => EpicLoginManager.LoginWithToken(epicAuthToken, false, onComplete);

        public void LoginAsGuest(string displayName, bool rememberMe, Action<bool, string> onComplete)
            => GuestLoginManager.LoginAsGuest(displayName, rememberMe, onComplete);

        public void CancelSteamTicket()
            => SteamLoginManager.CancelTicket();

        #endregion

        #region Core Connect Interface Execution

        /// <summary>
        /// Authenticates with the EOS Connect interface using the specified external credentials.
        /// Used by SteamLoginManager, EpicLoginManager, and GuestLoginManager.
        /// </summary>
        public void PerformConnectLogin(ExternalCredentialType credentialType, string token, string displayName, Action<bool, string> onComplete)
        {
            if (_connectInterface == null)
            {
                CompleteOperation(onComplete, false, "EOS ConnectInterface is not initialized.");
                return;
            }

            _sessionGeneration++;
            _isRefreshingAuth = false;

            LoginOptions loginOptions = CreateLoginOptions(credentialType, token, displayName);
            _connectInterface.Login(ref loginOptions, (credentialType, displayName, onComplete), HandleConnectLoginCallback);
        }

        private static LoginOptions CreateLoginOptions(ExternalCredentialType credentialType, string token, string displayName)
        {
            return new LoginOptions
            {
                Credentials = new Credentials
                {
                    Type = credentialType,
                    Token = token
                },
                UserLoginInfo = credentialType == ExternalCredentialType.DeviceidAccessToken
                    ? new UserLoginInfo { DisplayName = displayName }
                    : (UserLoginInfo?)null
            };
        }

        private void HandleConnectLoginCallback(ref LoginCallbackInfo loginCb)
        {
            var (credentialType, displayName, onComplete) =
                ((ExternalCredentialType, string, Action<bool, string>))loginCb.ClientData;
            if (loginCb.ResultCode == Result.Success)
            {
                LocalProductUserId = loginCb.LocalUserId;
                _activeCredentialType = credentialType;
                _activeDisplayName = displayName;
                Debug.Log($"[ConnectManager] {credentialType} connect login success! PUID: {LocalProductUserId}");
                OnLoginSuccess?.Invoke(LocalProductUserId);
                CompleteOperation(onComplete, true);
            }
            else if (loginCb.ResultCode == Result.InvalidUser)
            {
                Debug.Log($"[ConnectManager] First time login with {credentialType}: Creating new EOS user with ContinuanceToken...");
                CreateNewConnectUser(loginCb.ContinuanceToken, credentialType, displayName, onComplete);
            }
            else
            {
                CompleteOperation(onComplete, false, $"Connect Login failed: {loginCb.ResultCode}");
            }
        }

        private void CreateNewConnectUser(
            ContinuanceToken continuanceToken,
            ExternalCredentialType credentialType,
            string displayName,
            Action<bool, string> onComplete)
        {
            var createUserOptions = new CreateUserOptions
            {
                ContinuanceToken = continuanceToken
            };
            _connectInterface.CreateUser(ref createUserOptions, (credentialType, displayName, onComplete), HandleCreateUserCallback);
        }

        private void HandleCreateUserCallback(ref CreateUserCallbackInfo createCb)
        {
            var (credentialType, displayName, onComplete) =
                ((ExternalCredentialType, string, Action<bool, string>))createCb.ClientData;
            if (createCb.ResultCode == Result.Success)
            {
                LocalProductUserId = createCb.LocalUserId;
                _activeCredentialType = credentialType;
                _activeDisplayName = displayName;
                Debug.Log($"[ConnectManager] Created new EOS user! PUID: {LocalProductUserId}");
                OnLoginSuccess?.Invoke(LocalProductUserId);
                CompleteOperation(onComplete, true);
            }
            else
            {
                CompleteOperation(onComplete, false, $"CreateUser failed: {createCb.ResultCode}");
            }
        }

        /// <summary>
        /// Signs the local ProductUserId out of EOS Connect using ConnectInterface.Logout (EOS SDK 1.20+).
        /// </summary>
        public void Logout(Action<bool, string> onComplete = null)
        {
            _sessionGeneration++;
            _isRefreshingAuth = false;
            _activeCredentialType = null;
            _activeDisplayName = null;
            CancelSteamTicket();

            ProductUserId userToLogout = LocalProductUserId;
            if (_connectInterface == null || userToLogout == null || !userToLogout.IsValid())
            {
                LocalProductUserId = null;
                onComplete?.Invoke(true, null);
                return;
            }

            var logoutOptions = new LogoutOptions
            {
                LocalUserId = userToLogout
            };
            _connectInterface.Logout(ref logoutOptions, onComplete, HandleConnectLogoutCallback);
        }

        private void HandleConnectLogoutCallback(ref LogoutCallbackInfo data)
        {
            var onComplete = data.ClientData as Action<bool, string>;
            LocalProductUserId = null;

            if (data.ResultCode == Result.Success)
            {
                Debug.Log("[ConnectManager] Connect logout succeeded.");
                CompleteOperation(onComplete, true);
            }
            else
            {
                Debug.LogWarning($"[ConnectManager] Connect logout returned: {data.ResultCode}");
                CompleteOperation(onComplete, false, $"Connect Logout failed: {data.ResultCode}");
            }
        }

        #endregion

        #region Auth Expiration Refresh

        // EOS Connect tokens expire after ~1 hour and are not auto-refreshed by the SDK.
        // Event-driven only (no per-frame/tick polling): fires once ~1 minute before expiry via AddNotifyAuthExpiration.
        private static void OnAuthExpiration(ref AuthExpirationCallbackInfo data)
        {
            if (data.ClientData is not ConnectManager self ||
                !self.IsLoggedIn ||
                data.LocalUserId != self.LocalProductUserId ||
                self._isRefreshingAuth ||
                !self._activeCredentialType.HasValue)
            {
                return;
            }

            self._isRefreshingAuth = true;
            self._refreshGeneration = self._sessionGeneration;

            switch (self._activeCredentialType.Value)
            {
                case ExternalCredentialType.Epic:
                    string epicToken = AuthManager.Instance?.CopyUserAuthToken();
                    if (string.IsNullOrEmpty(epicToken))
                    {
                        self._isRefreshingAuth = false;
                        Debug.LogError("[ConnectManager] Failed to copy refreshed Epic user auth token.");
                        return;
                    }
                    self.RefreshConnectLogin(ExternalCredentialType.Epic, epicToken, null);
                    break;

                case ExternalCredentialType.SteamSessionTicket:
                    if (!EOSSDKManager.SteamService.IsAvailable)
                    {
                        self._isRefreshingAuth = false;
                        Debug.LogError("[ConnectManager] Steam is unavailable during Connect auth refresh.");
                        return;
                    }
                    EOSSDKManager.SteamService.RequestWebTicket(self.HandleSteamRefreshTicket);
                    break;

                case ExternalCredentialType.DeviceidAccessToken:
                    self.RefreshConnectLogin(ExternalCredentialType.DeviceidAccessToken, null, self._activeDisplayName);
                    break;

                default:
                    self._isRefreshingAuth = false;
                    Debug.LogWarning($"[ConnectManager] Auto-refresh not supported for {self._activeCredentialType.Value}.");
                    break;
            }
        }

        private void HandleSteamRefreshTicket(bool success, string ticketHex, string steamName)
        {
            if (_refreshGeneration != _sessionGeneration || !IsLoggedIn)
            {
                EOSSDKManager.SteamService.CancelTicket();
                return;
            }

            if (!success || string.IsNullOrEmpty(ticketHex))
            {
                _isRefreshingAuth = false;
                EOSSDKManager.SteamService.CancelTicket();
                Debug.LogError($"[ConnectManager] Steam refresh ticket failed: {ticketHex}");
                return;
            }

            RefreshConnectLogin(ExternalCredentialType.SteamSessionTicket, ticketHex, null);
        }

        private void RefreshConnectLogin(ExternalCredentialType credentialType, string token, string displayName)
        {
            if (_connectInterface == null || _refreshGeneration != _sessionGeneration || !IsLoggedIn)
            {
                _isRefreshingAuth = false;
                return;
            }

            LoginOptions loginOptions = CreateLoginOptions(credentialType, token, displayName);
            _connectInterface.Login(ref loginOptions, this, OnAuthRefreshComplete);
        }

        private static void OnAuthRefreshComplete(ref LoginCallbackInfo loginCb)
        {
            if (!Common.IsOperationComplete(loginCb.ResultCode) || loginCb.ClientData is not ConnectManager self)
            {
                return;
            }

            if (self._refreshGeneration != self._sessionGeneration || !self.IsLoggedIn)
            {
                return;
            }

            self._isRefreshingAuth = false;

            if (loginCb.ResultCode == Result.Success)
            {
                self.LocalProductUserId = loginCb.LocalUserId;
                Debug.Log($"[ConnectManager] Silently refreshed {self._activeCredentialType} Connect token.");
                return;
            }

            if (self._activeCredentialType == ExternalCredentialType.SteamSessionTicket)
            {
                EOSSDKManager.SteamService.CancelTicket();
            }

            Debug.LogError($"[ConnectManager] Connect token refresh failed ({self._activeCredentialType}): {loginCb.ResultCode}");
        }

        #endregion

        #region Operation Completion Helpers

        private void CompleteOperation(Action<bool, string> onComplete, bool success, string resultOrError = null)
        {
            if (!success && !string.IsNullOrEmpty(resultOrError))
            {
                Debug.LogError(resultOrError);
            }
            onComplete?.Invoke(success, resultOrError);
        }

        #endregion
    }
}
