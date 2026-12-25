using System;
using System.Collections.Generic;
#if LAZYLIST
using LazyList;
#endif
using UnityEngine;

namespace EOS.Friends
{
    // player card list controller handling item binding and single-card selection.
#if LAZYLIST
    public class FriendsListController : LazyListController<FriendsListController.SocialItem, FriendCardUI>
    {
        public enum SocialItemType
        {
            Friend = 0,
            LobbyInvite = 1
        }

        public readonly struct SocialItem
        {
            public SocialItemType Type { get; }
            public FriendModel Friend { get; }
            public LobbyInviteModel LobbyInvite { get; }

            public SocialItem(FriendModel friend)
            {
                Type = SocialItemType.Friend;
                Friend = friend;
                LobbyInvite = null;
            }

            public SocialItem(LobbyInviteModel invite)
            {
                Type = SocialItemType.LobbyInvite;
                Friend = null;
                LobbyInvite = invite;
            }
        }

        private readonly List<FriendCardUI> _views = new();
        private FriendActionExecutor _actionExecutor;
        private Action<FriendActionType, FriendModel, LobbyInviteModel> _actionHandler;
        private FriendsTabType _currentTab = FriendsTabType.Friends;
        private int _selectedModelIndex = -1;

        internal void Initialize(FriendActionExecutor actionExecutor)
        {
            _actionExecutor = actionExecutor;
            _actionHandler = HandleCardActionClicked;
        }

        public void SetFriends(IReadOnlyList<FriendModel> friends, FriendsTabType tab = FriendsTabType.Friends, bool resetScroll = true)
        {
            _currentTab = tab;
            _selectedModelIndex = -1;

            int count = friends.Count;
            var items = new List<SocialItem>(count);
            for (int i = 0; i < count; i++)
            {
                items.Add(new SocialItem(friends[i]));
            }
            SetData(items);
        }

        public void SetNotifications(IReadOnlyList<FriendModel> requests, IReadOnlyList<LobbyInviteModel> invites, bool resetScroll = true)
        {
            _currentTab = FriendsTabType.Notifications;
            _selectedModelIndex = -1;

            int reqCount = requests.Count;
            int invCount = invites.Count;
            var items = new List<SocialItem>(reqCount + invCount);

            for (int i = 0; i < reqCount; i++)
            {
                items.Add(new SocialItem(requests[i]));
            }
            for (int i = 0; i < invCount; i++)
            {
                items.Add(new SocialItem(invites[i]));
            }

            SetData(items);
        }

        public void Clear()
        {
            _selectedModelIndex = -1;
            SetData(new List<SocialItem>());
        }

        public void UpdateFriendAvatar(string platformUserId, Texture2D avatar)
        {
            if (string.IsNullOrEmpty(platformUserId)) return;

            for (int i = 0; i < _views.Count; i++)
            {
                FriendCardUI view = _views[i];
                if (view != null && view.gameObject.activeSelf && view.Model != null &&
                    string.Equals(view.Model.PlatformUserId, platformUserId, StringComparison.OrdinalIgnoreCase))
                {
                    view.UpdateAvatarDisplay(avatar);
                }
            }
        }

        public void ToggleSelection(FriendCardUI card)
        {
            _selectedModelIndex = _selectedModelIndex == card.ModelIndex ? -1 : card.ModelIndex;
            RefreshSelectionStates();
        }

        public void ClearSelection()
        {
            if (_selectedModelIndex == -1)
            {
                return;
            }
            _selectedModelIndex = -1;
            RefreshSelectionStates();
        }

        protected override void OnViewCreated(FriendCardUI view)
        {
            _views.Add(view);
            view.OnClicked += HandleCardClicked;
        }

        protected override void OnViewDestroyed(FriendCardUI view)
        {
            view.OnClicked -= HandleCardClicked;
            _views.Remove(view);
        }

        protected override void BindView(FriendCardUI view, SocialItem data)
        {
            if (data.Type == SocialItemType.Friend)
            {
                view.Bind(data.Friend, _currentTab, _actionExecutor.FriendsService, _actionHandler);
            }
            else
            {
                view.BindLobbyInvite(data.LobbyInvite, _actionExecutor.FriendsService, _actionHandler);
            }

            view.SetSelected(view.ModelIndex == _selectedModelIndex);
        }

        private void RefreshSelectionStates()
        {
            for (int i = 0; i < _views.Count; i++)
            {
                FriendCardUI view = _views[i];
                if (view.gameObject.activeSelf)
                {
                    view.SetSelected(view.ModelIndex == _selectedModelIndex);
                }
            }
        }

        private void HandleCardClicked(FriendCardUI card) => ToggleSelection(card);


        private void HandleCardActionClicked(FriendActionType action, FriendModel model, LobbyInviteModel invite)
        {
            ClearSelection();
            _actionExecutor.Execute(action, model, invite);
        }
    }
#else
    /// <summary>
    /// Stub fallback when the optional LazyList package (com.jagventures.lazylist) is not installed.
    /// </summary>
    public class FriendsListController : MonoBehaviour
    {
        private const string MissingPackageMessage =
            "[FriendsListController] The Friends UI requires the LazyList package (com.jagventures.lazylist). " +
            "Please install it via Package Manager to enable the Friends list.";

        public enum SocialItemType
        {
            Friend = 0,
            LobbyInvite = 1
        }

        public readonly struct SocialItem
        {
            public SocialItemType Type { get; }
            public FriendModel Friend { get; }
            public LobbyInviteModel LobbyInvite { get; }

            public SocialItem(FriendModel friend)
            {
                Type = SocialItemType.Friend;
                Friend = friend;
                LobbyInvite = null;
            }

            public SocialItem(LobbyInviteModel invite)
            {
                Type = SocialItemType.LobbyInvite;
                Friend = null;
                LobbyInvite = invite;
            }
        }

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (UnityEditor.EditorUtility.IsPersistent(this))
            {
                return;
            }

            Debug.LogError(MissingPackageMessage, this);
        }
#endif

        private void Awake()
        {
            Debug.LogError(MissingPackageMessage, this);
        }

        internal void Initialize(FriendActionExecutor actionExecutor) { }
        public void SetFriends(IReadOnlyList<FriendModel> friends, FriendsTabType tab = FriendsTabType.Friends, bool resetScroll = true) { }
        public void SetNotifications(IReadOnlyList<FriendModel> requests, IReadOnlyList<LobbyInviteModel> invites, bool resetScroll = true) { }
        public void Clear() { }
        public void UpdateFriendAvatar(string platformUserId, Texture2D avatar) { }
        public void ToggleSelection(FriendCardUI card) { }
        public void ClearSelection() { }
    }
#endif
}
