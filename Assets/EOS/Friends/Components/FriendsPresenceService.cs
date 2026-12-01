using System;
using System.Collections.Generic;
using EOS.Auth;
using EOS.Core;
using EOS.Lobby;
using Epic.OnlineServices;
using UnityEngine;

namespace EOS.Friends
{
    /// <summary>
    /// Tracks peer presence heartbeats (PresencePing/PresencePong), lobby presence synchronization,
    /// and stale timeout expiry.
    /// </summary>
    internal sealed class FriendsPresenceService
    {
        private const float PeerOnlineTimeoutSeconds = 20f;
        private const float HeartbeatIntervalSeconds = 6f;

        private readonly ICrossPlayFriendsStore _friendsStore;
        private readonly IFriendSignalChannel _signalChannel;

        private readonly Dictionary<string, DateTime> _onlinePuids = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FriendPresenceState> _peerPresence = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _peerLobbyId = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _peerHostAddress = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _lobbyMemberPuidsBuffer = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _lobbyMemberNamesBuffer = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _expiredPeersBuffer = new();

        private float _lastHeartbeatTimer;
        private FriendPresenceState _lastLocalPresence = FriendPresenceState.Offline;

        public FriendsPresenceService(ICrossPlayFriendsStore friendsStore, IFriendSignalChannel signalChannel)
        {
            _friendsStore = friendsStore;
            _signalChannel = signalChannel;
        }

        public void MarkPeerSeen(string puid)
        {
            if (!string.IsNullOrEmpty(puid))
            {
                _onlinePuids[puid] = DateTime.UtcNow;
            }
        }

        public FriendPresenceState GetLocalPresenceState(bool useLobbySystem, ILobby activeLobby)
        {
            if (NetworkService.Current.IsServerActive || NetworkService.Current.IsClientConnected)
            {
                return FriendPresenceState.InMatch;
            }

            if (useLobbySystem && activeLobby != null && activeLobby.IsInLobby)
            {
                return activeLobby.HasGameStarted ? FriendPresenceState.InMatch : FriendPresenceState.InLobby;
            }

            return FriendPresenceState.InGame;
        }

        public void SyncLocalPresence(bool useLobbySystem, ILobby activeLobby)
        {
            _lastLocalPresence = GetLocalPresenceState(useLobbySystem, activeLobby);
        }

        public bool Tick(float deltaTime, bool useLobbySystem, ILobby activeLobby, IReadOnlyList<FriendModel> allFriends)
        {
            _lastHeartbeatTimer += deltaTime;
            FriendPresenceState currentPresence = GetLocalPresenceState(useLobbySystem, activeLobby);

            if (currentPresence != _lastLocalPresence)
            {
                _lastLocalPresence = currentPresence;
                _lastHeartbeatTimer = 0f;
                PingAllFriends(allFriends, useLobbySystem, activeLobby);
                return false;
            }

            if (_lastHeartbeatTimer >= HeartbeatIntervalSeconds)
            {
                _lastHeartbeatTimer = 0f;
                PingAllFriends(allFriends, useLobbySystem, activeLobby);
                return EvictExpiredPeers();
            }

            return false;
        }

        public void PingFriend(string targetPuid, bool useLobbySystem, ILobby activeLobby)
        {
            if (string.IsNullOrEmpty(targetPuid) || _friendsStore.IsBlocked(targetPuid)) return;

            FriendSignal ping = BuildPresenceSignal(FriendSignalType.PresencePing, targetPuid, useLobbySystem, activeLobby);
            _signalChannel?.Send(targetPuid, ping);
        }

        public void PingAllFriends(IReadOnlyList<FriendModel> allFriends, bool useLobbySystem, ILobby activeLobby)
        {
            for (int i = 0; i < allFriends.Count; i++)
            {
                FriendModel friend = allFriends[i];
                if (!string.IsNullOrEmpty(friend.ProductUserId))
                {
                    PingFriend(friend.ProductUserId, useLobbySystem, activeLobby);
                }
            }
        }

        public void BroadcastOffline(IReadOnlyList<FriendModel> allFriends)
        {
            if (_signalChannel == null || !_signalChannel.IsActive) return;

            var offlineSignal = new FriendSignal
            {
                id = Guid.NewGuid().ToString("N"),
                type = FriendSignalType.PresencePong,
                senderName = EOSSDKManager.LocalDisplayName ?? "Player",
                senderPlatform = (int)LocalPlayerIdentity.CurrentPlatform,
                createdTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                presenceState = (int)FriendPresenceState.Offline
            };

            for (int i = 0; i < allFriends.Count; i++)
            {
                string targetPuid = allFriends[i].ProductUserId;
                if (string.IsNullOrEmpty(targetPuid) || !IsPeerFresh(targetPuid) || _friendsStore.IsBlocked(targetPuid)) continue;

                offlineSignal.targetPuid = targetPuid;
                _signalChannel.Send(targetPuid, offlineSignal);
            }
        }

