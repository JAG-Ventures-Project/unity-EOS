using System;
using System.Collections.Generic;
using Epic.OnlineServices;
using Epic.OnlineServices.Lobby;

namespace EOS.Lobby
{
    /// <summary>
    /// Owns lobby/member attributes (ready status, match state, display names) and member roster queries.
    /// </summary>
    internal sealed class LobbyAttributeService
    {
        private readonly LobbyInterface _lobbyHandle;
        private readonly LobbySessionState _state;
        private readonly Action<Action<bool, string>, bool, string> _completeOperation;
        private readonly Action<bool> _notifyReadyStatusChanged;

        public LobbyAttributeService(
            LobbyInterface lobbyHandle,
            LobbySessionState state,
            Action<Action<bool, string>, bool, string> completeOperation,
            Action<bool> notifyReadyStatusChanged)
        {
            _lobbyHandle = lobbyHandle;
            _state = state;
            _completeOperation = completeOperation;
            _notifyReadyStatusChanged = notifyReadyStatusChanged;
        }

        public void SetInitialLobbyAttributes(
            string lobbyId,
            string joinCode,
            Action onAppliedSuccess,
            Action<bool, string> onComplete)
        {
            if (!TryCreateModification(lobbyId, out LobbyModification modHandle, onComplete))
                return;

            AddPublicLobbyAttribute(modHandle, LobbyManager.JoinCodeKey, joinCode.Trim().ToUpperInvariant());
            AddPublicLobbyAttribute(modHandle, LobbyManager.HostAddressKey, _state.LocalProductUserId.ToString());
            AddPublicLobbyAttribute(modHandle, LobbyManager.MatchStartedKey, "false");
            AddPublicLobbyAttribute(modHandle, LobbyManager.AllowJoinInProgressKey, _state.AllowJoinInProgress ? "true" : "false");
            AddPublicLobbyAttribute(modHandle, LobbyManager.AllowedRejoinersKey, string.Empty);

            string hostDisplayName = LobbySessionState.ResolveLocalDisplayName("Host");
            AddPublicLobbyAttribute(modHandle, LobbyManager.HostNameKey, hostDisplayName);
            AddPublicMemberAttribute(modHandle, LobbyManager.DisplayNameKey, hostDisplayName);

            var updateOptions = new UpdateLobbyOptions { LobbyModificationHandle = modHandle };
            _lobbyHandle.UpdateLobby(ref updateOptions, (onComplete, modHandle, onAppliedSuccess), HandleInitialAttributesUpdated);
        }

        private void HandleInitialAttributesUpdated(ref UpdateLobbyCallbackInfo data)
        {
            var (onComplete, modHandle, onAppliedSuccess) =
                ((Action<bool, string>, LobbyModification, Action))data.ClientData;
            modHandle?.Release();

            if (data.ResultCode != Result.Success)
            {
                _completeOperation(onComplete, false, $"Setting lobby attributes failed: {data.ResultCode}");
                return;
            }

            _state.CurrentMemberCount = 1;
            _state.AreAllJoinersReady = true;
            onAppliedSuccess?.Invoke();
            _completeOperation(onComplete, true, _state.CurrentJoinCode);
        }

        public void StartGame(Action<bool, string> onComplete = null)
        {
            if (!_state.IsInLobby || !_state.IsLobbyOwner)
            {
                _completeOperation(onComplete, false, "[LobbyManager] Cannot start game: Not the lobby owner or not in a lobby.");
                return;
            }

            if (!TryCreateModification(_state.CurrentLobbyId, out LobbyModification modHandle, onComplete))
                return;

            // Keep lobby searchable so disconnected match participants can auto-rejoin even when AllowJoinInProgress is false;
            // unauthorized players are blocked by JoinFromDetailsHandle and EosTransport.ConnectionFilter.
            var permOptions = new LobbyModificationSetPermissionLevelOptions
            {
                PermissionLevel = LobbyPermissionLevel.Publicadvertised
        };
        modHandle.SetPermissionLevel(ref permOptions);

            SnapshotAllowedRejoiners();
            string rejoinersAttr = BuildAllowedRejoinersAttribute();
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyAttributeService] StartGame() updating EOS Lobby | LobbyId={_state.CurrentLobbyId}, AllowedRejoinersCount={_state.AllowedRejoiners.Count}, AllowedRejoiners='{rejoinersAttr}'");
            AddPublicLobbyAttribute(modHandle, LobbyManager.AllowedRejoinersKey, rejoinersAttr);
            AddPublicLobbyAttribute(modHandle, LobbyManager.MatchStartedKey, "true");

