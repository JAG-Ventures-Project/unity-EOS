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
        private const float OnlineHeartbeatIntervalSeconds = 6f;
        private const float OfflineProbeIntervalSeconds = 20f;
        private const float DisconnectProbeCooldownSeconds = 18f;

        private readonly ICrossPlayFriendsStore _friendsStore;
        private readonly IFriendSignalChannel _signalChannel;

        private readonly Dictionary<string, DateTime> _onlinePuids = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, FriendPresenceState> _peerPresence = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _peerLobbyId = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _peerHostAddress = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, float> _probeCooldownUntil = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _syncedDisplayNamePuids = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _lobbyMemberPuidsBuffer = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _lobbyMemberNamesBuffer = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _expiredPeersBuffer = new();

        private float _onlineHeartbeatTimer;
        private float _offlineProbeTimer;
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
            if (allFriends.Count == 0) return false;

            _onlineHeartbeatTimer += deltaTime;
            _offlineProbeTimer += deltaTime;
            FriendPresenceState currentPresence = GetLocalPresenceState(useLobbySystem, activeLobby);

            if (currentPresence != _lastLocalPresence)
            {
                FriendPresenceState prevPresence = _lastLocalPresence;
                _lastLocalPresence = currentPresence;
                _onlineHeartbeatTimer = 0f;
                EOSSDKManager.LogConnection($"[FRIENDS-TRACE][{TraceTimestamp}] LocalPresenceChanged | Player='{LocalDisplayName}' ({prevPresence} -> {currentPresence}) -> pinging active friends");
                PingActiveFriends(allFriends, useLobbySystem, activeLobby);
                return false;
            }

            bool evicted = false;
            if (_onlineHeartbeatTimer >= OnlineHeartbeatIntervalSeconds)
            {
                _onlineHeartbeatTimer = 0f;
                PingActiveFriends(allFriends, useLobbySystem, activeLobby);
                evicted = EvictExpiredPeers();
            }

            if (_offlineProbeTimer >= OfflineProbeIntervalSeconds)
            {
                _offlineProbeTimer = 0f;
                ProbeOfflineFriends(allFriends, useLobbySystem, activeLobby);
            }

            return evicted;
        }

        public void PingFriend(string targetPuid, bool useLobbySystem, ILobby activeLobby)
        {
            if (string.IsNullOrEmpty(targetPuid) || _friendsStore.IsBlocked(targetPuid)) return;

            FriendSignal ping = BuildPresenceSignal(FriendSignalType.PresencePing, targetPuid, useLobbySystem, activeLobby);
            EOSSDKManager.LogConnection($"[FRIENDS-TRACE][{TraceTimestamp}] SEND PresencePing | Sender='{LocalDisplayName}' -> Receiver='{ResolvePeerName(targetPuid)}' | localState={(FriendPresenceState)ping.presenceState}");
            _signalChannel?.Send(targetPuid, ping);
        }

        public void PingAllFriends(IReadOnlyList<FriendModel> allFriends, bool useLobbySystem, ILobby activeLobby)
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < allFriends.Count; i++)
            {
                string puid = allFriends[i].ProductUserId;
                if (string.IsNullOrEmpty(puid)) continue;

                if (IsPeerActive(puid) || !IsInProbeCooldown(puid, now))
                {
                    PingFriend(puid, useLobbySystem, activeLobby);
                }
            }
        }

        private void PingActiveFriends(IReadOnlyList<FriendModel> allFriends, bool useLobbySystem, ILobby activeLobby)
        {
            for (int i = 0; i < allFriends.Count; i++)
            {
                string puid = allFriends[i].ProductUserId;
                if (!string.IsNullOrEmpty(puid) && IsPeerActive(puid))
                {
                    PingFriend(puid, useLobbySystem, activeLobby);
                }
            }
        }

        private void ProbeOfflineFriends(IReadOnlyList<FriendModel> allFriends, bool useLobbySystem, ILobby activeLobby)
        {
            float now = Time.unscaledTime;
            for (int i = 0; i < allFriends.Count; i++)
            {
                string puid = allFriends[i].ProductUserId;
                if (string.IsNullOrEmpty(puid) || IsPeerActive(puid) || IsInProbeCooldown(puid, now)) continue;

                PingFriend(puid, useLobbySystem, activeLobby);
            }
        }

        public bool HandlePeerDisconnected(string peerPuid)
        {
            if (string.IsNullOrEmpty(peerPuid)) return false;

            // If this peer is still in our active Mirror session (e.g., EOSFriendSignal closed during a P2P reset),
            // keep their presence intact and allow quick re-probe instead of marking them Offline for 18s.
            if (NetworkService.Current.IsPlayerInSession(peerPuid))
            {
                EOSSDKManager.LogConnectionWarning($"[FRIENDS-TRACE][{TraceTimestamp}] PeerDisconnected (kept online - still in Mirror session) | Peer='{ResolvePeerName(peerPuid)}' | Local='{LocalDisplayName}'");
                _probeCooldownUntil[peerPuid] = Time.unscaledTime + 2f;
                return false;
            }

            bool hadState = _onlinePuids.Remove(peerPuid);
            hadState |= _peerPresence.Remove(peerPuid);
            hadState |= _peerLobbyId.Remove(peerPuid);
            hadState |= _peerHostAddress.Remove(peerPuid);
            _syncedDisplayNamePuids.Remove(peerPuid);
            _probeCooldownUntil[peerPuid] = Time.unscaledTime + DisconnectProbeCooldownSeconds;
            EOSSDKManager.LogConnectionWarning($"[FRIENDS-TRACE][{TraceTimestamp}] PeerDisconnected -> Offline | Peer='{ResolvePeerName(peerPuid)}' | Local='{LocalDisplayName}' | hadState={hadState}, cooldown={DisconnectProbeCooldownSeconds}s");
            return hadState;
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
                EOSSDKManager.LogConnection($"[FRIENDS-TRACE][{TraceTimestamp}] SEND BroadcastOffline | Sender='{LocalDisplayName}' -> Receiver='{ResolvePeerName(targetPuid)}'");
                _signalChannel.Send(targetPuid, offlineSignal);
            }
        }

        public bool HandlePresencePing(string senderPuid, FriendSignal signal, bool useLobbySystem, ILobby activeLobby)
        {
            FriendPresenceState prevState = _peerPresence.TryGetValue(senderPuid, out FriendPresenceState existing) ? existing : FriendPresenceState.Offline;
            bool changed = RecordPeerPresence(senderPuid, signal);
            FriendSignal pong = BuildPresenceSignal(FriendSignalType.PresencePong, senderPuid, useLobbySystem, activeLobby);
            EOSSDKManager.LogConnection($"[FRIENDS-TRACE][{TraceTimestamp}] RECV PresencePing -> SEND PresencePong | Sender='{ResolvePeerName(senderPuid, signal.senderName)}' -> Receiver='{LocalDisplayName}' | peerState={prevState}->{(FriendPresenceState)signal.presenceState}, changed={changed} | replyState={(FriendPresenceState)pong.presenceState}");
            _signalChannel?.Send(senderPuid, pong);
            return changed;
        }

        public bool HandlePresencePong(string senderPuid, FriendSignal signal)
        {
            FriendPresenceState prevState = _peerPresence.TryGetValue(senderPuid, out FriendPresenceState existing) ? existing : FriendPresenceState.Offline;
            bool changed = RecordPeerPresence(senderPuid, signal);
            EOSSDKManager.LogConnection($"[FRIENDS-TRACE][{TraceTimestamp}] RECV PresencePong | Sender='{ResolvePeerName(senderPuid, signal.senderName)}' -> Receiver='{LocalDisplayName}' | peerState={prevState}->{(FriendPresenceState)signal.presenceState}, changed={changed}");
            return changed;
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
            _probeCooldownUntil.Clear();
            _syncedDisplayNamePuids.Clear();
            _onlineHeartbeatTimer = 0f;
            _offlineProbeTimer = 0f;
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
                _syncedDisplayNamePuids.Remove(senderPuid);
                _probeCooldownUntil[senderPuid] = Time.unscaledTime + DisconnectProbeCooldownSeconds;
                _signalChannel?.ClosePeer(senderPuid);
                return hadState;
            }

            _probeCooldownUntil.Remove(senderPuid);
            bool wasFresh = IsPeerFresh(senderPuid);
            bool stateChanged = !_peerPresence.TryGetValue(senderPuid, out FriendPresenceState prevState) || prevState != state;

            _onlinePuids[senderPuid] = DateTime.UtcNow;
            _peerPresence[senderPuid] = state;

            bool nameUpdated = TrySyncCrossPlayFriendDisplayName(senderPuid, state, signal.senderName);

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

            return !wasFresh || stateChanged || lobbyChanged || hostChanged || nameUpdated;
        }

        private bool TrySyncCrossPlayFriendDisplayName(string senderPuid, FriendPresenceState state, string senderName)
        {
            if (state != FriendPresenceState.InGame || _syncedDisplayNamePuids.Contains(senderPuid))
            {
                return false;
            }

            if (!_friendsStore.TryGetFriend(senderPuid, out _))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(senderName))
            {
                return false;
            }

            string trimmedName = senderName.Trim();
            if (string.Equals(trimmedName, "Player", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _syncedDisplayNamePuids.Add(senderPuid);

            if (!_friendsStore.UpdateFriendDisplayName(senderPuid, trimmedName))
            {
                return false;
            }

            _friendsStore.Save();
            return true;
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

            float cooldownUntil = Time.unscaledTime + DisconnectProbeCooldownSeconds;
            for (int i = 0; i < _expiredPeersBuffer.Count; i++)
            {
                string puid = _expiredPeersBuffer[i];
                EOSSDKManager.LogConnectionWarning($"[FRIENDS-TRACE][{TraceTimestamp}] PeerTimeout ({PeerOnlineTimeoutSeconds}s) -> Offline | Peer='{ResolvePeerName(puid)}' | Local='{LocalDisplayName}'");
                _onlinePuids.Remove(puid);
                _peerPresence.Remove(puid);
                _peerLobbyId.Remove(puid);
                _peerHostAddress.Remove(puid);
                _syncedDisplayNamePuids.Remove(puid);
                _probeCooldownUntil[puid] = cooldownUntil;
                _signalChannel?.ClosePeer(puid);
            }

            return true;
        }

        private static string TraceTimestamp => DateTime.Now.ToString("HH:mm:ss.fff");
        private static string LocalDisplayName => EOSSDKManager.LocalDisplayName ?? "Player";

        private string ResolvePeerName(string puid, string fallbackName = null)
        {
            if (!string.IsNullOrWhiteSpace(fallbackName) && !string.Equals(fallbackName, "Player", StringComparison.OrdinalIgnoreCase))
            {
                return fallbackName;
            }

            if (!string.IsNullOrEmpty(puid) && _friendsStore.TryGetFriend(puid, out CrossPlayFriendEntry entry) && !string.IsNullOrWhiteSpace(entry.displayName))
            {
                return entry.displayName;
            }

            if (FriendsManager.HasInstance)
            {
                var friends = FriendsManager.Instance.AllFriends;
                for (int i = 0; i < friends.Count; i++)
                {
                    if (string.Equals(friends[i].ProductUserId, puid, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(friends[i].DisplayName))
                    {
                        return friends[i].DisplayName;
                    }
                }
            }

            return string.IsNullOrEmpty(puid) ? "Unknown" : puid;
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

        private bool IsPeerActive(string puid)
        {
            return (_signalChannel != null && _signalChannel.IsPeerConnected(puid)) || IsPeerFresh(puid);
        }

        private bool IsInProbeCooldown(string puid, float now)
        {
            if (!_probeCooldownUntil.TryGetValue(puid, out float until))
            {
                return false;
            }

            if (now >= until)
            {
                _probeCooldownUntil.Remove(puid);
                return false;
            }

            return true;
        }

        private bool IsPeerFresh(string puid)
        {
            return _onlinePuids.TryGetValue(puid, out DateTime lastSeen) &&
                (DateTime.UtcNow - lastSeen).TotalSeconds < PeerOnlineTimeoutSeconds;
        }
    }
}

