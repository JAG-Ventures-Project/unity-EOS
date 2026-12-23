using System;

namespace EOS.API
{
    /// <summary>
    /// Public API for controlling the underlying multiplayer network session (starting a host,
    /// connecting as a client, stopping the session, and monitoring disconnections).
    /// </summary>
    public interface IEOSNetworkAPI
    {
        /// <summary>
        /// Gets whether the local instance is currently running as an active server/host.
        /// </summary>
        bool IsServerActive { get; }

        /// <summary>
        /// Gets whether the local client is currently connected to a host.
        /// </summary>
        bool IsClientConnected { get; }

        /// <summary>
        /// Gets whether the local client is active (connecting or connected).
        /// </summary>
        bool IsClientActive { get; }

        /// <summary>
        /// Gets whether automatic match rejoin is enabled on the active network session service.
        /// </summary>
        bool AutoRejoinMatch { get; }

        /// <summary>
        /// Gets or sets the maximum number of concurrent network connections allowed when hosting.
        /// </summary>
        int MaxConnections { get; set; }

        /// <summary>
        /// Optional resolver that maps a network address to a player display name for UI or diagnostics.
        /// </summary>
        Func<string, string> CustomAddressDisplayNameResolver { get; set; }

        /// <summary>
        /// Optional validator invoked on incoming connections to approve or reject a connecting player's address.
        /// </summary>
        Func<string, bool> ConnectionValidator { get; set; }

        /// <summary>
        /// Raised when the local client disconnects unexpectedly from the host.
        /// </summary>
        event Action OnUnexpectedClientDisconnect;

        /// <summary>
        /// Starts hosting a multiplayer session and optionally transitions to the specified gameplay scene.
        /// </summary>
        /// <param name="targetScene">Optional scene name to load when hosting starts.</param>
        void StartHost(string targetScene = null);

        /// <summary>
        /// Connects as a client to the host at the specified network address (typically the host's EOS ProductUserId).
        /// </summary>
        /// <param name="hostAddress">The host's EOS network address.</param>
        void StartClient(string hostAddress);

        /// <summary>
        /// Stops the active host or client network session and disconnects from the match.
        /// </summary>
        void StopNetwork();

        /// <summary>
        /// Checks whether a player is currently connected in the active network session.
        /// </summary>
        /// <param name="productUserId">Target player's EOS ProductUserId string.</param>
        /// <param name="displayName">Optional display name fallback.</param>
        bool IsPlayerInSession(string productUserId, string displayName = null);
    }
}
