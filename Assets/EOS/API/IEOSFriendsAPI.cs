using System;
using System.Collections.Generic;
using EOS.Auth;
using EOS.Friends;
using Epic.OnlineServices;
using UnityEngine;

namespace EOS.API
{
    /// <summary>
    /// Public API for managing friends lists, cross-play friend requests, player search,
    /// blocking, avatars, lobby invitations, and join requests.
    /// </summary>
    public interface IEOSFriendsAPI
    {
        /// <summary>
        /// Gets whether the friends subsystem has finished initializing and is ready for use.
        /// </summary>
        bool IsInitialized { get; }

        /// <summary>
        /// Gets whether a friends list refresh is currently in progress.
        /// </summary>
        bool IsRefreshing { get; }

        /// <summary>
        /// Gets the combined list of platform (Epic/Steam) and cross-play friends.
        /// </summary>
        IReadOnlyList<FriendModel> AllFriends { get; }

        /// <summary>
        /// Gets the list of players currently blocked by the local user.
        /// </summary>
        IReadOnlyList<FriendModel> BlockedPlayers { get; }

        /// <summary>
        /// Gets the list of pending incoming friend requests awaiting a response.
        /// </summary>
        IReadOnlyList<FriendModel> IncomingRequests { get; }

        /// <summary>
        /// Gets the list of pending outgoing friend requests sent by the local user.
        /// </summary>
        IReadOnlyList<FriendModel> OutgoingRequests { get; }

        /// <summary>
        /// Gets the list of pending incoming lobby invitations.
        /// </summary>
        IReadOnlyList<LobbyInviteModel> PendingInvites { get; }

        /// <summary>
        /// Raised whenever any friend list, request list, block list, or presence state changes.
        /// </summary>
        event Action OnFriendsListUpdated;

        /// <summary>
        /// Raised when a friend's avatar texture finishes loading. Parameters are <c>(platformUserId, avatarTexture)</c>.
        /// </summary>
        event Action<string, Texture2D> OnFriendAvatarLoaded;

        /// <summary>
        /// Raised when a social notification (such as a friend request or join request) arrives.
        /// </summary>
        event Action<FriendNotification> OnNotificationReceived;

        /// <summary>
        /// Raised when a new lobby invitation is received.
        /// </summary>
        event Action<LobbyInviteModel> OnInviteReceived;

        /// <summary>
        /// Raised when a pending lobby invitation is accepted, declined, or removed. Parameter is the invite ID.
        /// </summary>
        event Action<string> OnInviteRemoved;

        /// <summary>
        /// Refreshes platform friends, cross-play friends, presence states, and pending requests.
        /// </summary>
        /// <param name="onComplete">Optional callback invoked when the refresh completes.</param>
        void RefreshFriends(Action onComplete = null);

        /// <summary>
        /// Looks up a player by user code (ProductUserId) or platform ID without modifying any relationship.
        /// </summary>
        /// <param name="identifier">The user code or platform identifier to search for.</param>
        /// <param name="onComplete">Callback invoked with the <see cref="PlayerLookupResult"/>.</param>
        void ResolvePlayer(string identifier, Action<PlayerLookupResult> onComplete);

        /// <summary>
        /// Resolves a player by user code or platform ID and immediately sends them a friend request.
        /// </summary>
        /// <param name="searchIdentifier">The user code or platform identifier of the player to add.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void AddFriend(string searchIdentifier, Action<bool, string> onComplete = null);

        /// <summary>
        /// Sends a cross-play friend request to a known player.
        /// </summary>
        /// <param name="productUserId">Target player's EOS ProductUserId string.</param>
        /// <param name="displayName">Target player's display name.</param>
        /// <param name="platform">Target player's login platform, if known.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void SendFriendRequest(string productUserId, string displayName, LoginProvider platform, Action<bool, string> onComplete = null);