        public bool HandlePresencePing(string senderPuid, FriendSignal signal, bool useLobbySystem, ILobby activeLobby)
        {
            bool changed = RecordPeerPresence(senderPuid, signal);
            FriendSignal pong = BuildPresenceSignal(FriendSignalType.PresencePong, senderPuid, useLobbySystem, activeLobby);
            _signalChannel?.Send(senderPuid, pong);
            return changed;
        }

        public bool HandlePresencePong(string senderPuid, FriendSignal signal)
        {
            return RecordPeerPresence(senderPuid, signal);
        }

        public void UpdateLobbyPresenceInPlace(List<FriendModel> allFriends, bool useLobbySystem, ILobby activeLobby)
        {
            if (!useLobbySystem) return;

            bool inLobby = activeLobby != null && activeLobby.IsInLobby;
            bool gameStarted = inLobby && activeLobby.HasGameStarted;
            HashSet<string> lobbyMemberPuids = CollectLobbyMemberInfo(activeLobby, inLobby, out _);

            for (int i = 0; i < allFriends.Count; i++)
            {
                FriendModel friend = allFriends[i];
                string key = friend.ProductUserId;
                if (!string.IsNullOrEmpty(key) && lobbyMemberPuids.Contains(key))
                {
                    friend.Presence = gameStarted ? FriendPresenceState.InMatch : FriendPresenceState.InLobby;
                }
                else if (friend.Presence == FriendPresenceState.InLobby || friend.Presence == FriendPresenceState.InMatch)
                {
                    friend.Presence = ResolveFallbackPeerPresence(key);
                }
            }
        }

        public HashSet<string> CollectLobbyMemberInfo(
            ILobby activeLobby,
            bool inLobby,
            out HashSet<string> lobbyMemberNames)
        {
            _lobbyMemberPuidsBuffer.Clear();
            _lobbyMemberNamesBuffer.Clear();
            lobbyMemberNames = _lobbyMemberNamesBuffer;

            if (!inLobby || activeLobby == null) return _lobbyMemberPuidsBuffer;

            List<ProductUserId> members = activeLobby.GetCurrentMemberUserIds();
            for (int m = 0; m < members.Count; m++)
            {
                if (members[m] == null) continue;

                string puidStr = members[m].ToString();
                _lobbyMemberPuidsBuffer.Add(puidStr);
                _onlinePuids[puidStr] = DateTime.UtcNow;

                string name = activeLobby.GetMemberDisplayName(members[m]);
                if (!string.IsNullOrWhiteSpace(name) && !name.Equals("Player", StringComparison.OrdinalIgnoreCase))
                {
                    _lobbyMemberNamesBuffer.Add(name);
                }
            }

            return _lobbyMemberPuidsBuffer;
        }

        public FriendPresenceState ResolveFriendPresence(
            string puid,
            string platformUserId,
            string displayName,
            FriendPresenceState nativeFallback,
            bool inLobby,
            bool gameStarted,
            HashSet<string> lobbyMemberPuids,
            HashSet<string> lobbyMemberNames)
        {
            if (!string.IsNullOrEmpty(puid) &&
                _peerPresence.TryGetValue(puid, out FriendPresenceState peerState) &&
                IsPeerFresh(puid))
            {
                return peerState;
            }

            if (inLobby && (
                (!string.IsNullOrEmpty(platformUserId) && lobbyMemberPuids.Contains(platformUserId)) ||
                (!string.IsNullOrEmpty(puid) && lobbyMemberPuids.Contains(puid)) ||
                (!string.IsNullOrEmpty(displayName) && lobbyMemberNames.Contains(displayName))))
            {
                return gameStarted ? FriendPresenceState.InMatch : FriendPresenceState.InLobby;
            }

            if (!string.IsNullOrEmpty(puid) && IsPeerFresh(puid))
            {
                return FriendPresenceState.InGame;
            }

            return nativeFallback;
        }

        public void PopulatePeerLobbyInfo(FriendModel model)
        {
            if (string.IsNullOrEmpty(model.ProductUserId)) return;

            if (_peerLobbyId.TryGetValue(model.ProductUserId, out string lobbyId))
            {
                model.LobbyId = lobbyId;
            }

            if (_peerHostAddress.TryGetValue(model.ProductUserId, out string hostAddress))
            {
                model.HostAddress = hostAddress;
            }
        }

