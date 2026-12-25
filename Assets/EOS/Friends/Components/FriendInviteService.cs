using System;
using System.Collections.Generic;
using EOS.Auth;
using EOS.Core;
using EOS.Lobby;
using EOS.Notification;
using Epic.OnlineServices;

namespace EOS.Friends
{
    /// <summary>
    /// Owns lobby/direct-P2P game invites, incoming/outgoing join requests, and session membership checks.
    /// </summary>
    internal sealed class FriendInviteService
    {
        private readonly ICrossPlayFriendsStore _friendsStore;
        private readonly IFriendSignalChannel _signalChannel;
        private readonly PlayerLookupService _lookupService;
        private readonly FriendsPresenceService _presenceService;
        private readonly Func<bool> _getUseLobbySystem;
        private readonly Func<ILobby> _getActiveLobby;
        private readonly Func<ILobbyInviteService> _getLobbyInviteService;
        private readonly Action _notifyListChanged;
        private readonly Action<FriendNotificationType, string, string> _onNotificationReceived;

        public static readonly TimeSpan InviteAndRequestTimeout = TimeSpan.FromSeconds(60);

        private readonly Dictionary<string, FriendModel> _incomingJoinRequests = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _incomingJoinRequestTimestamps = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _pendingOutgoingJoinRequests = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _expiredKeyBuffer = new();
        private readonly Queue<(string TargetPuid, FriendSignal Signal, Action<bool, string> OnComplete)> _pendingAcceptedJoins = new();
        private string _pendingJoinLobbyCode;
        private string _joiningLobbyId;

        public void CopyIncomingJoinRequestsTo(List<FriendModel> target)
        {
            foreach (FriendModel joinReq in _incomingJoinRequests.Values)
            {
                target.Add(joinReq);
            }
        }

        public FriendInviteService(
            ICrossPlayFriendsStore friendsStore,
            IFriendSignalChannel signalChannel,
            PlayerLookupService lookupService,
            FriendsPresenceService presenceService,
            Func<bool> getUseLobbySystem,
            Func<ILobby> getActiveLobby,
            Func<ILobbyInviteService> getLobbyInviteService,
            Action notifyListChanged,
            Action<FriendNotificationType, string, string> onNotificationReceived = null)
        {
            _friendsStore = friendsStore;
            _signalChannel = signalChannel;
            _lookupService = lookupService;
            _presenceService = presenceService;
            _getUseLobbySystem = getUseLobbySystem;
            _getActiveLobby = getActiveLobby;
            _getLobbyInviteService = getLobbyInviteService;
            _notifyListChanged = notifyListChanged;
            _onNotificationReceived = onNotificationReceived;
        }

        public void InviteFriend(FriendModel friend, Action<bool, string> onComplete = null)
        {
            if (friend == null)
            {
                onComplete?.Invoke(false, "Friend parameter cannot be null.");
                return;
            }

            if (IsPlayerInSameLobbyOrGame(friend))
            {
                onComplete?.Invoke(false, "Already in the same lobby or game.");
                return;
            }

            if (friend.Platform == LoginProvider.Steam &&
                !string.IsNullOrEmpty(friend.PlatformUserId) &&
                EOSSDKManager.SteamService.IsAvailable)
            {
                bool friendInGame = friend.Presence == FriendPresenceState.InGame ||
                                    friend.Presence == FriendPresenceState.InLobby ||
                                    friend.Presence == FriendPresenceState.InMatch;

                if (TryBuildSteamInviteConnectString(out string connectString, out string connectError))
                {
                    bool steamSent = EOSSDKManager.SteamService.InviteUserToGame(friend.PlatformUserId, connectString);
                    if (!friendInGame)
                    {
                        if (steamSent)
                        {
                            NotificationManager.Show("Steam game invite sent!", NotificationType.Normal);
                            onComplete?.Invoke(true, "Steam game invite sent!");
                        }
                        else
                        {
                            onComplete?.Invoke(false, "Failed to send Steam game invite.");
                        }
                        return;
                    }
                }
                else if (!friendInGame)
                {
                    onComplete?.Invoke(false, connectError);
                    return;
                }
            }

            ProductUserId puid = !string.IsNullOrEmpty(friend.ProductUserId) ? ProductUserId.FromString(friend.ProductUserId) : null;
            if (puid != null && puid.IsValid())
            {
                InviteFriendToLobby(puid, onComplete);
                return;
            }

            if (!string.IsNullOrEmpty(friend.PlatformUserId))
            {
                _lookupService.ResolveExternalPlatformPuid(friend, (success, mapped) =>
                {
                    if (success && mapped != null && mapped.IsValid())
                    {
                        InviteFriendToLobby(mapped, onComplete);
                    }
                    else
                    {
                        onComplete?.Invoke(false, "This friend has not logged into the game yet.");
                    }
                });
                return;
            }

            onComplete?.Invoke(false, "This friend does not have an active cross-play ID to invite.");
        }

