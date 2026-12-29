using System;
using EOS.Auth;
using EOS.Core;
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;
using UnityEngine;
using UnityEngine.Assertions;

namespace EOS.Lobby
{
    /// <summary>
    /// Tracks the last lobby/match session and performs a single manual reconnect attempt
    /// when requested by the player.
    /// </summary>
    internal sealed class LobbyRejoinService
    {
        private readonly LobbySessionState _state;
        private readonly LobbySessionService _sessions;
        private readonly LobbyNotificationListener _notifications;

        private Action<bool, string> _pendingManualReconnectCallback;

        public bool HasReconnectSession => _state.HasLastSession;

        public event Action<bool, string> OnReconnectStateChanged;

        public LobbyRejoinService(
            LobbySessionState state,
            LobbySessionService sessions,
            LobbyNotificationListener notifications)
        {
            _state = state;
            _sessions = sessions;
            _notifications = notifications;

            Assert.IsNotNull(_state, "[LobbyRejoinService] LobbySessionState must not be null.");
            Assert.IsNotNull(_sessions, "[LobbyRejoinService] LobbySessionService must not be null.");
            Assert.IsNotNull(_notifications, "[LobbyRejoinService] LobbyNotificationListener must not be null.");
        }

        public void SaveReconnectSession(
            string lobbyId,
            string hostAddress,
            string joinCode,
            Action onComplete = null)
        {
            if (!_state.IsLobbyOwner && !string.IsNullOrEmpty(lobbyId))
            {
                _state.SetLastSession(lobbyId, hostAddress, joinCode);
            }

            onComplete?.Invoke();
        }

        public void TryReconnectToLastSession(Action<bool, string> onComplete = null)
        {
            if (_state.IsReconnecting)
            {
                onComplete?.Invoke(false, "Already attempting to reconnect.");
                return;
            }

            if (!_state.HasLastSession)
            {
                onComplete?.Invoke(false, "No previous session to reconnect to.");
                return;
            }

            if (Application.internetReachability == NetworkReachability.NotReachable)
            {
                string msg = "No internet connection.";
                OnReconnectStateChanged?.Invoke(false, msg);
                onComplete?.Invoke(false, msg);
                return;
            }

            if (EOSSDKManager.PlatformInterface == null || ConnectManager.Instance == null || !ConnectManager.Instance.IsLoggedIn)
            {
                string msg = "Not logged in to EOS.";
                OnReconnectStateChanged?.Invoke(false, msg);
                onComplete?.Invoke(false, msg);
                return;
            }

            _pendingManualReconnectCallback = onComplete;
            _state.LocalProductUserId = ConnectManager.Instance.LocalProductUserId;
            _state.SetPendingRejoin(_state.LastSessionLobbyId, _state.LastSessionHostAddress, _state.LastSessionJoinCode);
            OnReconnectStateChanged?.Invoke(true, "Reconnecting to last session...");

            _sessions.FindLobbyById(_state.PendingRejoinLobbyId, HandleLobbyProbeResult);
        }

        public void HandleUnexpectedNetworkDisconnect()
        {
            if (_state.IsLobbyOwner) return;

            if (_state.IsReconnecting)
            {
                FinishReconnect(clearPreferences: false, leaveLobbyIfConnected: true, "Unable to reconnect to the match host.", success: false);
                return;
            }

            if (!_state.IsInLobby)
            {
                return;
            }

            _state.SetLastSession(_state.CurrentLobbyId, _state.CurrentHostAddress, _state.CurrentJoinCode);
            ProductUserId puid = _state.LocalProductUserId ?? ConnectManager.Instance?.LocalProductUserId;
            if (puid != null)
            {
                LobbyPreferences.SetInLobby(
                    puid,
                    _state.CurrentLobbyId,
                    isOwner: false,
                    inMatch: _state.HasGameStarted,
                    _state.CurrentHostAddress,
                    _state.CurrentJoinCode);
            }

            if (_state.HasGameStarted)
            {
                _sessions.LeaveLobby();
            }
        }

        public bool HandleLobbyDisconnected()
        {
            if (_state.IsLobbyOwner) return false;

            string lobbyId = _state.CurrentLobbyId;
            string hostAddress = _state.CurrentHostAddress;
            string joinCode = _state.CurrentJoinCode;

            _notifications.UnsubscribeFromSessionNotifications();
            _state.Reset();

            if (!string.IsNullOrEmpty(lobbyId))
            {
                _state.SetLastSession(lobbyId, hostAddress, joinCode);
            }

            LobbyPreferences.ClearInLobby(_state.LocalProductUserId ?? ConnectManager.Instance?.LocalProductUserId);
            return false;
        }

