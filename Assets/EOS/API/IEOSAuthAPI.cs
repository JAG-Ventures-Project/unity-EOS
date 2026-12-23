using System;
using EOS.Auth;
using Epic.OnlineServices;
using UnityEngine;

namespace EOS.API
{
    /// <summary>
    /// Public API for authenticating players with Epic Games, Steam, or Guest accounts,
    /// handling silent auto-login, querying local player identity, and signing out.
    /// </summary>
    public interface IEOSAuthAPI
    {
        /// <summary>
        /// Gets whether a player is currently signed in to EOS Connect.
        /// </summary>
        bool IsLoggedIn { get; }

        /// <summary>
        /// Gets the display name of the currently signed-in local player.
        /// </summary>
        string LocalDisplayName { get; }

        /// <summary>
        /// Gets the shareable user code (local <see cref="ProductUserId"/> string) that other players can use to find or add this player.
        /// </summary>
        string LocalUserCode { get; }

        /// <summary>
        /// Gets the EOS <see cref="ProductUserId"/> of the currently signed-in local player.
        /// </summary>
        ProductUserId LocalProductUserId { get; }

        /// <summary>
        /// Gets the authentication provider used for the current active session.
        /// </summary>
        LoginProvider CurrentProvider { get; }

        /// <summary>
        /// Gets the last remembered authentication provider saved for auto-login.
        /// </summary>
        LoginProvider RememberedProvider { get; }

        /// <summary>
        /// Gets or sets whether the user's login session should be remembered for automatic login on next launch.
        /// </summary>
        bool IsRememberMeEnabled { get; set; }

        /// <summary>
        /// Gets or sets the last display name used when signing in as a guest.
        /// </summary>
        string LastGuestName { get; set; }

        /// <summary>
        /// Gets whether the Steam runtime is initialized and available for Steam authentication.
        /// </summary>
        bool IsSteamAvailable { get; }

        /// <summary>
        /// Gets the platform avatar texture of the local player, or <c>null</c> if unavailable.
        /// </summary>
        Texture2D LocalAvatar { get; }

        /// <summary>
        /// Raised immediately before a logout sequence begins, allowing systems to flush pending state.
        /// </summary>
        event Action OnBeforeLogout;

        /// <summary>
        /// Raised after the logout sequence has completed across all providers.
        /// </summary>
        event Action OnLoggedOut;

        /// <summary>
        /// Attempts a silent automatic login using Epic Games Launcher exchange codes, remembered Epic credentials, or Steam.
        /// </summary>
        /// <param name="onComplete">Callback invoked with <c>(success, errorMessage)</c> when the attempt finishes.</param>
        void TryAutoLogin(Action<bool, string> onComplete);

        /// <summary>
        /// Signs in using an Epic Games account (via PersistentAuth or the Account Portal) and connects to EOS.
        /// </summary>
        /// <param name="rememberMe">Whether to persist the session for future automatic logins.</param>
        /// <param name="onComplete">Callback invoked with <c>(success, errorMessage)</c> when login finishes.</param>
        void LoginWithEpic(bool rememberMe, Action<bool, string> onComplete);

        /// <summary>
        /// Signs in using the active local Steam session ticket and connects to EOS.
        /// </summary>
        /// <param name="rememberMe">Whether to persist Steam as the preferred provider for automatic logins.</param>
        /// <param name="onComplete">Callback invoked with <c>(success, errorMessage)</c> when login finishes.</param>
        void LoginWithSteam(bool rememberMe, Action<bool, string> onComplete);

        /// <summary>
        /// Signs in as a guest using the local machine's Device ID.
        /// </summary>
        /// <param name="displayName">Display name to assign to the guest player (defaults to "Guest" if empty).</param>
        /// <param name="rememberMe">Whether to remember the guest display name and provider.</param>
        /// <param name="onComplete">Callback invoked with <c>(success, errorMessage)</c> when login finishes.</param>
        void LoginAsGuest(string displayName, bool rememberMe, Action<bool, string> onComplete);

        /// <summary>
        /// Signs out of all authentication providers, cancels active Steam tickets, and clears remembered session preferences.
        /// </summary>
        /// <param name="onComplete">Optional callback invoked with <c>(success, errorMessage)</c> once logout finishes.</param>
        void LogoutAll(Action<bool, string> onComplete = null);
    }
}