        public void InviteFriendToLobby(ProductUserId targetUserId, Action<bool, string> onComplete = null)
        {
            string targetPuid = targetUserId.ToString();
            if (_friendsStore.IsBlocked(targetPuid))
            {
                onComplete?.Invoke(false, "Cannot invite a blocked player.");
                return;
            }

            RemoveIncomingJoinRequest(targetPuid);
            _getLobbyInviteService()?.InviteFriendToLobby(targetUserId, onComplete);
        }

        public void SendDirectGameInvite(string targetPuid, Action<bool, string> onComplete = null)
        {
            if (string.IsNullOrEmpty(targetPuid))
            {
                onComplete?.Invoke(false, "Target player ID is invalid.");
                return;
            }

            if (_friendsStore.IsBlocked(targetPuid))
            {
                onComplete?.Invoke(false, "Cannot invite a blocked player.");
                return;
            }

            if (!TryResolveDirectHostAddress(out string hostAddress, out string error))
            {
                onComplete?.Invoke(false, error);
                return;
            }

            RemoveIncomingJoinRequest(targetPuid);

            FriendSignal signal = CreateInviteSignal(FriendSignalType.GameInvite, targetPuid);
            signal.presenceState = (int)FriendPresenceState.InMatch;
            signal.hostAddress = hostAddress;

            _signalChannel?.Send(targetPuid, signal);
            NotificationManager.Show("Game invite sent!", NotificationType.Normal);
            onComplete?.Invoke(true, "Game invite sent!");
        }

        public void SendDirectInviteAccepted(string targetPuid)
        {
            if (string.IsNullOrEmpty(targetPuid)) return;
            _signalChannel?.Send(targetPuid, CreateInviteSignal(FriendSignalType.GameInviteAccepted, targetPuid));
        }

        public void SendDirectInviteDeclined(string targetPuid)
        {
            if (string.IsNullOrEmpty(targetPuid)) return;
            _signalChannel?.Send(targetPuid, CreateInviteSignal(FriendSignalType.GameInviteDeclined, targetPuid));
        }

        public bool IsPendingJoinRequestTarget(string puid)
        {
            if (string.IsNullOrEmpty(puid) || !_pendingOutgoingJoinRequests.TryGetValue(puid, out DateTime sentAt))
            {
                return false;
            }

            if (DateTime.UtcNow - sentAt >= InviteAndRequestTimeout)
            {
                _pendingOutgoingJoinRequests.Remove(puid);
                return false;
            }

            return true;
        }

        public bool IsJoiningLobby(string lobbyId)
            => !string.IsNullOrEmpty(lobbyId) && string.Equals(_joiningLobbyId, lobbyId, StringComparison.Ordinal);

        public void ClearPendingJoinRequest(string puid)
        {
            if (!string.IsNullOrEmpty(puid)) _pendingOutgoingJoinRequests.Remove(puid);
        }

