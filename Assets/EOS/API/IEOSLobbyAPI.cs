using System;
using System.Collections.Generic;
using EOS.Lobby;
using Epic.OnlineServices;

namespace EOS.API
{
    /// <summary>
    /// Public API for creating, joining, managing, and starting matches from EOS lobbies.
    /// </summary>
    public interface IEOSLobbyAPI
    {
        /// <summary>
        /// Gets the EOS Lobby ID of the currently joined lobby, or <c>null</c>/empty if not in a lobby.
        /// </summary>
        string CurrentLobbyId { get; }

        /// <summary>
        /// Gets the join code (short code or lobby ID) players can share to join the current lobby.
        /// </summary>
        string CurrentJoinCode { get; }

        /// <summary>
        /// Gets the network address (host <see cref="ProductUserId"/>) of the current lobby owner.
        /// </summary>
        string CurrentHostAddress { get; }

        /// <summary>
        /// Gets the current number of members in the lobby.
        /// </summary>
        int CurrentMemberCount { get; }

        /// <summary>
        /// Gets the maximum member capacity of the currently joined lobby.
        /// </summary>
        uint CurrentMaxMembers { get; }

        /// <summary>
        /// Gets or sets the default maximum member count used when creating a new lobby.
        /// </summary>
        uint MaxLobbyMembers { get; set; }

        /// <summary>
        /// Gets whether the local player is currently in a lobby.
        /// </summary>
        bool IsInLobby { get; }

        /// <summary>
        /// Gets whether the local player is the owner (host) of the current lobby.
        /// </summary>
        bool IsLobbyOwner { get; }

        /// <summary>
        /// Gets whether all non-owner members in the lobby are currently marked as ready.
        /// </summary>
        bool AreAllJoinersReady { get; }

        /// <summary>
        /// Gets whether the match has been started in the current lobby.
        /// </summary>
        bool HasGameStarted { get; }

        /// <summary>
        /// Gets whether the local player is currently marked as ready in the lobby.
        /// </summary>
        bool IsLocalReady { get; }

        /// <summary>
        /// Gets or sets whether players are allowed to join the lobby after the match has already started.
        /// </summary>
        bool AllowJoinInProgress { get; set; }

        /// <summary>
        /// Gets or sets whether newly created lobbies generate a human-readable short join code.
        /// </summary>
        bool UseShortJoinCode { get; set; }

        /// <summary>
        /// Gets whether a manual reconnect attempt is currently in progress.
        /// </summary>
        bool IsReconnecting { get; }

        /// <summary>
        /// Gets whether a previous session is available to reconnect to.
        /// </summary>
        bool HasReconnectSession { get; }

        /// <summary>
        /// Gets the lobby ID of the previous session available for reconnection, or <c>null</c> if none.
        /// </summary>
        string ReconnectLobbyId { get; }

        /// <summary>
        /// Gets the local player's EOS <see cref="ProductUserId"/>.
        /// </summary>
        ProductUserId LocalProductUserId { get; }

        /// <summary>
        /// Raised when a new lobby is successfully created. Parameter is the lobby join code.
        /// </summary>
        event Action<string> OnLobbyCreated;

        /// <summary>
        /// Raised when the local player joins a lobby. Parameter is the lobby host address.
        /// </summary>
        event Action<string> OnLobbyJoined;

        /// <summary>
        /// Raised when the local player leaves or is removed from the lobby.
        /// </summary>
        event Action OnLobbyLeft;

        /// <summary>
        /// Raised when another player joins the current lobby.
        /// </summary>
        event Action<ProductUserId> OnPlayerJoined;

        /// <summary>
        /// Raised when another player leaves or is kicked from the current lobby.
        /// </summary>
        event Action<ProductUserId> OnPlayerLeft;

        /// <summary>
        /// Raised when a lobby operation fails. Parameter is a human-readable error message.
        /// </summary>
        event Action<string> OnLobbyError;

        /// <summary>
        /// Raised when the lobby owner starts the game. Parameter is the host network address to connect to.
        /// </summary>
        event Action<string> OnGameStarted;

        /// <summary>
        /// Raised when ready states change. Parameter indicates whether all joiners are currently ready.
        /// </summary>
        event Action<bool> OnReadyStatusChanged;

        /// <summary>
        /// Raised when lobby metadata or member attributes (such as display names or ready states) are updated.
        /// </summary>
        event Action OnLobbyUpdated;

        /// <summary>
        /// Raised when an EOS lobby invite is received from another player.
        /// </summary>
        event Action<LobbyInviteCallbackData> OnLobbyInviteReceived;

        /// <summary>
        /// Raised when the manual reconnect state changes. Parameters are <c>(isReconnecting, statusMessage)</c>.
        /// </summary>
        event Action<bool, string> OnReconnectStateChanged;