            var updateOptions = new UpdateLobbyOptions { LobbyModificationHandle = modHandle };
            _lobbyHandle.UpdateLobby(ref updateOptions, (onComplete, modHandle), HandleStartGameUpdateCallback);
        }

        private void HandleStartGameUpdateCallback(ref UpdateLobbyCallbackInfo data)
        {
            var (onComplete, modHandle) = ((Action<bool, string>, LobbyModification))data.ClientData;
            modHandle?.Release();

            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyAttributeService] HandleStartGameUpdateCallback | Result={data.ResultCode}, LobbyId={data.LobbyId}");

            if (data.ResultCode != Result.Success)
            {
                _completeOperation(onComplete, false, $"[LobbyManager] StartGame failed: {data.ResultCode}");
                return;
            }

            _state.HasGameStarted = true;
            if (_state.LocalProductUserId != null && _state.IsInLobby)
            {
                LobbyPreferences.SetInLobby(
                    _state.LocalProductUserId,
                    _state.CurrentLobbyId,
                    _state.IsLobbyOwner,
                    inMatch: true,
                    _state.EffectiveHostAddress,
                    _state.CurrentJoinCode);
            }
            _completeOperation(onComplete, true, null);
        }

        public void AddAllowedRejoiner(ProductUserId userId, Action<bool, string> onComplete = null)
        {
            if (userId == null || !userId.IsValid())
            {
                onComplete?.Invoke(false, "[LobbyManager] Target userId is invalid.");
                return;
            }

            string puid = userId.ToString();
            bool added = _state.AllowedRejoiners.Add(puid);
            if (!added || !_state.IsInLobby || !_state.IsLobbyOwner || !_state.HasGameStarted || _state.AllowJoinInProgress)
            {
                onComplete?.Invoke(true, null);
                return;
            }

            if (!TryCreateModification(_state.CurrentLobbyId, out LobbyModification modHandle, onComplete))
            {
                _state.AllowedRejoiners.Remove(puid);
                return;
            }

            AddPublicLobbyAttribute(modHandle, LobbyManager.AllowedRejoinersKey, BuildAllowedRejoinersAttribute());
            var updateOptions = new UpdateLobbyOptions { LobbyModificationHandle = modHandle };
            _lobbyHandle.UpdateLobby(
                ref updateOptions,
                (onComplete, modHandle),
                HandleUpdateCallback);
        }

        public void RemoveAllowedRejoiner(ProductUserId userId)
        {
            if (userId == null || !_state.AllowedRejoiners.Remove(userId.ToString()))
            {
                return;
            }

            if (!_state.IsInLobby || !_state.IsLobbyOwner || !_state.HasGameStarted)
            {
                return;
            }

            if (!TryCreateModification(_state.CurrentLobbyId, out LobbyModification modHandle, null))
            {
                return;
            }

            AddPublicLobbyAttribute(modHandle, LobbyManager.AllowedRejoinersKey, BuildAllowedRejoinersAttribute());
            var updateOptions = new UpdateLobbyOptions { LobbyModificationHandle = modHandle };
            _lobbyHandle.UpdateLobby(
                ref updateOptions,
                ((Action<bool, string>)null, modHandle),
                HandleUpdateCallback);
        }

        private void SnapshotAllowedRejoiners()
        {
            _state.AllowedRejoiners.Clear();
            List<ProductUserId> members = GetCurrentMemberUserIds();
            for (int i = 0; i < members.Count; i++)
            {
                ProductUserId member = members[i];
                if (member != null && member.IsValid())
                {
                    _state.AllowedRejoiners.Add(member.ToString());
                }
            }
        }

        private string BuildAllowedRejoinersAttribute()
        {
            if (_state.AllowedRejoiners.Count == 0)
            {
                return string.Empty;
            }

            // Cap to EOS lobby attribute value limit (~1000 bytes) while keeping the in-memory whitelist unbounded.
            var builder = new System.Text.StringBuilder();
            foreach (string puid in _state.AllowedRejoiners)
            {
                int needed = builder.Length == 0 ? puid.Length : puid.Length + 1;
                if (builder.Length + needed > 990)
                {
                    break;
                }

                if (builder.Length > 0) builder.Append(',');
                builder.Append(puid);
            }
            return builder.ToString();
        }

        public void SetReadyStatus(bool isReady, Action<bool, string> onComplete = null)
        {
            if (!_state.IsInLobby)
            {
                _completeOperation(onComplete, false, "[LobbyManager] Cannot set ready status: Not in a lobby.");
                return;
            }

            if (!TryCreateModification(_state.CurrentLobbyId, out LobbyModification modHandle, onComplete))
                return;

            AddPublicMemberAttribute(modHandle, LobbyManager.ReadyKey, isReady ? "true" : "false");

            var updateOptions = new UpdateLobbyOptions { LobbyModificationHandle = modHandle };
            _lobbyHandle.UpdateLobby(ref updateOptions, (onComplete, modHandle), HandleUpdateCallback);
        }

        public void ToggleReadyStatus(Action<bool, string> onComplete = null)
        {
            SetReadyStatus(!IsMemberReady(_state.LocalProductUserId), onComplete);
        }

        public void ResetLocalReadyStatus(Action<bool, string> onComplete = null)
        {
            if (!_state.IsInLobby || _state.IsLobbyOwner)
            {
                onComplete?.Invoke(true, null);
                return;
            }

            SetReadyStatus(false, onComplete);
        }

        public void ResetMatchState(Action<bool, string> onComplete = null)
        {
            if (!_state.IsInLobby || !_state.IsLobbyOwner)
            {
                _completeOperation(onComplete, false, "[LobbyManager] Cannot reset match state: Not the lobby owner or not in a lobby.");
                return;
            }

            if (!TryCreateModification(_state.CurrentLobbyId, out LobbyModification modHandle, onComplete))
                return;

            // Restore lobby to Publicadvertised so it can be searched/joined again
            var permOptions = new LobbyModificationSetPermissionLevelOptions
            {
                PermissionLevel = LobbyPermissionLevel.Publicadvertised
        };
            modHandle.SetPermissionLevel(ref permOptions);
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyAttributeService] ResetMatchState() updating EOS Lobby | LobbyId={_state.CurrentLobbyId}");
            _state.AllowedRejoiners.Clear();
            AddPublicLobbyAttribute(modHandle, LobbyManager.AllowedRejoinersKey, string.Empty);
            AddPublicLobbyAttribute(modHandle, LobbyManager.MatchStartedKey, "false");

            var updateOptions = new UpdateLobbyOptions { LobbyModificationHandle = modHandle };
            _lobbyHandle.UpdateLobby(ref updateOptions, (onComplete, modHandle), HandleResetMatchStateUpdateCallback);
        }

        private void HandleResetMatchStateUpdateCallback(ref UpdateLobbyCallbackInfo data)
{
    var (onComplete, modHandle) = ((Action<bool, string>, LobbyModification))data.ClientData;
    modHandle?.Release();

    global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={UnityEngine.Time.realtimeSinceStartup:F2}s][f={UnityEngine.Time.frameCount}][LobbyAttributeService] HandleResetMatchStateUpdateCallback | Result={data.ResultCode}, LobbyId={data.LobbyId}");

    if (data.ResultCode != Result.Success)
    {
        _completeOperation(onComplete, false, $"[LobbyManager] ResetMatchState failed: {data.ResultCode}");
        return;
    }

    _state.HasGameStarted = false;
    if (_state.LocalProductUserId != null && _state.IsInLobby)
    {
        LobbyPreferences.SetInLobby(
            _state.LocalProductUserId,
            _state.CurrentLobbyId,
            _state.IsLobbyOwner,
            inMatch: false,
            _state.EffectiveHostAddress,
            _state.CurrentJoinCode);
    }
    _completeOperation(onComplete, true, null);
}

