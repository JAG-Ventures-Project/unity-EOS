using System;
using EOS.Core;
using UnityEngine;

namespace EOS.Auth
{
    /// <summary>
    /// Coordinates cross-provider authentication session lifecycle:
    /// automatic silent login on startup and full multi-provider logout.
    /// </summary>
    public static class SessionAuthCoordinator
    {
        public static event Action OnBeforeLogout;
        public static event Action OnLoggedOut;
        public static Action<Action> BeforeLogoutAsync;

        private const float LogoutFlushDelaySeconds = 0.2f;

        private static Action<bool, string> _pendingLogoutComplete;
        private static float _logoutFlushDeadline;
        private static bool _isWaitingLogoutFlush;

        /// <summary>
        /// Checks launcher arguments, remembered Epic credentials, or Steam for automatic silent login.
        /// </summary>
        public static void TryAutoLogin(Action<bool, string> onComplete)
        {
            if (AuthManager.HasExchangeCode())
            {
                Debug.Log("[SessionAuthCoordinator] Epic Games Launcher exchange code detected. Auto-logging in...");
                EpicLoginManager.LoginWithEpic(false, onComplete);
                return;
            }

            switch (AuthPreferences.LastLoginProvider)
            {
                case LoginProvider.Epic when AuthPreferences.RememberEpicAccount:
                    if (AuthManager.Instance == null)
                    {
                        onComplete?.Invoke(false, "AuthManager is not initialized.");
                        return;
                    }

                    Debug.Log("[SessionAuthCoordinator] Auto-logging in via Epic PersistentAuth...");
                    AuthManager.Instance.LoginWithPersistentAuth(fallbackToAccountPortal: false, (authSuccess, authError) =>
                    {
                        if (authSuccess)
                        {
                            string token = AuthManager.Instance?.CopyUserAuthToken();
                            EpicLoginManager.LoginWithToken(token, true, onComplete);
                        }
                        else
                        {
                            onComplete?.Invoke(false, authError);
                        }
                    });
                    break;

                case LoginProvider.Steam when SteamLoginManager.IsAvailable:
                    Debug.Log("[SessionAuthCoordinator] Auto-logging in via Steam...");
                    SteamLoginManager.LoginWithSteam(true, onComplete);
                    break;

                default:
                    onComplete?.Invoke(false, null);
                    break;
            }
        }

        /// <summary>
        /// Signs out of all authentication providers, cancels Steam tickets, and clears session data.
        /// </summary>
        public static void LogoutAll(Action<bool, string> onComplete = null)
        {
            _pendingLogoutComplete = onComplete;
            _logoutFlushDeadline = Time.unscaledTime + LogoutFlushDelaySeconds;
            OnBeforeLogout?.Invoke();

            if (BeforeLogoutAsync != null)
            {
                BeforeLogoutAsync.Invoke(ContinueLogoutAfterCleanup);
            }
            else
            {
                ContinueLogoutAfterCleanup();
            }
        }

        private static void ContinueLogoutAfterCleanup()
        {
            if (ConnectManager.Instance != null && ConnectManager.Instance.IsLoggedIn)
            {
                // Allow a brief EOS tick window so pre-logout P2P offline broadcasts flush before Connect logout revokes the session.
                EOSPlatformService service = EOSSDKManager.Instance != null ? EOSSDKManager.Instance.Service : null;
                if (Time.unscaledTime < _logoutFlushDeadline)
                {
                    if (!_isWaitingLogoutFlush)
                    {
                        _isWaitingLogoutFlush = true;
                        service.OnTick += HandleLogoutFlushTick;
                    }
                    return;
                }

                ExecuteConnectLogout();
            }
            else
            {
                ContinueAuthLogout();
            }
        }

        private static void HandleLogoutFlushTick()
        {
            _isWaitingLogoutFlush = false;
            EOSSDKManager.Instance.Service.OnTick -= HandleLogoutFlushTick;

            ExecuteConnectLogout();
        }

        private static void ExecuteConnectLogout()
        {
            ConnectManager.Instance.Logout(HandleConnectLogoutComplete);
        }

        private static void HandleConnectLogoutComplete(bool success, string error)
        {
            ContinueAuthLogout();
        }

        private static void ContinueAuthLogout()
        {
            if (AuthManager.Instance != null && AuthManager.Instance.IsLoggedIn)
            {
                AuthManager.Instance.Logout(forgetUser: true, HandleAuthLogoutComplete);
            }
            else
            {
                FinalizeLogout();
            }
        }

        private static void HandleAuthLogoutComplete(bool success, string error)
        {
            FinalizeLogout();
        }

        private static void FinalizeLogout()
        {
            EOSSDKManager.LocalDisplayName = "Player";
            AuthPreferences.ClearSession();
            OnLoggedOut?.Invoke();

            Action<bool, string> callback = _pendingLogoutComplete;
            _pendingLogoutComplete = null;
            callback?.Invoke(true, null);
        }
    }
}

