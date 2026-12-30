using System;
using System.Collections.Generic;

namespace EOS.Core
{
    /// <summary>
    /// Built-in English localization fallback used when Unity Localization is not installed
    /// or when a specific key is missing from the active localization table.
    /// </summary>
    public class DefaultEnglishLocalizationService : IEOSLocalizationService
    {
        private static readonly Dictionary<string, string> EnglishStrings = new(StringComparer.Ordinal)
        {
            [EOSLocKeys.FriendParamNull] = "Friend parameter cannot be null.",
            [EOSLocKeys.AlreadyInSameLobbyOrGame] = "Already in the same lobby or game.",
            [EOSLocKeys.FriendNotLoggedIn] = "This friend has not logged into the game yet.",
            [EOSLocKeys.FriendNoCrossPlayId] = "This friend does not have an active cross-play ID to invite.",
            [EOSLocKeys.CannotInviteBlocked] = "Cannot invite a blocked player.",
            [EOSLocKeys.TargetPlayerInvalid] = "Target player ID is invalid.",
            [EOSLocKeys.GameInviteSent] = "Game invite sent!",
            [EOSLocKeys.SteamInviteSent] = "Steam game invite sent!",
            [EOSLocKeys.SteamInviteFailed] = "Failed to send Steam game invite.",
            [EOSLocKeys.MustBeInLobbyForSteamInvite] = "You must be in a lobby to send a Steam invite.",
            [EOSLocKeys.LobbyJoinCodeUnavailable] = "Lobby join code is unavailable.",
            [EOSLocKeys.JoinRequestSent] = "Join request sent!",
            [EOSLocKeys.JoinRequestAccepted] = "Join request accepted!",
            [EOSLocKeys.JoinRequestDeclined] = "Join request declined.",
            [EOSLocKeys.JoinRequestAcceptedNotification] = "{0} accepted your join request! Joining...",
            [EOSLocKeys.JoinRequestDeclinedNotification] = "{0} declined your join request.",
            [EOSLocKeys.GameInviteAcceptedNotification] = "{0} accepted your game invite and is joining!",
            [EOSLocKeys.GameInviteDeclinedNotification] = "{0} declined your game invite.",
            [EOSLocKeys.JoiningLobbyFromSteamInvite] = "Joining lobby from Steam invite...",
            [EOSLocKeys.JoinedLobbyFromSteamInvite] = "Joined lobby from Steam invite!",
            [EOSLocKeys.JoiningGameFromSteamInvite] = "Joining game from Steam invite...",
            [EOSLocKeys.FailedToJoinLobby] = "Failed to join lobby from Steam invite.",
            [EOSLocKeys.FailedToJoinLobbyWithReason] = "Failed to join lobby: {0}",
            [EOSLocKeys.LobbySystemUnavailable] = "Failed to join Steam invite: Lobby system is unavailable.",

            [EOSLocKeys.FailedToStartHost] = "Failed to start host session.",
            [EOSLocKeys.LocalPuidUnavailable] = "Local user ProductUserId is unavailable.",
            [EOSLocKeys.HostAddressUnavailable] = "Host address is unavailable.",

            [EOSLocKeys.AlreadyFriends] = "Player is already in your friends list.",
            [EOSLocKeys.CannotSearchSelf] = "You cannot search or add yourself.",
            [EOSLocKeys.SearchQueryEmpty] = "Search query cannot be empty.",
            [EOSLocKeys.PlayerNotFound] = "Player not found.",

            [EOSLocKeys.PlayerFallbackName] = "Player",
            [EOSLocKeys.InvitePlayTogether] = "Let's Play Together!",
            [EOSLocKeys.StatusWantsToJoin] = "Wants to join match",
            [EOSLocKeys.StatusBlocked] = "Blocked",
            [EOSLocKeys.StatusFriendRequest] = "Friend Request",
            [EOSLocKeys.StatusRequestSent] = "Request Sent",
            [EOSLocKeys.StatusNotInFriends] = "Not in friends",
            [EOSLocKeys.StatusOnline] = "Online",
            [EOSLocKeys.StatusInGame] = "In Game",
            [EOSLocKeys.StatusInLobby] = "In Lobby",
            [EOSLocKeys.StatusInMatch] = "In Match",
            [EOSLocKeys.StatusOffline] = "Offline",
            [EOSLocKeys.Copied] = "Copied!",
            [EOSLocKeys.TabFriends] = "FRIENDS",
            [EOSLocKeys.TabNotifications] = "NOTIFICATIONS",
            [EOSLocKeys.TabAddFriend] = "ADD FRIEND",
            [EOSLocKeys.TabBlocked] = "BLOCKED",
            [EOSLocKeys.FilterPlatform] = "PLATFORM",
            [EOSLocKeys.FilterCrossPlay] = "CROSS-PLAY",

            [EOSLocKeys.NotifTitleFriendRequest] = "Friend Request",
            [EOSLocKeys.NotifTitleJoinRequest] = "Join Request",
            [EOSLocKeys.NotifTitleGameInvite] = "Game Invite",
            [EOSLocKeys.NotifTitleDefault] = "Notification",
            [EOSLocKeys.NotifMsgFriendRequest] = "{0} sent you a friend request",
            [EOSLocKeys.NotifMsgJoinRequest] = "{0} wants to join your match",
            [EOSLocKeys.NotifMsgGameInvite] = "{0} invited you to play"
        };

        public event Action OnLanguageChanged
        {
            add { }
            remove { }
        }

        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;
            return EnglishStrings.TryGetValue(key, out string value) ? value : key;
        }

        public string Format(string key, params object[] args)
        {
            string template = Get(key);
            if (args == null || args.Length == 0) return template;

            try
            {
                return string.Format(template, args);
            }
            catch (FormatException)
            {
                return template;
            }
        }
    }
}