        /// <summary>
        /// Creates a new EOS lobby with the specified maximum number of members.
        /// </summary>
        /// <param name="maxMembers">Maximum number of players allowed in the lobby.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, joinCodeOrError)</c>.</param>
        void CreateLobby(uint maxMembers, Action<bool, string> onComplete = null);

        /// <summary>
        /// Searches for and joins an existing lobby using its short join code or lobby ID.
        /// </summary>
        /// <param name="joinCode">The join code or lobby ID shared by the host.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, hostAddressOrError)</c>.</param>
        void JoinLobbyByCode(string joinCode, Action<bool, string> onComplete = null);

        /// <summary>
        /// Accepts and joins a lobby using an EOS lobby invite ID.
        /// </summary>
        /// <param name="inviteId">The unique invite identifier received from EOS.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, hostAddressOrError)</c>.</param>
        void JoinLobbyByInvite(string inviteId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Leaves the current lobby. If the local player is the host, ownership migrates or the lobby is destroyed.
        /// </summary>
        /// <param name="onComplete">Optional callback invoked with <c>success</c> once the lobby has been left.</param>
        void LeaveLobby(Action<bool> onComplete = null);

        /// <summary>
        /// Signals to all lobby members via EOS lobby attributes that the match has started. Only callable by the lobby owner.
        /// </summary>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void StartGame(Action<bool, string> onComplete = null);

        /// <summary>
        /// Resets the lobby's match-started state back to pre-game so players can return to the lobby. Only callable by the lobby owner.
        /// </summary>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void ResetMatchState(Action<bool, string> onComplete = null);

        /// <summary>
        /// Sets the local player's ready state in the current lobby.
        /// </summary>
        /// <param name="isReady"><c>true</c> to mark ready; <c>false</c> to mark not ready.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void SetReadyStatus(bool isReady, Action<bool, string> onComplete = null);

        /// <summary>
        /// Toggles the local player's ready state in the current lobby.
        /// </summary>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void ToggleReadyStatus(Action<bool, string> onComplete = null);

        /// <summary>
        /// Resets the local player's ready state to not ready.
        /// </summary>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void ResetLocalReadyStatus(Action<bool, string> onComplete = null);

        /// <summary>
        /// Sends a lobby invite directly to a target player by their EOS <see cref="ProductUserId"/>.
        /// </summary>
        /// <param name="targetUserId">The EOS <see cref="ProductUserId"/> of the player to invite.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void SendInvite(ProductUserId targetUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Rejects and dismisses an incoming EOS lobby invite.
        /// </summary>
        /// <param name="inviteId">The unique invite identifier to reject.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void RejectInvite(string inviteId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Kicks a member from the current lobby. Only callable by the lobby owner.
        /// </summary>
        /// <param name="targetUserId">The EOS <see cref="ProductUserId"/> of the member to kick.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void KickMember(ProductUserId targetUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Returns a list of <see cref="ProductUserId"/> values for all members currently in the lobby.
        /// </summary>
        List<ProductUserId> GetCurrentMemberUserIds();

        /// <summary>
        /// Gets the display name of a specific lobby member.
        /// </summary>
        /// <param name="userId">The EOS <see cref="ProductUserId"/> of the member.</param>
        string GetMemberDisplayName(ProductUserId userId);

        /// <summary>
        /// Gets whether a specific lobby member is currently marked as ready.
        /// </summary>
        /// <param name="userId">The EOS <see cref="ProductUserId"/> of the member.</param>
        bool IsMemberReady(ProductUserId userId);

        /// <summary>
        /// Updates the local player's display name attribute in the current lobby.
        /// </summary>
        /// <param name="displayName">The new display name to publish.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c>.</param>
        void SetLocalMemberDisplayName(string displayName, Action<bool, string> onComplete = null);

        /// <summary>
        /// Resolves a network address (such as a <see cref="ProductUserId"/> string) to a lobby member's display name.
        /// </summary>
        /// <param name="address">The network address to resolve.</param>
        string ResolveDisplayName(string address);

        /// <summary>
        /// Checks for and leaves any orphaned lobby left over from a previous unexpected exit or crash.
        /// </summary>
        /// <param name="onComplete">Optional callback invoked once orphan cleanup completes.</param>
        void CheckAndCleanOrphanLobbyOnLogin(Action onComplete = null);

        /// <summary>
        /// Attempts to reconnect to the last lobby or match session.
        /// </summary>
        void TryReconnectToLastSession(Action<bool, string> onComplete = null);

        /// <summary>
        /// Cancels any active reconnect attempt.
        /// </summary>
        void CancelReconnect();
    }
}