        public void SendJoinRequest(FriendModel friend, Action<bool, string> onComplete = null)
        {
            if (friend == null)
            {
                onComplete?.Invoke(false, "Friend cannot be null.");
                return;
            }

            if (IsPlayerInSameLobbyOrGame(friend))
            {
                onComplete?.Invoke(false, "Already in the same lobby or game.");
                return;
            }

            // Auto-join if a pending invite from this friend already exists
            ILobbyInviteService inviteService = _getLobbyInviteService();
            LobbyInviteModel pendingInvite = GetPendingInviteForFriend(friend);
            if (pendingInvite != null && inviteService != null)
            {
                inviteService.AcceptInvite(pendingInvite.InviteId, onComplete);
                return;
            }

            string targetPuid = friend.ProductUserId;
            if (string.IsNullOrEmpty(targetPuid))
            {
                if (!string.IsNullOrEmpty(friend.PlatformUserId))
                {
                    _lookupService.ResolveExternalPlatformPuid(friend, (success, mapped) =>
                    {
                        if (success && mapped != null && mapped.IsValid())
                        {
                            SendJoinRequest(friend, onComplete);
                        }
                        else
                        {
                            onComplete?.Invoke(false, "Friend's cross-play ID could not be resolved.");
                        }
                    });
                    return;
                }

                onComplete?.Invoke(false, "Cannot send join request: Friend's cross-play ID is not available.");
                return;
            }

            _pendingOutgoingJoinRequests[targetPuid] = DateTime.UtcNow;

            FriendSignal signal = CreateInviteSignal(FriendSignalType.JoinRequest, targetPuid);
            _signalChannel?.Send(targetPuid, signal);
            onComplete?.Invoke(true, "Join request sent!");
        }

        public void AcceptJoinRequest(string productUserId, Action<bool, string> onComplete = null)
        {
            bool useLobby = _getUseLobbySystem();
            ILobby activeLobby = _getActiveLobby();

            if (!useLobby)
            {
                if (!TryResolveDirectHostAddress(out string hostAddress, out string error))
                {
                    onComplete?.Invoke(false, error);
                    return;
                }

                _incomingJoinRequests.Remove(productUserId);
                _incomingJoinRequestTimestamps.Remove(productUserId);
                _pendingOutgoingJoinRequests.Clear();

                FriendSignal directSignal = CreateInviteSignal(FriendSignalType.JoinRequestAccepted, productUserId);
                directSignal.presenceState = (int)FriendPresenceState.InMatch;
                directSignal.hostAddress = hostAddress;

                _signalChannel?.Send(productUserId, directSignal);
                _notifyListChanged.Invoke();
                onComplete?.Invoke(true, "Join request accepted!");
                return;
            }

            _incomingJoinRequests.Remove(productUserId);
            _incomingJoinRequestTimestamps.Remove(productUserId);
            _pendingOutgoingJoinRequests.Clear();

            FriendSignal signal = CreateInviteSignal(FriendSignalType.JoinRequestAccepted, productUserId);
            signal.presenceState = (int)_presenceService.GetLocalPresenceState(useLobby, activeLobby);
            signal.lobbyId = activeLobby?.CurrentLobbyId;
            signal.hostAddress = activeLobby?.CurrentHostAddress
                ?? NetworkService.Current.CurrentHostAddress
                ?? ConnectManager.Instance?.LocalProductUserIdString;
            signal.joinCode = activeLobby?.CurrentJoinCode;

            ProductUserId targetPuidObj = ProductUserId.FromString(productUserId);
            if (targetPuidObj != null && targetPuidObj.IsValid() && activeLobby != null && activeLobby.IsInLobby)
            {
                // Dispatch EOS invite (and commit mid-match whitelist) before signaling acceptance so the joiner is authorized on EOS
                _pendingAcceptedJoins.Enqueue((productUserId, signal, onComplete));
                _notifyListChanged.Invoke();
                activeLobby.SendInvite(targetPuidObj, HandleAcceptJoinInviteSent);
                return;
            }

            _signalChannel?.Send(productUserId, signal);
            _notifyListChanged.Invoke();
            onComplete?.Invoke(true, "Join request accepted!");
        }

        private void HandleAcceptJoinInviteSent(bool success, string error)
        {
            if (_pendingAcceptedJoins.Count == 0) return;

            var (targetPuid, signal, onComplete) = _pendingAcceptedJoins.Dequeue();
            if (!success)
            {
                onComplete?.Invoke(false, error);
                return;
            }

            _signalChannel?.Send(targetPuid, signal);
            onComplete?.Invoke(true, "Join request accepted!");
        }

        public void DeclineJoinRequest(string productUserId, Action<bool, string> onComplete = null)
        {
            _incomingJoinRequests.Remove(productUserId);
            _incomingJoinRequestTimestamps.Remove(productUserId);

            FriendSignal signal = CreateInviteSignal(FriendSignalType.JoinRequestDeclined, productUserId);
            _signalChannel?.Send(productUserId, signal);

            _notifyListChanged.Invoke();
            onComplete?.Invoke(true, "Join request declined.");
        }

