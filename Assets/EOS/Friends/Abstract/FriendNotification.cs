using EOS.Core;
using UnityEngine;

namespace EOS.Friends
{
    public enum FriendNotificationType
    {
        FriendRequest = 0,
        JoinRequest = 1,
        LobbyInvite = 2
    }

    /// <summary>
    /// Unified payload raised by IFriendsService.OnNotificationReceived for any incoming
    /// friend request, join request, or lobby/direct-P2P game invite.
    /// </summary>
    public readonly struct FriendNotification
    {
        public FriendNotificationType Type { get; }
        public string SenderName { get; }
        public Texture2D AvatarTexture { get; }

        public FriendNotification(FriendNotificationType type, string senderName, Texture2D avatarTexture = null)
        {
            Type = type;
            SenderName = string.IsNullOrWhiteSpace(senderName) ? EOSLocalization.Get(EOSLocKeys.PlayerFallbackName) : senderName;
            AvatarTexture = avatarTexture;
        }

        public string GetDefaultTitle()
        {
            return Type switch
            {
                FriendNotificationType.FriendRequest => EOSLocalization.Get(EOSLocKeys.NotifTitleFriendRequest),
                FriendNotificationType.JoinRequest => EOSLocalization.Get(EOSLocKeys.NotifTitleJoinRequest),
                FriendNotificationType.LobbyInvite => EOSLocalization.Get(EOSLocKeys.NotifTitleGameInvite),
                _ => EOSLocalization.Get(EOSLocKeys.NotifTitleDefault)
            };
        }

        public string GetDefaultMessage()
        {
            return Type switch
            {
                FriendNotificationType.FriendRequest => EOSLocalization.Format(EOSLocKeys.NotifMsgFriendRequest, SenderName),
                FriendNotificationType.JoinRequest => EOSLocalization.Format(EOSLocKeys.NotifMsgJoinRequest, SenderName),
                FriendNotificationType.LobbyInvite => EOSLocalization.Format(EOSLocKeys.NotifMsgGameInvite, SenderName),
                _ => SenderName
            };
        }
    }
}
