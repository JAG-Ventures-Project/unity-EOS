using System;
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;

namespace EOS.Lobby
{
    /// <summary>
    /// Manages EOS lobby notification handle subscriptions and dispatches invite, attribute, and member events.
    /// </summary>
    internal sealed class LobbyNotificationListener : IDisposable
    {
        private const ulong InvalidNotificationId = Epic.OnlineServices.Common.INVALID_NOTIFICATIONID;

        private readonly LobbyInterface _lobbyHandle;
        private readonly LobbySessionState _state;
        private readonly LobbyAttributeService _attributes;

        private ulong _memberStatusNotificationId = InvalidNotificationId;
        private ulong _lobbyUpdateNotificationId = InvalidNotificationId;
        private ulong _memberUpdateNotificationId = InvalidNotificationId;
        private ulong _inviteNotificationId = InvalidNotificationId;

        public event Action<LobbyInviteCallbackData> OnInviteReceived;
        public event Action OnLobbyUpdated;
        public event Action<string> OnGameStarted;
        public event Action<ProductUserId> OnPlayerJoined;
        public event Action<ProductUserId> OnPlayerLeft;
        public event Action<string> OnUnexpectedLeft;
        public event Action<string> OnDisconnected;

        public LobbyNotificationListener(
            LobbyInterface lobbyHandle,
            LobbySessionState state,
            LobbyAttributeService attributes)
        {
            _lobbyHandle = lobbyHandle;
            _state = state;
            _attributes = attributes;
        }

        public void SubscribeToInviteNotifications()
        {
            if (_inviteNotificationId != InvalidNotificationId) return;

            var options = new AddNotifyLobbyInviteReceivedOptions();
            _inviteNotificationId = _lobbyHandle.AddNotifyLobbyInviteReceived(ref options, this, OnLobbyInviteReceivedCallback);
        }

        public void UnsubscribeFromInviteNotifications()
        {
            if (_inviteNotificationId != InvalidNotificationId)
            {
                _lobbyHandle.RemoveNotifyLobbyInviteReceived(_inviteNotificationId);
                _inviteNotificationId = InvalidNotificationId;
            }
        }

        public void SubscribeToSessionNotifications()
        {
            UnsubscribeFromSessionNotifications();

            var memberStatusOptions = new AddNotifyLobbyMemberStatusReceivedOptions();
            _memberStatusNotificationId = _lobbyHandle.AddNotifyLobbyMemberStatusReceived(
            ref memberStatusOptions, this, OnMemberStatusChanged);

            var lobbyUpdateOptions = new AddNotifyLobbyUpdateReceivedOptions();
            _lobbyUpdateNotificationId = _lobbyHandle.AddNotifyLobbyUpdateReceived(
            ref lobbyUpdateOptions, this, OnLobbyUpdateReceived);

            var memberUpdateOptions = new AddNotifyLobbyMemberUpdateReceivedOptions();
            _memberUpdateNotificationId = _lobbyHandle.AddNotifyLobbyMemberUpdateReceived(
            ref memberUpdateOptions, this, OnLobbyMemberUpdateReceived);
        }

        public void UnsubscribeFromSessionNotifications()
        {
            if (_memberStatusNotificationId != InvalidNotificationId)
            {
                _lobbyHandle.RemoveNotifyLobbyMemberStatusReceived(_memberStatusNotificationId);
                _memberStatusNotificationId = InvalidNotificationId;
            }

            if (_lobbyUpdateNotificationId != InvalidNotificationId)
            {
                _lobbyHandle.RemoveNotifyLobbyUpdateReceived(_lobbyUpdateNotificationId);
                _lobbyUpdateNotificationId = InvalidNotificationId;
            }

            if (_memberUpdateNotificationId != InvalidNotificationId)
            {
                _lobbyHandle.RemoveNotifyLobbyMemberUpdateReceived(_memberUpdateNotificationId);
                _memberUpdateNotificationId = InvalidNotificationId;
            }
        }