public void SetLocalMemberDisplayName(string displayName, Action<bool, string> onComplete = null)
{
    if (!_state.IsInLobby) return;

    if (!TryCreateModification(_state.CurrentLobbyId, out LobbyModification modHandle, onComplete))
        return;

    AddPublicMemberAttribute(modHandle, LobbyManager.DisplayNameKey, displayName);

    var updateOptions = new UpdateLobbyOptions { LobbyModificationHandle = modHandle };
    _lobbyHandle.UpdateLobby(
        ref updateOptions,
        (onComplete, modHandle),
        HandleUpdateCallback);
}

        private void HandleUpdateCallback(ref UpdateLobbyCallbackInfo data)
{
    var (onComplete, modHandle) = ((Action<bool, string>, LobbyModification))data.ClientData;
    modHandle?.Release();

    if (data.ResultCode != Result.Success && data.ResultCode != Result.NoChange)
    {
        _completeOperation(onComplete, false, $"[LobbyManager] Lobby update failed: {data.ResultCode}");
        return;
    }

    _completeOperation(onComplete, true, null);
}

public List<ProductUserId> GetCurrentMemberUserIds()
{
    var userIds = new List<ProductUserId>();
    if (!_state.TryCopyCurrentDetails(_lobbyHandle, out LobbyDetails detailsHandle))
    {
        if (_state.LocalProductUserId != null) userIds.Add(_state.LocalProductUserId);
        return userIds;
    }

    var countOptions = new LobbyDetailsGetMemberCountOptions();
    uint count = detailsHandle.GetMemberCount(ref countOptions);
    for (uint i = 0; i < count; i++)
    {
        var memberOptions = new LobbyDetailsGetMemberByIndexOptions { MemberIndex = i };
        ProductUserId puid = detailsHandle.GetMemberByIndex(ref memberOptions);
        if (puid != null) userIds.Add(puid);
    }

    detailsHandle.Release();
    return userIds;
}