        public bool IsPlayerInSameLobbyOrGame(FriendModel friend)
        {
            if (friend == null) return false;

            ILobby lobby = _getActiveLobby();
            if (lobby != null && lobby.IsInLobby)
            {
                List<ProductUserId> members = lobby.GetCurrentMemberUserIds();
                if (members != null)
                {
                    for (int i = 0; i < members.Count; i++)
                    {
                        if (members[i] == null) continue;
                        string mPuid = members[i].ToString();

                        if (!string.IsNullOrEmpty(friend.ProductUserId) &&
                            string.Equals(mPuid, friend.ProductUserId, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }

                        if (!string.IsNullOrEmpty(friend.DisplayName) &&
                            string.Equals(lobby.GetMemberDisplayName(members[i]), friend.DisplayName, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                }
            }

            if (NetworkService.Current.IsServerActive || NetworkService.Current.IsClientConnected)
            {
                if (NetworkService.Current.IsPlayerInSession(friend.ProductUserId, friend.DisplayName))
                {
                    return true;
                }
            }

            return false;
        }

        public LobbyInviteModel GetPendingInviteForFriend(FriendModel friend)
        {
            ILobbyInviteService inviteService = _getLobbyInviteService();
            if (friend == null || inviteService == null) return null;

            var invites = inviteService.PendingInvites;
            if (invites == null || invites.Count == 0) return null;

            for (int i = 0; i < invites.Count; i++)
            {
                LobbyInviteModel inv = invites[i];
                if (inv == null) continue;

                if (!string.IsNullOrEmpty(friend.ProductUserId) && inv.InviterUserId != null &&
                    string.Equals(friend.ProductUserId, inv.InviterUserId.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    return inv;
                }

                if (!string.IsNullOrEmpty(friend.DisplayName) && !string.IsNullOrEmpty(inv.InviterDisplayName) &&
                    string.Equals(friend.DisplayName, inv.InviterDisplayName, StringComparison.OrdinalIgnoreCase))
                {
                    return inv;
                }
            }

            return null;
        }

        public void RemoveIncomingJoinRequest(string senderPuid)
        {
            if (!string.IsNullOrEmpty(senderPuid) && _incomingJoinRequests.Remove(senderPuid))
            {
                _incomingJoinRequestTimestamps.Remove(senderPuid);
                _notifyListChanged.Invoke();
            }
        }

        public void ClearPendingMatchInvitesAndRequests()
        {
            bool changed = _incomingJoinRequests.Count > 0;
            _incomingJoinRequests.Clear();
            _incomingJoinRequestTimestamps.Clear();
            _pendingOutgoingJoinRequests.Clear();

            ILobbyInviteService inviteService = _getLobbyInviteService();
            if (inviteService != null && inviteService.PendingInvites.Count > 0)
            {
                inviteService.ClearAllInvites();
                changed = true;
            }

            if (changed)
            {
                _notifyListChanged.Invoke();
            }
        }

        public bool PurgeExpired()
        {
            DateTime now = DateTime.UtcNow;
            bool changed = false;

            if (_incomingJoinRequestTimestamps.Count > 0)
            {
                _expiredKeyBuffer.Clear();
                foreach (var kvp in _incomingJoinRequestTimestamps)
                {
                    if (now - kvp.Value >= InviteAndRequestTimeout)
                    {
                        _expiredKeyBuffer.Add(kvp.Key);
                    }
                }

                for (int i = 0; i < _expiredKeyBuffer.Count; i++)
                {
                    string key = _expiredKeyBuffer[i];
                    _incomingJoinRequestTimestamps.Remove(key);
                    _incomingJoinRequests.Remove(key);
                    changed = true;
                }
            }

            if (_pendingOutgoingJoinRequests.Count > 0)
            {
                _expiredKeyBuffer.Clear();
                foreach (var kvp in _pendingOutgoingJoinRequests)
                {
                    if (now - kvp.Value >= InviteAndRequestTimeout)
                    {
                        _expiredKeyBuffer.Add(kvp.Key);
                    }
                }

                for (int i = 0; i < _expiredKeyBuffer.Count; i++)
                {
                    _pendingOutgoingJoinRequests.Remove(_expiredKeyBuffer[i]);
                }
            }

            ILobbyInviteService inviteService = _getLobbyInviteService();
            if (inviteService != null && inviteService.PurgeExpiredInvites(InviteAndRequestTimeout) > 0)
            {
                changed = true;
            }

            if (changed)
            {
                _notifyListChanged.Invoke();
            }

            return changed;
        }

        public void HandleInviteSignal(string senderPuid, FriendSignal signal)
        {
            switch (signal.type)
            {
                case FriendSignalType.JoinRequest:
                    if (_friendsStore.IsBlocked(senderPuid)) return;
                    _getLobbyInviteService()?.RemoveInviteFromPlayer(senderPuid);
                    string requesterName = string.IsNullOrWhiteSpace(signal.senderName) ? "Player" : signal.senderName;
                    _incomingJoinRequests[senderPuid] = new FriendModel
                    {
                        ProductUserId = senderPuid,
                        DisplayName = requesterName,
                        Platform = (LoginProvider)signal.senderPlatform,
                        Status = FriendRelationStatus.PendingIncoming,
                        Presence = FriendPresenceState.Online,
                        IsJoinRequest = true
                    };
                    _incomingJoinRequestTimestamps[senderPuid] = DateTime.UtcNow;
                    _notifyListChanged.Invoke();
                    _onNotificationReceived?.Invoke(FriendNotificationType.JoinRequest, senderPuid, requesterName);
                    break;

                case FriendSignalType.JoinRequestAccepted:
                    HandleJoinRequestAccepted(senderPuid, signal);
                    break;

                case FriendSignalType.JoinRequestDeclined:
                    ClearPendingJoinRequest(senderPuid);
                    NotificationManager.Show($"{signal.senderName} declined your join request.", NotificationType.Warning);
                    break;

                case FriendSignalType.GameInvite:
                    HandleGameInviteSignal(senderPuid, signal);
                    break;

                case FriendSignalType.GameInviteAccepted:
                    NotificationManager.Show($"{signal.senderName} accepted your game invite and is joining!", NotificationType.Normal);
                    break;

                case FriendSignalType.GameInviteDeclined:
                    NotificationManager.Show($"{signal.senderName} declined your game invite.", NotificationType.Warning);
                    break;
            }
        }

        public void Clear()
        {
            _incomingJoinRequests.Clear();
            _incomingJoinRequestTimestamps.Clear();
            _pendingOutgoingJoinRequests.Clear();
            _pendingAcceptedJoins.Clear();
            _pendingJoinLobbyCode = null;
            _joiningLobbyId = null;
        }

        private void HandleJoinRequestAccepted(string senderPuid, FriendSignal signal)
        {
            if (!IsPendingJoinRequestTarget(senderPuid))
            {
                return;
            }

            ClearPendingJoinRequest(senderPuid);

            bool useLobby = _getUseLobbySystem();
            ILobby activeLobby = _getActiveLobby();

            // Do not pull the player out of an active match if a stale join request is accepted late
            if (NetworkService.Current.IsServerActive || NetworkService.Current.IsClientConnected ||
                (activeLobby != null && activeLobby.HasGameStarted))
            {
                return;
            }

            if (useLobby && activeLobby != null && activeLobby.IsInLobby &&
                !string.IsNullOrEmpty(signal.lobbyId) &&
                string.Equals(activeLobby.CurrentLobbyId, signal.lobbyId, StringComparison.Ordinal))
            {
                return;
            }

            ClearPendingMatchInvitesAndRequests();

            NotificationManager.Show($"{signal.senderName} accepted your join request! Joining...", NotificationType.Normal);

            if (!useLobby)
            {
                if (!string.IsNullOrEmpty(signal.hostAddress))
                {
                    NetworkService.Current.StartClient(signal.hostAddress);
                }
            }
            else if (!string.IsNullOrEmpty(signal.joinCode) && activeLobby != null)
            {
                _joiningLobbyId = signal.lobbyId;
                if (activeLobby.IsInLobby)
                {
                    _pendingJoinLobbyCode = signal.joinCode;
                    activeLobby.LeaveLobby(HandleLeaveBeforeJoiningAcceptedLobby);
                }
                else
                {
                    activeLobby.JoinLobbyByCode(signal.joinCode, HandleAcceptedJoinCompleted);
                }
            }
            else if (!string.IsNullOrEmpty(signal.hostAddress))
            {
                NetworkService.Current.StartClient(signal.hostAddress);
            }
        }

        private void HandleLeaveBeforeJoiningAcceptedLobby(bool success)
        {
            string code = _pendingJoinLobbyCode;
            _pendingJoinLobbyCode = null;
            ILobby activeLobby = _getActiveLobby();
            if (!string.IsNullOrEmpty(code) && activeLobby != null)
            {
                activeLobby.JoinLobbyByCode(code, HandleAcceptedJoinCompleted);
            }
            else
            {
                _joiningLobbyId = null;
            }
        }

        private void HandleAcceptedJoinCompleted(bool success, string error)
        {
            _joiningLobbyId = null;
        }

        private void HandleGameInviteSignal(string senderPuid, FriendSignal signal)
        {
            if (_friendsStore.IsBlocked(senderPuid)) return;

            string inviterName = string.IsNullOrWhiteSpace(signal.senderName) ? "Player" : signal.senderName;
            if (inviterName == "Player" && _friendsStore.TryGetFriend(senderPuid, out CrossPlayFriendEntry friend))
            {
                inviterName = friend.displayName;
            }

            var directInvite = new LobbyInviteModel
            {
                InviteId = string.IsNullOrEmpty(signal.id) ? Guid.NewGuid().ToString("N") : signal.id,
                LobbyId = null,
                HostAddress = !string.IsNullOrEmpty(signal.hostAddress) ? signal.hostAddress : senderPuid,
                JoinCode = null,
                InviterDisplayName = inviterName,
                InviterUserId = ProductUserId.FromString(senderPuid),
                ReceivedAt = DateTime.UtcNow
            };

            (_getLobbyInviteService() as DirectP2PInviteManager)?.RegisterDirectInvite(directInvite);
            _notifyListChanged.Invoke();
        }

        private bool TryBuildSteamInviteConnectString(out string connectString, out string error)
        {
            if (_getUseLobbySystem())
            {
                ILobby activeLobby = _getActiveLobby();
                if (activeLobby == null || !activeLobby.IsInLobby)
                {
                    connectString = null;
                    error = "You must be in a lobby to send a Steam invite.";
                    return false;
                }

                string codeOrId = !string.IsNullOrEmpty(activeLobby.CurrentJoinCode)
                    ? activeLobby.CurrentJoinCode
                    : activeLobby.CurrentLobbyId;

                if (string.IsNullOrEmpty(codeOrId))
                {
                    connectString = null;
                    error = "Lobby join code is unavailable.";
                    return false;
                }

                connectString = SteamInviteJoinHandler.BuildLobbyConnectString(codeOrId);
                error = null;
                return true;
            }

            if (!TryResolveDirectHostAddress(out string hostAddress, out error))
            {
                connectString = null;
                return false;
            }

            connectString = SteamInviteJoinHandler.BuildDirectHostConnectString(hostAddress);
            error = null;
            return true;
        }

        private static bool TryResolveDirectHostAddress(out string hostAddress, out string error)
        {
            INetworkSessionService network = NetworkService.Current;

            if (!network.IsServerActive && !network.IsClientConnected && !network.IsClientActive)
            {
                network.StartHost();
                if (!network.IsServerActive)
                {
                    hostAddress = null;
                    error = "Failed to start host session.";
                    return false;
                }
            }

            hostAddress = network.IsServerActive
                ? ConnectManager.Instance?.LocalProductUserIdString
                : network.CurrentHostAddress;

            if (string.IsNullOrEmpty(hostAddress))
            {
                error = network.IsServerActive
                    ? "Local user ProductUserId is unavailable."
                    : "Host address is unavailable.";
                return false;
            }

            error = null;
            return true;
        }

        private static FriendSignal CreateInviteSignal(FriendSignalType type, string targetPuid)
        {
            return new FriendSignal
            {
                id = Guid.NewGuid().ToString("N"),
                type = type,
                senderName = EOSSDKManager.LocalDisplayName ?? "Player",
                senderPlatform = (int)LocalPlayerIdentity.CurrentPlatform,
                targetPuid = targetPuid,
                createdTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            };
        }
    }
}