        private static void OnLobbyInviteReceivedCallback(ref LobbyInviteReceivedCallbackInfo data)
        {
            var listener = data.ClientData as LobbyNotificationListener;
            if (listener == null || string.IsNullOrEmpty(data.InviteId)) return;

            var copyOptions = new CopyLobbyDetailsHandleByInviteIdOptions { InviteId = data.InviteId };
            Result result = listener._lobbyHandle.CopyLobbyDetailsHandleByInviteId(ref copyOptions, out LobbyDetails detailsHandle);
            if (result != Result.Success || detailsHandle == null) return;

            var copyInfoOptions = new LobbyDetailsCopyInfoOptions();
            detailsHandle.CopyInfo(ref copyInfoOptions, out LobbyDetailsInfo? info);

            LobbySessionState.TryReadAttribute(detailsHandle, LobbyManager.JoinCodeKey, out string joinCode);
            LobbySessionState.TryReadAttribute(detailsHandle, LobbyManager.HostAddressKey, out string hostAddress);
            LobbySessionState.TryReadAttribute(detailsHandle, LobbyManager.HostNameKey, out string hostName);

                ProductUserId ownerId = info.HasValue ? info.Value.LobbyOwnerUserId : null;
            if (string.IsNullOrEmpty(hostName) && ownerId != null)
            {
                LobbySessionState.TryReadMemberAttribute(detailsHandle, ownerId, LobbyManager.DisplayNameKey, out hostName);
            }

                if (string.IsNullOrEmpty(hostName) && ownerId != null)
                {
                    string externalName = LobbyManager.ExternalDisplayNameResolver?.Invoke(ownerId.ToString());
                    if (!string.IsNullOrEmpty(externalName))
                    {
                        hostName = externalName;
                    }
                }

            var callbackData = new LobbyInviteCallbackData
            {
                InviteId = data.InviteId,
                LobbyId = info.HasValue ? (string)info.Value.LobbyId : null,
                InviterUserId = ownerId,
                InviterDisplayName = hostName,
                JoinCode = joinCode,
                HostAddress = hostAddress
            };

            detailsHandle.Release();
            listener.OnInviteReceived?.Invoke(callbackData);
        }

        private static void OnLobbyMemberUpdateReceived(ref LobbyMemberUpdateReceivedCallbackInfo data)
        {
            var listener = data.ClientData as LobbyNotificationListener;
            if (listener == null || string.IsNullOrEmpty(data.LobbyId) || data.LobbyId != listener._state.CurrentLobbyId)
                return;

            listener._attributes.UpdateAndCheckReadyStatus();
            listener.OnLobbyUpdated?.Invoke();
        }