        public void CancelReconnect(bool clearPreferences = true, bool leaveOrphanLobby = true)
        {
            string pendingLobbyId = _state.PendingRejoinLobbyId;
            if (!_state.IsReconnecting)
            {
                if (clearPreferences)
                {
                    LobbyPreferences.ClearInLobby(_state.LocalProductUserId ?? ConnectManager.Instance?.LocalProductUserId);
                }
                return;
            }

            FinishReconnect(clearPreferences, leaveLobbyIfConnected: false, message: null, success: false);

            if (leaveOrphanLobby && !_state.IsInLobby && !string.IsNullOrEmpty(pendingLobbyId))
            {
                _sessions.LeaveLobbyById(pendingLobbyId);
            }
        }

        public void Dispose()
        {
            _pendingManualReconnectCallback = null;
        }

        private void HandleLobbyProbeResult(Result result, LobbyDetails detailsHandle)
        {
            if (!_state.IsReconnecting)
            {
                detailsHandle?.Release();
                return;
            }

            if (result == Result.NotFound || (result == Result.Success && detailsHandle == null))
            {
                detailsHandle?.Release();
                FinishReconnect(clearPreferences: true, leaveLobbyIfConnected: true, "Session has ended.", success: false);
                return;
            }

            if (result != Result.Success)
            {
                detailsHandle?.Release();
                FinishReconnect(clearPreferences: false, leaveLobbyIfConnected: false, $"Failed to find session ({result}).", success: false);
                return;
            }

            bool matchStarted = LobbySessionState.TryReadAttribute(detailsHandle, LobbyManager.MatchStartedKey, out string startedVal)
                && startedVal == "true";
            bool allowsJoinInProgress = LobbySessionState.TryReadAttribute(detailsHandle, LobbyManager.AllowJoinInProgressKey, out string allowVal)
                && allowVal == "true";
            LobbySessionState.TryReadAttribute(detailsHandle, LobbyManager.HostAddressKey, out string hostAddress);
            LobbySessionState.TryReadAttribute(detailsHandle, LobbyManager.JoinCodeKey, out string joinCode);

            if (string.IsNullOrEmpty(hostAddress))
            {
                hostAddress = _state.PendingRejoinHostAddress;
            }

            if (!LobbySessionState.IsHostInLobby(detailsHandle, hostAddress))
            {
                detailsHandle.Release();
                string staleLobbyId = _state.PendingRejoinLobbyId;
                FinishReconnect(clearPreferences: true, leaveLobbyIfConnected: true, "Host is no longer in the session.", success: false);
                if (!_state.IsInLobby && !string.IsNullOrEmpty(staleLobbyId))
                {
                    _sessions.LeaveLobbyById(staleLobbyId);
                }
                return;
            }

            ProductUserId localPuid = _state.LocalProductUserId ?? ConnectManager.Instance?.LocalProductUserId;
            bool alreadyInTargetLobby = _state.IsInLobby &&
                string.Equals(_state.CurrentLobbyId, _state.PendingRejoinLobbyId, StringComparison.Ordinal);
            bool isStillMember = alreadyInTargetLobby || LobbySessionState.IsUserMemberOfLobby(detailsHandle, localPuid);

            if (!matchStarted)
            {
                if (isStillMember && _state.IsInLobby)
                {
                    detailsHandle.Release();
                    _state.HasGameStarted = false;
                    LobbyPreferences.SetInLobby(localPuid, _state.PendingRejoinLobbyId, isOwner: false, inMatch: false, hostAddress, joinCode);
                    FinishReconnect(clearPreferences: false, leaveLobbyIfConnected: false, "Rejoined the lobby.", success: true);
                }
                else if (isStillMember && !_state.IsInLobby)
                {
                    detailsHandle.Release();
                    _sessions.LeaveLobbyById(_state.PendingRejoinLobbyId, HandleStalePresenceLeaveComplete);
                }
                else
                {
                    _sessions.JoinFoundLobbyDetails(detailsHandle, joinCode, isAutoRejoin: true, HandleReturnToLobbyJoinResult);
                }
                return;
            }

            if (!allowsJoinInProgress && !LobbySessionState.IsUserAllowedToRejoin(detailsHandle, localPuid))
            {
                detailsHandle.Release();
                FinishReconnect(clearPreferences: true, leaveLobbyIfConnected: true, "You are no longer allowed to rejoin this match.", success: false);
                return;
            }

            if (isStillMember && _state.IsInLobby)
            {
                detailsHandle.Release();
                _state.CurrentHostAddress = hostAddress;
                if (!string.IsNullOrEmpty(joinCode)) _state.CurrentJoinCode = joinCode;
                _state.HasGameStarted = true;
                _notifications.SubscribeToSessionNotifications();
                ConnectMirrorClient(hostAddress);
                return;
            }

            if (isStillMember && !_state.IsInLobby)
            {
                detailsHandle.Release();
                _sessions.LeaveLobbyById(_state.PendingRejoinLobbyId, HandleStalePresenceLeaveComplete);
                return;
            }

            _sessions.JoinFoundLobbyDetails(detailsHandle, joinCode, isAutoRejoin: true, HandleRejoinLobbyResult);
        }