public string GetMemberDisplayName(ProductUserId userId)
{
    if (userId == null || userId == _state.LocalProductUserId)
    {
        return LobbySessionState.ResolveLocalDisplayName("Player");
    }

    if (!_state.TryCopyCurrentDetails(_lobbyHandle, out LobbyDetails detailsHandle))
    {
        string fallback = LobbyManager.ExternalDisplayNameResolver?.Invoke(userId.ToString());
        return !string.IsNullOrEmpty(fallback) ? fallback : "Player";
    }

    LobbySessionState.TryReadMemberAttribute(detailsHandle, userId, LobbyManager.DisplayNameKey, out string displayName);
    detailsHandle.Release();

    if (string.IsNullOrWhiteSpace(displayName) || displayName == "Player")
    {
        string fallback = LobbyManager.ExternalDisplayNameResolver?.Invoke(userId.ToString());
        if (!string.IsNullOrEmpty(fallback))
        {
            displayName = fallback;
        }
    }

    return !string.IsNullOrWhiteSpace(displayName) ? displayName : "Player";
}

public string ResolveDisplayName(string address)
{
    if (string.IsNullOrEmpty(address)) return null;
    var userId = ProductUserId.FromString(address);
    return userId != null ? GetMemberDisplayName(userId) : null;
}