        private static void OnLobbyUpdateReceived(ref LobbyUpdateReceivedCallbackInfo data)
        {
            var listener = data.ClientData as LobbyNotificationListener;
            if (listener == null || string.IsNullOrEmpty(data.LobbyId) || data.LobbyId != listener._state.CurrentLobbyId)
                return;

            if (!listener._state.TryCopyCurrentDetails(listener._lobbyHandle, out LobbyDetails detailsHandle))
                return;

            if (LobbySessionState.TryReadAttribute(detailsHandle, LobbyManager.MatchStartedKey, out string matchStartedValue))
            {
                global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyNotificationListener] OnLobbyUpdateReceived | LobbyId={data.LobbyId}, MATCH_STARTED='{matchStartedValue}', localHasGameStarted={listener._state.HasGameStarted}, IsOwner={listener._state.IsLobbyOwner}, HostAddress='{listener._state.CurrentHostAddress}'");

                if (matchStartedValue == "true")
                {
                    if (!listener._state.HasGameStarted)
                    {
                        listener._state.HasGameStarted = true;
                        if (listener._state.LocalProductUserId != null)
                        {
                            LobbyPreferences.SetInLobby(
                                listener._state.LocalProductUserId,
                                listener._state.CurrentLobbyId,
                                listener._state.IsLobbyOwner,
                                inMatch: true,
                                listener._state.EffectiveHostAddress,
                                listener._state.CurrentJoinCode);
                        }
                        if (!listener._state.IsLobbyOwner)
                        {
                            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyNotificationListener] Invoking OnGameStarted(host='{listener._state.CurrentHostAddress}')");
                            listener.OnGameStarted?.Invoke(listener._state.CurrentHostAddress);
                        }
                    }
                    else
                    {
                        global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyNotificationListener] MATCH_STARTED='true' received, BUT localHasGameStarted was ALREADY true! OnGameStarted NOT invoked.");
                    }
                }
                else if (matchStartedValue == "false")
                {
                    listener._state.HasGameStarted = false;
                    if (listener._state.LocalProductUserId != null)
                    {
                        LobbyPreferences.SetInLobby(
                            listener._state.LocalProductUserId,
                            listener._state.CurrentLobbyId,
                            listener._state.IsLobbyOwner,
                            inMatch: false,
                            listener._state.EffectiveHostAddress,
                            listener._state.CurrentJoinCode);
                    }
                }
            }

            if (!listener._state.IsLobbyOwner)
            {
                LobbySessionState.ParseAllowedRejoiners(detailsHandle, listener._state.AllowedRejoiners);
            }

            detailsHandle.Release();
            listener._attributes.UpdateAndCheckReadyStatus();
            listener.OnLobbyUpdated?.Invoke();
        }

        private static void OnMemberStatusChanged(ref LobbyMemberStatusReceivedCallbackInfo data)
        {
            var listener = data.ClientData as LobbyNotificationListener;
            if (listener == null || string.IsNullOrEmpty(data.LobbyId) || data.LobbyId != listener._state.CurrentLobbyId)
                return;

            bool isLocal = data.TargetUserId == listener._state.LocalProductUserId;
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyNotificationListener] OnMemberStatusChanged | Target={data.TargetUserId} (isLocal={isLocal}), Status={data.CurrentStatus}, IsOwner={listener._state.IsLobbyOwner}, HasGameStarted={listener._state.HasGameStarted}, IsAutoRejoining={listener._state.IsAutoRejoining}");

            if (data.TargetUserId == listener._state.LocalProductUserId)
            {
                if (data.CurrentStatus == LobbyMemberStatus.Disconnected)
                {
                    listener.OnDisconnected?.Invoke($"Disconnected from room ({data.CurrentStatus}).");
                    return;
                }

                if (data.CurrentStatus == LobbyMemberStatus.Kicked)
                {
                    listener.OnUnexpectedLeft?.Invoke($"Disconnected from room ({data.CurrentStatus}).");
                    return;
                }
            }

            switch (data.CurrentStatus)
            {
                case LobbyMemberStatus.Joined:
                    listener._attributes.UpdateAndCheckReadyStatus();
                    listener.OnPlayerJoined?.Invoke(data.TargetUserId);
                    break;
                case LobbyMemberStatus.Left:
                case LobbyMemberStatus.Disconnected:
                case LobbyMemberStatus.Kicked:
                    if (!listener._state.IsLobbyOwner &&
                        (listener._state.HasGameStarted || listener._state.IsAutoRejoining) &&
                        data.TargetUserId != null &&
                        string.Equals(data.TargetUserId.ToString(), listener._state.CurrentHostAddress, StringComparison.OrdinalIgnoreCase))
                    {
                        listener.OnUnexpectedLeft?.Invoke("The host disconnected from the match.");
                        return;
                    }
                    listener._attributes.UpdateAndCheckReadyStatus();
                    listener.OnPlayerLeft?.Invoke(data.TargetUserId);
                    break;
                case LobbyMemberStatus.Promoted:
                    if (data.TargetUserId == listener._state.LocalProductUserId)
                    {
                        listener._state.IsLobbyOwner = true;
                    }
                    listener._attributes.UpdateAndCheckReadyStatus();
                    listener.OnLobbyUpdated?.Invoke();
                    break;
                case LobbyMemberStatus.Closed:
                    if (!listener._state.IsLobbyOwner)
                    {
                        listener.OnUnexpectedLeft?.Invoke("The host closed the room.");
                    }
                    break;
            }
        }

        public void Dispose()
        {
            UnsubscribeFromInviteNotifications();
            UnsubscribeFromSessionNotifications();
        }
    }
}