        /// <summary>
        /// Accepts a pending incoming friend request from the specified player.
        /// </summary>
        /// <param name="productUserId">Sender's EOS ProductUserId string.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void AcceptFriendRequest(string productUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Declines a pending incoming friend request from the specified player.
        /// </summary>
        /// <param name="productUserId">Sender's EOS ProductUserId string.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void DeclineFriendRequest(string productUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Removes an existing cross-play friend from the local user's friends list.
        /// </summary>
        /// <param name="productUserId">Friend's EOS ProductUserId string.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void RemoveFriend(string productUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Blocks a player by their EOS ProductUserId and display name.
        /// </summary>
        /// <param name="productUserId">Target player's EOS ProductUserId string.</param>
        /// <param name="displayName">Target player's display name.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void BlockPlayer(string productUserId, string displayName, Action<bool, string> onComplete = null);

        /// <summary>
        /// Blocks an existing friend using their <see cref="FriendModel"/>.
        /// </summary>
        /// <param name="friend">The friend to block.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void BlockFriend(FriendModel friend, Action<bool, string> onComplete = null);

        /// <summary>
        /// Unblocks a previously blocked player.
        /// </summary>
        /// <param name="productUserId">Blocked player's EOS ProductUserId string.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void UnblockPlayer(string productUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Returns the current relationship status with the specified player.
        /// </summary>
        /// <param name="productUserId">Target player's EOS ProductUserId string.</param>
        FriendRelationStatus GetRelationship(string productUserId);

        /// <summary>
        /// Returns the current relationship status with the specified player, using display name as a fallback match.
        /// </summary>
        /// <param name="productUserId">Target player's EOS ProductUserId string.</param>
        /// <param name="displayName">Target player's display name.</param>
        FriendRelationStatus GetRelationship(string productUserId, string displayName);

        /// <summary>
        /// Invites a friend to the local player's current lobby or active game session.
        /// </summary>
        /// <param name="friend">The friend to invite.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void InviteFriend(FriendModel friend, Action<bool, string> onComplete = null);

        /// <summary>
        /// Invites a player directly to the current lobby by their EOS <see cref="ProductUserId"/>.
        /// </summary>
        /// <param name="targetUserId">Target player's EOS <see cref="ProductUserId"/>.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void InviteFriendToLobby(ProductUserId targetUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Accepts a pending lobby invitation and joins the inviter's lobby.
        /// </summary>
        /// <param name="inviteId">The unique invite identifier to accept.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void AcceptLobbyInvite(string inviteId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Declines and removes a pending lobby invitation.
        /// </summary>
        /// <param name="inviteId">The unique invite identifier to decline.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void DeclineLobbyInvite(string inviteId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Sends a request to join a friend's current lobby or game session.
        /// </summary>
        /// <param name="friend">The friend whose session you want to join.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void SendJoinRequest(FriendModel friend, Action<bool, string> onComplete = null);

        /// <summary>
        /// Accepts a pending join request from another player, inviting them into the local session.
        /// </summary>
        /// <param name="productUserId">Requester's EOS ProductUserId string.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void AcceptJoinRequest(string productUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Declines a pending join request from another player.
        /// </summary>
        /// <param name="productUserId">Requester's EOS ProductUserId string.</param>
        /// <param name="onComplete">Optional callback invoked with <c>(success, statusMessage)</c>.</param>
        void DeclineJoinRequest(string productUserId, Action<bool, string> onComplete = null);

        /// <summary>
        /// Returns <c>true</c> if the specified friend is already in the same lobby or active network game as the local player.
        /// </summary>
        /// <param name="friend">The friend to check.</param>
        bool IsPlayerInSameLobbyOrGame(FriendModel friend);

        /// <summary>
        /// Returns the pending <see cref="LobbyInviteModel"/> sent by the specified friend, or <c>null</c> if none exists.
        /// </summary>
        /// <param name="friend">The friend to check for a pending invite.</param>
        LobbyInviteModel GetPendingInviteForFriend(FriendModel friend);

        /// <summary>
        /// Returns the cached avatar <see cref="Texture2D"/> for the specified player, or <c>null</c> if not loaded.
        /// </summary>
        /// <param name="productUserId">Target player's EOS ProductUserId string.</param>
        Texture2D ResolveAvatarTexture(string productUserId);
    }
}
