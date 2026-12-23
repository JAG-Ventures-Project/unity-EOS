namespace EOS.API
{
    /// <summary>
    /// Unified entry-point interface exposing all user-facing EOS package services:
    /// authentication, lobbies, friends, networking, cloud storage, and notifications.
    /// </summary>
    public interface IEOSAPI
    {
        /// <summary>
        /// Authentication, auto-login, local player identity, and logout operations.
        /// </summary>
        IEOSAuthAPI Auth { get; }

        /// <summary>
        /// Lobby creation, joining, ready states, invites, kicking, and match start/reset operations.
        /// </summary>
        IEOSLobbyAPI Lobby { get; }

        /// <summary>
        /// Friends lists, cross-play friend requests, player lookup, blocking, avatars, and lobby/join invites.
        /// </summary>
        IEOSFriendsAPI Friends { get; }

        /// <summary>
        /// Multiplayer network session operations (host, client, disconnect, and session queries).
        /// </summary>
        IEOSNetworkAPI Network { get; }

        /// <summary>
        /// Per-player EOS cloud storage (JSON save, load, and delete).
        /// </summary>
        IEOSStorageAPI Storage { get; }

        /// <summary>
        /// User-facing notification display and custom handler registration.
        /// </summary>
        IEOSNotificationAPI Notifications { get; }
    }
}