public bool IsMemberReady(ProductUserId userId)
{
    if (userId == null || !_state.IsInLobby) return false;
    if (userId == _state.LocalProductUserId && _state.IsLobbyOwner) return true;

    if (!_state.TryCopyCurrentDetails(_lobbyHandle, out LobbyDetails detailsHandle))
        return false;

        var copyInfoOptions = new LobbyDetailsCopyInfoOptions();
    if (detailsHandle.CopyInfo(ref copyInfoOptions, out LobbyDetailsInfo? info) == Result.Success &&
        info.HasValue &&
        userId == info.Value.LobbyOwnerUserId)
    {
        detailsHandle.Release();
        return true;
    }

    bool isReady = LobbySessionState.TryReadMemberAttribute(detailsHandle, userId, LobbyManager.ReadyKey, out string value)
        && value == "true";

    detailsHandle.Release();
    return isReady;
}

public bool UpdateAndCheckReadyStatus()
{
    if (!_state.TryCopyCurrentDetails(_lobbyHandle, out LobbyDetails detailsHandle))
    {
        return _state.AreAllJoinersReady;
    }

    var countOptions = new LobbyDetailsGetMemberCountOptions();
    uint memberCount = detailsHandle.GetMemberCount(ref countOptions);
    _state.CurrentMemberCount = (int)memberCount;

    ProductUserId ownerUserId = null;
        var copyInfoOptions = new LobbyDetailsCopyInfoOptions();
    if (detailsHandle.CopyInfo(ref copyInfoOptions, out LobbyDetailsInfo? info) == Result.Success && info.HasValue)
    {
        ownerUserId = info.Value.LobbyOwnerUserId;
        _state.CurrentMaxMembers = info.Value.MaxMembers;
    }

    bool allReady = true;
    int joinerCount = 0;

    for (uint i = 0; i < memberCount; i++)
    {
        var memberOptions = new LobbyDetailsGetMemberByIndexOptions { MemberIndex = i };
        ProductUserId memberPuid = detailsHandle.GetMemberByIndex(ref memberOptions);
        if (memberPuid == null || memberPuid == ownerUserId)
            continue;

        joinerCount++;
        if (!LobbySessionState.TryReadMemberAttribute(detailsHandle, memberPuid, LobbyManager.ReadyKey, out string readyVal) ||
            readyVal != "true")
        {
            allReady = false;
        }
    }

    detailsHandle.Release();

    _state.AreAllJoinersReady = (joinerCount == 0) || allReady;
    _notifyReadyStatusChanged?.Invoke(_state.AreAllJoinersReady);
    return _state.AreAllJoinersReady;
}

private bool TryCreateModification(string lobbyId, out LobbyModification modHandle, Action<bool, string> onComplete)
{
    var modOptions = new UpdateLobbyModificationOptions
    {
        LobbyId = lobbyId,
        LocalUserId = _state.LocalProductUserId
    };
    Result result = _lobbyHandle.UpdateLobbyModification(ref modOptions, out modHandle);
    if (result != Result.Success)
    {
        _completeOperation(onComplete, false, $"UpdateLobbyModification failed: {result}");
        return false;
    }
    return true;
}

private static void AddPublicLobbyAttribute(LobbyModification modHandle, string key, string value)
{

    var options = new LobbyModificationAddAttributeOptions
    {
        Attribute = new AttributeData { Key = key, Value = value },
        Visibility = LobbyAttributeVisibility.Public
}
;
modHandle.AddAttribute(ref options);
        }

        private static void AddPublicMemberAttribute(LobbyModification modHandle, string key, string value)
{

    var options = new LobbyModificationAddMemberAttributeOptions
    {
        Attribute = new AttributeData { Key = key, Value = value },
        Visibility = LobbyAttributeVisibility.Public
}
;
modHandle.AddMemberAttribute(ref options);
        }
    }
}

