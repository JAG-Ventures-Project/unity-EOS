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
            SenderName = string.IsNullOrWhiteSpace(senderName) ? "Player" : senderName;
            AvatarTexture = avatarTexture;
        }

        public string GetDefaultTitle()
        {
            return Type switch
            {
                FriendNotificationType.FriendRequest => "Friend Request",
                FriendNotificationType.JoinRequest => "Join Request",
                FriendNotificationType.LobbyInvite => "Game Invite",
                _ => "Notification"
            };
        }

        public string GetDefaultMessage()
        {
            return Type switch
            {
                FriendNotificationType.FriendRequest => $"{SenderName} sent you a friend request",
                FriendNotificationType.JoinRequest => $"{SenderName} wants to join your match",
                FriendNotificationType.LobbyInvite => $"{SenderName} invited you to play",
                _ => SenderName
            };
        }
    }
}
