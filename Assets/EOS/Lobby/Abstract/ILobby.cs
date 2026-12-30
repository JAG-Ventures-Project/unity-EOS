using System;
using System.Collections.Generic;
using Epic.OnlineServices;

namespace EOS.Lobby
{
    public interface ILobby
    {
        string CurrentLobbyId { get; }
        string CurrentJoinCode { get; }
        string CurrentHostAddress { get; }
        int CurrentMemberCount { get; }
        uint CurrentMaxMembers { get; }
        uint MaxLobbyMembers { get; set; }
        bool IsInLobby { get; }
        bool IsLobbyOwner { get; }
        bool AreAllJoinersReady { get; }
        bool IsCleaningOrphan { get; }
        bool HasGameStarted { get; }
        bool AllowJoinInProgress { get; set; }
        bool UseShortJoinCode { get; set; }
        bool IsReconnecting { get; }
        bool HasReconnectSession { get; }
        string ReconnectLobbyId { get; }
        ProductUserId LocalProductUserId { get; }
        bool IsLocalReady { get; }
        event Action<string> OnLobbyCreated;
        event Action<string> OnLobbyJoined;
        event Action OnLobbyLeft;
        event Action<ProductUserId> OnPlayerJoined;
        event Action<ProductUserId> OnPlayerLeft;
        event Action<string> OnLobbyError;
        event Action<string> OnGameStarted;
        event Action<bool> OnReadyStatusChanged;
        event Action OnLobbyUpdated;
        event Action<LobbyInviteCallbackData> OnLobbyInviteReceived;
        event Action<bool, string> OnReconnectStateChanged;
        bool IsRejoinAllowed(string productUserId);
        void CancelReconnect();
        void TryReconnectToLastSession(Action<bool, string> onComplete = null);
        void CreateLobby(uint maxMembers, Action<bool, string> onComplete = null);
        void JoinLobbyByCode(string joinCode, Action<bool, string> onComplete = null);
        void JoinLobbyByInvite(string inviteId, Action<bool, string> onComplete = null);
        void SendInvite(ProductUserId targetUserId, Action<bool, string> onComplete = null);
        void RejectInvite(string inviteId, Action<bool, string> onComplete = null);
        void LeaveLobby(Action<bool> onComplete = null);
        void StartGame(Action<bool, string> onComplete = null);
        void SetReadyStatus(bool isReady, Action<bool, string> onComplete = null);
        void ToggleReadyStatus(Action<bool, string> onComplete = null);
        void ResetLocalReadyStatus(Action<bool, string> onComplete = null);
        void SetLocalMemberDisplayName(string displayName, Action<bool, string> onComplete = null);
        void ResetMatchState(Action<bool, string> onComplete = null);
        string ResolveDisplayName(string address);
        void HandleNetworkDisconnect();
        bool UpdateAndCheckReadyStatus();
        List<ProductUserId> GetCurrentMemberUserIds();
        string GetMemberDisplayName(ProductUserId userId);
        bool IsMemberReady(ProductUserId userId);
        void KickMember(ProductUserId targetUserId, Action<bool, string> onComplete = null);
        void CheckAndCleanOrphanLobbyOnLogin(Action onComplete = null);
        void Dispose();
    }
}