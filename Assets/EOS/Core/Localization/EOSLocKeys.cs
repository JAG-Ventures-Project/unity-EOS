namespace EOS.Core
{
    /// <summary>
    /// Centralized localization keys for EOS package messages, notifications, and UI text.
    /// Add these keys to your Unity Localization String Table (default table name: "EOS")
    /// to translate the package into additional languages.
    /// </summary>
    public static class EOSLocKeys
    {
        // Friends & Invites
        public const string FriendParamNull = "eos.friends.param_null";
        public const string AlreadyInSameLobbyOrGame = "eos.friends.already_in_same_session";
        public const string FriendNotLoggedIn = "eos.friends.not_logged_in";
        public const string FriendNoCrossPlayId = "eos.friends.no_crossplay_id";
        public const string CannotInviteBlocked = "eos.friends.cannot_invite_blocked";
        public const string TargetPlayerInvalid = "eos.friends.target_invalid";
        public const string GameInviteSent = "eos.friends.game_invite_sent";
        public const string SteamInviteSent = "eos.friends.steam_invite_sent";
        public const string SteamInviteFailed = "eos.friends.steam_invite_failed";
        public const string MustBeInLobbyForSteamInvite = "eos.friends.must_be_in_lobby_steam_invite";
        public const string LobbyJoinCodeUnavailable = "eos.friends.lobby_join_code_unavailable";
        public const string JoinRequestSent = "eos.friends.join_request_sent";
        public const string JoinRequestAccepted = "eos.friends.join_request_accepted";
        public const string JoinRequestDeclined = "eos.friends.join_request_declined";
        public const string JoinRequestAcceptedNotification = "eos.friends.join_request_accepted_notif";
        public const string JoinRequestDeclinedNotification = "eos.friends.join_request_declined_notif";
        public const string GameInviteAcceptedNotification = "eos.friends.game_invite_accepted_notif";
        public const string GameInviteDeclinedNotification = "eos.friends.game_invite_declined_notif";
        public const string JoiningLobbyFromSteamInvite = "eos.friends.joining_lobby_steam_invite";
        public const string JoinedLobbyFromSteamInvite = "eos.friends.joined_lobby_steam_invite";
        public const string JoiningGameFromSteamInvite = "eos.friends.joining_game_steam_invite";
        public const string FailedToJoinLobby = "eos.friends.failed_to_join_lobby";
        public const string FailedToJoinLobbyWithReason = "eos.friends.failed_to_join_lobby_reason";
        public const string LobbySystemUnavailable = "eos.friends.lobby_system_unavailable";

        // Network / Host
        public const string FailedToStartHost = "eos.network.failed_to_start_host";
        public const string LocalPuidUnavailable = "eos.network.local_puid_unavailable";
        public const string HostAddressUnavailable = "eos.network.host_address_unavailable";

        // Relationships
        public const string AlreadyFriends = "eos.friends.already_friends";
        public const string CannotSearchSelf = "eos.friends.cannot_search_self";
        public const string SearchQueryEmpty = "eos.friends.search_query_empty";
        public const string PlayerNotFound = "eos.friends.player_not_found";

        // Friends Overlay UI
        public const string PlayerFallbackName = "eos.ui.player_fallback";
        public const string InvitePlayTogether = "eos.ui.invite_play_together";
        public const string StatusWantsToJoin = "eos.ui.status_wants_to_join";
        public const string StatusBlocked = "eos.ui.status_blocked";
        public const string StatusFriendRequest = "eos.ui.status_friend_request";
        public const string StatusRequestSent = "eos.ui.status_request_sent";
        public const string StatusNotInFriends = "eos.ui.status_not_in_friends";
        public const string StatusOnline = "eos.ui.status_online";
        public const string StatusInGame = "eos.ui.status_in_game";
        public const string StatusInLobby = "eos.ui.status_in_lobby";
        public const string StatusInMatch = "eos.ui.status_in_match";
        public const string StatusOffline = "eos.ui.status_offline";
        public const string Copied = "eos.ui.copied";
        public const string TabFriends = "eos.ui.tab_friends";
        public const string TabNotifications = "eos.ui.tab_notifications";
        public const string TabAddFriend = "eos.ui.tab_add_friend";
        public const string TabBlocked = "eos.ui.tab_blocked";
        public const string FilterPlatform = "eos.ui.filter_platform";
        public const string FilterCrossPlay = "eos.ui.filter_crossplay";

        // Toast Notifications
        public const string NotifTitleFriendRequest = "eos.notif.title_friend_request";
        public const string NotifTitleJoinRequest = "eos.notif.title_join_request";
        public const string NotifTitleGameInvite = "eos.notif.title_game_invite";
        public const string NotifTitleDefault = "eos.notif.title_default";
        public const string NotifMsgFriendRequest = "eos.notif.msg_friend_request";
        public const string NotifMsgJoinRequest = "eos.notif.msg_join_request";
        public const string NotifMsgGameInvite = "eos.notif.msg_game_invite";
    }
}