        public void Clear()
        {
            _onlinePuids.Clear();
            _peerPresence.Clear();
            _peerLobbyId.Clear();
            _peerHostAddress.Clear();
            _lastHeartbeatTimer = 0f;
            _lastLocalPresence = FriendPresenceState.Offline;
        }

        private bool RecordPeerPresence(string senderPuid, FriendSignal signal)
        {
            var state = (FriendPresenceState)signal.presenceState;
            if (state == FriendPresenceState.Offline)
            {
                bool hadState = _onlinePuids.Remove(senderPuid);
                hadState |= _peerPresence.Remove(senderPuid);
                hadState |= _peerLobbyId.Remove(senderPuid);
                hadState |= _peerHostAddress.Remove(senderPuid);
                _signalChannel?.ClosePeer(senderPuid);
                return hadState;
            }

            bool wasFresh = IsPeerFresh(senderPuid);
            bool stateChanged = !_peerPresence.TryGetValue(senderPuid, out FriendPresenceState prevState) || prevState != state;

            _onlinePuids[senderPuid] = DateTime.UtcNow;
            _peerPresence[senderPuid] = state;

            bool lobbyChanged = false;
            if (!string.IsNullOrEmpty(signal.lobbyId))
            {
                if (!_peerLobbyId.TryGetValue(senderPuid, out string prevLobbyId) ||
                    !string.Equals(prevLobbyId, signal.lobbyId, StringComparison.Ordinal))
                {
                    _peerLobbyId[senderPuid] = signal.lobbyId;
                    lobbyChanged = true;
                }
            }
            else if (state != FriendPresenceState.InLobby && state != FriendPresenceState.InMatch)
            {
                lobbyChanged = _peerLobbyId.Remove(senderPuid);
            }

            bool hostChanged = false;
            if (!string.IsNullOrEmpty(signal.hostAddress))
            {
                if (!_peerHostAddress.TryGetValue(senderPuid, out string prevHost) ||
                    !string.Equals(prevHost, signal.hostAddress, StringComparison.Ordinal))
                {
                    _peerHostAddress[senderPuid] = signal.hostAddress;
                    hostChanged = true;
                }
            }

            return !wasFresh || stateChanged || lobbyChanged || hostChanged;
        }

        private bool EvictExpiredPeers()
        {
            if (_onlinePuids.Count == 0) return false;

            DateTime now = DateTime.UtcNow;
            _expiredPeersBuffer.Clear();
            foreach (KeyValuePair<string, DateTime> kvp in _onlinePuids)
            {
                if ((now - kvp.Value).TotalSeconds >= PeerOnlineTimeoutSeconds)
                {
                    _expiredPeersBuffer.Add(kvp.Key);
                }
            }

            if (_expiredPeersBuffer.Count == 0) return false;

            for (int i = 0; i < _expiredPeersBuffer.Count; i++)
            {
                string puid = _expiredPeersBuffer[i];
                _onlinePuids.Remove(puid);
                _peerPresence.Remove(puid);
                _peerLobbyId.Remove(puid);
                _peerHostAddress.Remove(puid);
                _signalChannel?.ClosePeer(puid);
            }

            return true;
        }

        private FriendSignal BuildPresenceSignal(FriendSignalType type, string targetPuid, bool useLobbySystem, ILobby activeLobby)
        {
            ILobby lobby = useLobbySystem ? activeLobby : null;
            return new FriendSignal
            {
                id = Guid.NewGuid().ToString("N"),
                type = type,
                senderName = EOSSDKManager.LocalDisplayName ?? "Player",
                senderPlatform = (int)LocalPlayerIdentity.CurrentPlatform,
                targetPuid = targetPuid,
                createdTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                presenceState = (int)GetLocalPresenceState(useLobbySystem, activeLobby),
                lobbyId = lobby?.CurrentLobbyId,
                hostAddress = lobby?.CurrentHostAddress ?? ConnectManager.Instance?.LocalProductUserIdString,
                joinCode = lobby?.CurrentJoinCode
            };
        }

        private FriendPresenceState ResolveFallbackPeerPresence(string key)
        {
            if (string.IsNullOrEmpty(key) || !IsPeerFresh(key))
            {
                return FriendPresenceState.Offline;
            }

            return _peerPresence.TryGetValue(key, out FriendPresenceState peerState)
                ? peerState
                : FriendPresenceState.InGame;
        }

        private bool IsPeerFresh(string puid)
        {
            return _onlinePuids.TryGetValue(puid, out DateTime lastSeen) &&
                (DateTime.UtcNow - lastSeen).TotalSeconds < PeerOnlineTimeoutSeconds;
        }
    }
}