        private void HandleRejoinLobbyResult(bool success, string hostAddressOrError)
        {
            if (!_state.IsReconnecting) return;

            if (!success)
            {
                bool terminal = string.Equals(hostAddressOrError, "Lobby is full.", StringComparison.Ordinal) ||
                                string.Equals(hostAddressOrError, "Match has already started in this room.", StringComparison.Ordinal);
                if (hostAddressOrError != null &&
                    (hostAddressOrError.Contains("LobbyPresenceLobbyExists", StringComparison.Ordinal) ||
                     hostAddressOrError.Contains("LobbyLobbyAlreadyExists", StringComparison.Ordinal)))
                {
                    _sessions.LeaveLobbyById(_state.PendingRejoinLobbyId, HandleStalePresenceLeaveComplete);
                    return;
                }

                FinishReconnect(clearPreferences: terminal, leaveLobbyIfConnected: terminal, hostAddressOrError ?? "Failed to rejoin session.", success: false);
                return;
            }

            string hostAddress = !string.IsNullOrEmpty(hostAddressOrError)
                ? hostAddressOrError
                : _state.PendingRejoinHostAddress;
            ConnectMirrorClient(hostAddress);
        }

        private void HandleReturnToLobbyJoinResult(bool success, string hostAddressOrError)
        {
            if (!_state.IsReconnecting) return;

            if (success)
            {
                FinishReconnect(clearPreferences: false, leaveLobbyIfConnected: false, "Rejoined the lobby.", success: true);
            }
            else
            {
                FinishReconnect(clearPreferences: true, leaveLobbyIfConnected: false, hostAddressOrError, success: false);
            }
        }

        private void HandleStalePresenceLeaveComplete()
        {
            if (!_state.IsReconnecting) return;
            _sessions.FindLobbyById(_state.PendingRejoinLobbyId, HandleLobbyProbeResult);
        }

        private void ConnectMirrorClient(string hostAddress)
        {
            if (string.IsNullOrEmpty(hostAddress))
            {
                FinishReconnect(clearPreferences: true, leaveLobbyIfConnected: true, "Match host address is unavailable.", success: false);
                return;
            }

            if (!NetworkService.Current.IsClientConnected)
            {
                NetworkService.Current.StartClient(hostAddress);
            }

            FinishReconnect(clearPreferences: false, leaveLobbyIfConnected: false, null, success: true);
        }

        private void FinishReconnect(bool clearPreferences, bool leaveLobbyIfConnected, string message, bool success)
        {
            _state.ClearPendingRejoin();

            if (clearPreferences)
            {
                _state.ClearLastSession();
                LobbyPreferences.ClearInLobby(_state.LocalProductUserId ?? ConnectManager.Instance?.LocalProductUserId);
                if (NetworkService.Current.IsClientActive && !NetworkService.Current.IsClientConnected)
                {
                    NetworkService.Current.StopNetwork();
                }
            }

            if (leaveLobbyIfConnected && _state.IsInLobby)
            {
                _sessions.LeaveLobby();
            }

            Action<bool, string> manualCallback = _pendingManualReconnectCallback;
            _pendingManualReconnectCallback = null;
            OnReconnectStateChanged?.Invoke(false, message);
            manualCallback?.Invoke(success, message);
        }
    }
}
