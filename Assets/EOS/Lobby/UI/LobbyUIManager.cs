using EOS.Notification;
using EOS.Core;
using EOS.Friends;
using EOS.Auth;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Assertions;
using UnityEngine.UI;
using Epic.OnlineServices;

namespace EOS.Lobby
{
    [DisallowMultipleComponent]
    public class LobbyUIManager : MonoBehaviour
    {
        [Header("Panels")]
        [SerializeField] private GameObject menuPanel;
        [SerializeField] private GameObject inLobbyPanel;

        [Header("Menu View Controls")]
        [SerializeField] private Button createLobbyButton;
        [SerializeField] private TMP_InputField joinCodeInputField;
        [SerializeField] private Button joinLobbyButton;
        [SerializeField] private Button reconnectButton;
        [SerializeField] private uint maxLobbyMembers = 4;
        [SerializeField] private bool allowJoinInProgress = false;
        [SerializeField] private bool useShortJoinCode = true;

        [Header("In-Lobby View Controls")]
        [SerializeField] private TextMeshProUGUI roomCodeText;
        [SerializeField] private Button copyCodeButton;
        [SerializeField] private TextMeshProUGUI memberCountText;
        [SerializeField] private Button leaveLobbyButton;
        [SerializeField] private Button startGameButton;

        [Header("Player Cards")]
        [SerializeField] private LobbyPlayerCardUI playerCardPrefab;
        [SerializeField] private Transform playerCardsParent;
        [SerializeField] private List<Sprite> playerCardImages = new();

        [Header("Navigation")]
        [SerializeField, HideInInspector] private string nextSceneName = "GameScene";

        private ILobby _lobby;
        private TextMeshProUGUI _actionButtonText;
        private readonly List<LobbyPlayerCardUI> _cardPool = new();
        private readonly Dictionary<string, LobbyPlayerCardUI> _activePlayerCards = new();

#if UNITY_EDITOR
        [SerializeField] private UnityEditor.SceneAsset nextScene;

        private void OnValidate()
        {
            nextSceneName = (nextScene != null) ? nextScene.name : "GameScene";

            if (UnityEditor.EditorUtility.IsPersistent(this))
            {
                return;
            }

            if (menuPanel == null) Debug.LogWarning("[LobbyUIManager] menuPanel is null! Please assign in inspector.", this);
            if (inLobbyPanel == null) Debug.LogWarning("[LobbyUIManager] inLobbyPanel is null! Please assign in inspector.", this);
            if (reconnectButton == null) Debug.LogWarning("[LobbyUIManager] reconnectButton is null! Please assign in inspector.", this);
            if (createLobbyButton == null) Debug.LogWarning("[LobbyUIManager] createLobbyButton is null! Please assign in inspector.", this);
            if (joinCodeInputField == null) Debug.LogWarning("[LobbyUIManager] joinCodeInputField is null! Please assign in inspector.", this);
            if (joinLobbyButton == null) Debug.LogWarning("[LobbyUIManager] joinLobbyButton is null! Please assign in inspector.", this);
            if (roomCodeText == null) Debug.LogWarning("[LobbyUIManager] roomCodeText is null! Please assign in inspector.", this);
            if (copyCodeButton == null) Debug.LogWarning("[LobbyUIManager] copyCodeButton is null! Please assign in inspector.", this);
            if (memberCountText == null) Debug.LogWarning("[LobbyUIManager] memberCountText is null! Please assign in inspector.", this);
            if (leaveLobbyButton == null) Debug.LogWarning("[LobbyUIManager] leaveLobbyButton is null! Please assign in inspector.", this);
            if (startGameButton == null) Debug.LogWarning("[LobbyUIManager] startGameButton is null! Please assign in inspector.", this);
            if (playerCardPrefab == null) Debug.LogWarning("[LobbyUIManager] playerCardPrefab is null! Please assign in inspector.", this);
            if (playerCardsParent == null) Debug.LogWarning("[LobbyUIManager] playerCardsParent is null! Please assign in inspector.", this);
            if (playerCardImages == null || playerCardImages.Count == 0) Debug.LogWarning("[LobbyUIManager] playerCardImages list is empty! Please assign at least one image.", this);
        }
#endif

        private void Awake()
        {
            _lobby = LobbyManager.Instance;
            Assert.IsNotNull(_lobby, "[LobbyUIManager] Failed to instantiate LobbyManager. Ensure EOS is initialized.");

            _actionButtonText = startGameButton.GetComponentInChildren<TextMeshProUGUI>();
            SetPanelState(isInLobby: _lobby.IsInLobby);
            SetMenuButtonsInteractable(!_lobby.IsInLobby);

            createLobbyButton.onClick.AddListener(OnCreateLobbyButtonClicked);
            joinLobbyButton.onClick.AddListener(OnJoinLobbyButtonClicked);
            if (reconnectButton != null)
            {
                reconnectButton.onClick.AddListener(OnReconnectButtonClicked);
            }
            copyCodeButton.onClick.AddListener(OnCopyCodeButtonClicked);
            leaveLobbyButton.onClick.AddListener(OnLeaveLobbyButtonClicked);
            startGameButton.onClick.AddListener(OnActionButtonClicked);

            _lobby.OnLobbyCreated += HandleOnLobbyCreated;
            _lobby.OnLobbyJoined += HandleOnLobbyJoined;
            _lobby.OnLobbyLeft += HandleOnLobbyLeft;
            _lobby.OnPlayerJoined += HandleOnPlayerJoined;
            _lobby.OnPlayerLeft += HandleOnPlayerLeft;
            _lobby.OnLobbyError += HandleOnLobbyError;
            _lobby.OnGameStarted += HandleOnGameStarted;
            _lobby.OnReadyStatusChanged += HandleOnReadyStatusChanged;
            _lobby.OnLobbyUpdated += HandleOnLobbyUpdated;
            _lobby.OnReconnectStateChanged += HandleReconnectStateChanged;
        }

        private void Start()
        {
            FriendsManager.OnInitialized -= HandleFriendsSystemInitialized;
            FriendsManager.OnInitialized += HandleFriendsSystemInitialized;

            if (IsFriendsSystemAvailable())
            {
                SubscribeFriendsEvents();
            }

            NetworkService.Current.CustomAddressDisplayNameResolver = ResolveLobbyDisplayName;
            NetworkService.Current.OnUnexpectedClientDisconnect -= HandleUnexpectedClientDisconnect;
            NetworkService.Current.OnUnexpectedClientDisconnect += HandleUnexpectedClientDisconnect;

            _lobby.MaxLobbyMembers = maxLobbyMembers;
            _lobby.AllowJoinInProgress = allowJoinInProgress;
            _lobby.UseShortJoinCode = useShortJoinCode;

            if (_lobby.IsReconnecting)
            {
                SetPanelState(isInLobby: false);
                SetMenuButtonsInteractable(false);
            }
            else if (_lobby.IsInLobby)
            {
                if (_lobby.HasGameStarted && !_lobby.IsLobbyOwner)
                {
                    SetPanelState(isInLobby: false);
                    _lobby.HandleNetworkDisconnect();
                    SetMenuButtonsInteractable(true);
                }
                else
                {
                    RestoreInLobbyUI();
                }
            }
            else
            {
                joinCodeInputField.text = string.Empty;
                SetPanelState(isInLobby: false);
                SetMenuButtonsInteractable(true);
                _lobby.CheckAndCleanOrphanLobbyOnLogin(HandleOrphanCleanupComplete);
            }
        }

        private void HandleOrphanCleanupComplete()
        {
            SetMenuButtonsInteractable(!_lobby.IsReconnecting && !_lobby.IsInLobby);
        }

        private void RestoreInLobbyUI()
        {
            roomCodeText.text = _lobby.CurrentJoinCode;
            UpdateMemberCountDisplay();
            _lobby.ResetLocalReadyStatus();

            UpdateActionButtonsDisplay();
            SetPanelState(isInLobby: true);
            SetLobbyButtonsInteractable(true);

            SyncPlayerCards();
        }

        private void OnDestroy()
        {
            FriendsManager.OnInitialized -= HandleFriendsSystemInitialized;

            if (FriendsManager.HasInstance)
            {
                FriendsManager.Instance.OnFriendsListUpdated -= HandleFriendsListUpdated;
            }

            NetworkService.Current.OnUnexpectedClientDisconnect -= HandleUnexpectedClientDisconnect;

            _lobby.OnLobbyCreated -= HandleOnLobbyCreated;
            _lobby.OnLobbyJoined -= HandleOnLobbyJoined;
            _lobby.OnLobbyLeft -= HandleOnLobbyLeft;
            _lobby.OnPlayerJoined -= HandleOnPlayerJoined;
            _lobby.OnPlayerLeft -= HandleOnPlayerLeft;
            _lobby.OnLobbyError -= HandleOnLobbyError;
            _lobby.OnGameStarted -= HandleOnGameStarted;
            _lobby.OnReadyStatusChanged -= HandleOnReadyStatusChanged;
            _lobby.OnLobbyUpdated -= HandleOnLobbyUpdated;
            _lobby.OnReconnectStateChanged -= HandleReconnectStateChanged;

            for (int i = 0; i < _cardPool.Count; i++)
            {
                _cardPool[i].OnKickClicked -= HandleOnKickPlayerClicked;
                _cardPool[i].OnAddFriendClicked -= HandleOnAddFriendClicked;
            }
        }

        private void OnCreateLobbyButtonClicked()
        {
            SetMenuButtonsInteractable(false);
            _lobby.MaxLobbyMembers = maxLobbyMembers;
            _lobby.AllowJoinInProgress = allowJoinInProgress;
            _lobby.UseShortJoinCode = useShortJoinCode;
            _lobby.CreateLobby(maxLobbyMembers);
        }

        private void OnReconnectButtonClicked()
        {
            if (!_lobby.HasReconnectSession)
            {
                NotificationManager.Show("No previous session to reconnect to.", NotificationType.Warning);
                UpdateReconnectButtonState(true);
                return;
            }

            SetMenuButtonsInteractable(false);
            _lobby.TryReconnectToLastSession();
        }

        private void OnJoinLobbyButtonClicked()
        {
            string code = joinCodeInputField.text;
            if (string.IsNullOrWhiteSpace(code))
            {
                NotificationManager.Show("Please enter a valid room code.", NotificationType.Warning);
                return;
            }
            SetMenuButtonsInteractable(false);
            _lobby.JoinLobbyByCode(code);
        }

        private void OnCopyCodeButtonClicked()
        {
            if (string.IsNullOrEmpty(_lobby.CurrentJoinCode)) return;
            GUIUtility.systemCopyBuffer = _lobby.CurrentJoinCode;
        }

        private void OnLeaveLobbyButtonClicked()
        {
            SetLobbyButtonsInteractable(false);
            _lobby.LeaveLobby();
        }

        private void OnActionButtonClicked()
        {
            if (_lobby.IsLobbyOwner)
            {
                OnStartGameButtonClicked();
            }
            else
            {
                OnToggleReadyButtonClicked();
            }
        }

        private void OnToggleReadyButtonClicked()
        {
            startGameButton.interactable = false;
            _lobby.ToggleReadyStatus(HandleSetReadyStatusCallback);
        }

        private void HandleSetReadyStatusCallback(bool success, string error)
        {
            startGameButton.interactable = true;
            if (!success)
            {
                NotificationManager.Show($"Failed to update ready: {error}", NotificationType.Error);
                return;
            }

            UpdateActionButtonsDisplay();

            if (_activePlayerCards.TryGetValue(_lobby.LocalProductUserId.ToString(), out LobbyPlayerCardUI card))
            {
                card.SetReady(_lobby.IsLocalReady);
            }
        }

        private void OnStartGameButtonClicked()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][LobbyUIManager] OnStartGameButtonClicked | nextScene='{nextSceneName}', LobbyId={_lobby.CurrentLobbyId}, MemberCount={_lobby.CurrentMemberCount}, IsServerActive={NetworkService.Current.IsServerActive}, IsClientActive={NetworkService.Current.IsClientActive}");
            SetLobbyButtonsInteractable(false);

            NetworkService.Current.StartHost(nextSceneName);

            // Signal other players via EOS Lobby that match has started
            _lobby.StartGame(HandleStartGameCallback);
        }

        private void HandleStartGameCallback(bool success, string error)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][LobbyUIManager] HandleStartGameCallback | success={success}, error='{error}'");
            if (!success)
            {
                NetworkService.Current.StopNetwork();
                UpdateActionButtonsDisplay();
                NotificationManager.Show($"Failed to start match: {error}", NotificationType.Error);
            }
        }

        private void HandleOnGameStarted(string hostAddress)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][LobbyUIManager] HandleOnGameStarted | host='{hostAddress}', IsClientActive={NetworkService.Current.IsClientActive}, IsClientConnected={NetworkService.Current.IsClientConnected}, IsServerActive={NetworkService.Current.IsServerActive}, IsInLobby={_lobby.IsInLobby}, HasGameStarted={_lobby.HasGameStarted}");

            if (NetworkService.Current.IsClientConnected)
            {
                return;
            }

            if (string.IsNullOrEmpty(hostAddress))
            {
                Debug.LogError("[LobbyUIManager] Cannot join started match: host address is empty.");
                RestoreInLobbyUI();
                NotificationManager.Show("Failed to start match: host address unavailable.", NotificationType.Error);
                return;
            }

            SetLobbyButtonsInteractable(false);

            NotificationManager.Show("Match is starting...", NotificationType.Normal);
            NetworkService.Current.StartClient(hostAddress);
        }

        private void HandleOnLobbyCreated(string shortCode)
        {
            roomCodeText.text = shortCode;
            UpdateMemberCountDisplay();
            UpdateActionButtonsDisplay();
            SetPanelState(isInLobby: true);
            DeactivateAllCards();
            AddPlayerCard(_lobby.LocalProductUserId);
        }

        private void HandleOnLobbyJoined(string hostAddress)
        {
            if (_lobby.IsReconnecting)
            {
                return;
            }

            roomCodeText.text = _lobby.CurrentJoinCode;
            UpdateMemberCountDisplay();
            UpdateActionButtonsDisplay();
            SetPanelState(isInLobby: true);
            SyncPlayerCards();
        }

        private void UpdateActionButtonsDisplay()
        {
            if (_lobby.IsLobbyOwner)
            {
                _actionButtonText.text = "Start";
                startGameButton.gameObject.SetActive(true);
                startGameButton.interactable = _lobby.AreAllJoinersReady;
                leaveLobbyButton.interactable = true;
            }
            else
            {
                _actionButtonText.text = _lobby.IsLocalReady ? "Unready" : "Ready";
                startGameButton.gameObject.SetActive(true);
                startGameButton.interactable = true;
                leaveLobbyButton.interactable = !_lobby.IsLocalReady;
            }
        }

        private void HandleOnReadyStatusChanged(bool allReady)
        {
            if (_lobby.IsLobbyOwner)
            {
                startGameButton.interactable = allReady;
            }
        }

        private void HandleOnLobbyLeft()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][LobbyUIManager] HandleOnLobbyLeft -> calling StopNetwork()");
            DeactivateAllCards();
            SetPanelState(isInLobby: false);
            SetMenuButtonsInteractable(true);
            leaveLobbyButton.interactable = true;
            joinCodeInputField.text = string.Empty;
            NetworkService.Current.StopNetwork();
        }

        private void HandleOnPlayerJoined(ProductUserId userId)
        {
            UpdateMemberCountDisplay();
            AddPlayerCard(userId);
            NotificationManager.Show("A player joined the room.", NotificationType.Normal);
        }

        private void HandleOnPlayerLeft(ProductUserId userId)
        {
            UpdateMemberCountDisplay();
            RemovePlayerCard(userId);
            NotificationManager.Show("A player left the room.", NotificationType.Normal);
        }

        private void HandleOnLobbyError(string errorMessage)
        {
            SetMenuButtonsInteractable(true);
            leaveLobbyButton.interactable = true;
            Debug.LogError($"[LobbyUIManager] {errorMessage}");
            NotificationManager.Show(errorMessage, NotificationType.Error);
        }

        private void HandleUnexpectedClientDisconnect()
        {
            global::EOS.Core.EOSSDKManager.LogConnectionWarning($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][LobbyUIManager] HandleUnexpectedClientDisconnect | IsReconnecting={_lobby.IsReconnecting}, IsInLobby={_lobby.IsInLobby}, HasGameStarted={_lobby.HasGameStarted}");

            if (_lobby.IsReconnecting)
            {
                return;
            }

            if (_lobby.IsInLobby && !_lobby.HasGameStarted)
            {
                RestoreInLobbyUI();
            }
            else if (!_lobby.IsInLobby)
            {
                SetPanelState(isInLobby: false);
                SetMenuButtonsInteractable(true);
            }

            NotificationManager.Show("Disconnected from server.", NotificationType.Warning);
        }

        private void HandleReconnectStateChanged(bool isReconnecting, string message)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][LobbyUIManager] HandleReconnectStateChanged | isReconnecting={isReconnecting}, msg='{message}', IsInLobby={_lobby.IsInLobby}, HasGameStarted={_lobby.HasGameStarted}, IsClientActive={NetworkService.Current.IsClientActive}, IsClientConnected={NetworkService.Current.IsClientConnected}");

            if (isReconnecting)
            {
                SetPanelState(isInLobby: false);
                SetMenuButtonsInteractable(false);
                if (!string.IsNullOrEmpty(message))
                {
                    NotificationManager.Show(message, NotificationType.Warning);
                }
                return;
            }

            if (_lobby.IsInLobby && !_lobby.HasGameStarted)
            {
                RestoreInLobbyUI();
            }
            else if (!_lobby.IsInLobby)
            {
                SetPanelState(isInLobby: false);
                SetMenuButtonsInteractable(true);
            }
            else if (!NetworkService.Current.IsClientConnected && !NetworkService.Current.IsClientActive)
            {
                SetPanelState(isInLobby: false);
                SetMenuButtonsInteractable(true);
            }

            if (!string.IsNullOrEmpty(message))
            {
                NotificationManager.Show(message, NotificationType.Normal);
            }
        }

        private void SetPanelState(bool isInLobby)
        {
            menuPanel.SetActive(!isInLobby);
            inLobbyPanel.SetActive(isInLobby);
        }

        private void SetMenuButtonsInteractable(bool interactable)
        {
            createLobbyButton.interactable = interactable;
            joinLobbyButton.interactable = interactable;
            joinCodeInputField.interactable = interactable;
            UpdateReconnectButtonState(interactable);
        }

        private void UpdateReconnectButtonState(bool menuInteractable)
        {
            if (reconnectButton == null) return;
            bool hasSession = _lobby != null && _lobby.HasReconnectSession;
            bool wasVisible = reconnectButton.gameObject.activeSelf;
            reconnectButton.gameObject.SetActive(hasSession);
            reconnectButton.interactable = menuInteractable && hasSession;

            if (hasSession && !wasVisible)
            {
                Debug.Log($"[LobbyUIManager] Reconnect button shown for LobbyId='{_lobby.ReconnectLobbyId}'");
            }
        }

        private void SetLobbyButtonsInteractable(bool interactable)
        {
            leaveLobbyButton.interactable = interactable;
            startGameButton.interactable = interactable;
        }

        private void UpdateMemberCountDisplay()
        {
            memberCountText.SetText("{0} / {1}", _lobby.CurrentMemberCount, _lobby.CurrentMaxMembers);
        }

        #region Player Cards Management

        private void HandleOnLobbyUpdated()
        {
            foreach (var card in _activePlayerCards.Values)
            {
                card.UpdatePlayerName(_lobby.GetMemberDisplayName(card.UserId));
                card.SetReady(_lobby.IsMemberReady(card.UserId));
                bool canKick = _lobby.IsLobbyOwner && (card.UserId != _lobby.LocalProductUserId);
                card.SetKickButtonActive(canKick);
                card.SetAddFriendButtonActive(CanAddFriend(card.UserId));
            }
        }

        private LobbyPlayerCardUI GetCardFromPool()
        {
            for (int i = 0; i < _cardPool.Count; i++)
            {
                if (!_cardPool[i].gameObject.activeSelf)
                    return _cardPool[i];
            }

            LobbyPlayerCardUI newCard = Instantiate(playerCardPrefab, playerCardsParent);
            newCard.OnKickClicked += HandleOnKickPlayerClicked;
            newCard.OnAddFriendClicked += HandleOnAddFriendClicked;
            _cardPool.Add(newCard);
            return newCard;
        }

        private void AddPlayerCard(ProductUserId userId)
        {
            if (userId == null) return;
            string key = userId.ToString();
            if (_activePlayerCards.ContainsKey(key)) return;

            LobbyPlayerCardUI card = GetCardFromPool();
            card.transform.SetAsLastSibling();

            string playerName = (userId == _lobby.LocalProductUserId)
                ? EOSSDKManager.LocalDisplayName
                : _lobby.GetMemberDisplayName(userId);

            bool canKick = _lobby.IsLobbyOwner && (userId != _lobby.LocalProductUserId);
            bool canAddFriend = CanAddFriend(userId);
            card.SetData(userId, playerName, GetRandomAvatar(), _lobby.IsMemberReady(userId), canKick, canAddFriend);
            card.gameObject.SetActive(true);
            _activePlayerCards[key] = card;
        }

        private static bool IsFriendsSystemAvailable()
        {
            return FriendsManager.HasInstance && FriendsManager.Instance.IsInitialized;
        }

        private void SubscribeFriendsEvents()
        {
            FriendsManager.Instance.OnFriendsListUpdated -= HandleFriendsListUpdated;
            FriendsManager.Instance.OnFriendsListUpdated += HandleFriendsListUpdated;
        }

        private void HandleFriendsSystemInitialized()
        {
            SubscribeFriendsEvents();
            UpdateAllCardsAddFriendStatus();
        }

        private bool CanAddFriend(ProductUserId userId)
        {
            if (userId == null || userId == _lobby.LocalProductUserId) return false;
            if (!IsFriendsSystemAvailable()) return false;

            string displayName = _lobby.GetMemberDisplayName(userId);
            FriendRelationStatus status = FriendsManager.Instance.GetRelationship(userId.ToString(), displayName);
            return status == FriendRelationStatus.None;
        }

        private void HandleOnAddFriendClicked(ProductUserId targetUserId)
        {
            Assert.IsNotNull(targetUserId, "[LobbyUIManager] targetUserId must not be null.");
            if (!CanAddFriend(targetUserId)) return;

            string targetPuid = targetUserId.ToString();
            string displayName = _lobby.GetMemberDisplayName(targetUserId);

            FriendsManager.Instance.SendFriendRequest(targetPuid, displayName, LoginProvider.None, HandleAddFriendCompleted);
        }

        private void HandleAddFriendCompleted(bool success, string message)
        {
            if (success)
            {
                NotificationManager.Show(message ?? "Friend request sent!", NotificationType.Normal);
                UpdateAllCardsAddFriendStatus();
            }
            else if (!string.IsNullOrEmpty(message))
            {
                NotificationManager.Show(message, NotificationType.Error);
            }
        }

        private void HandleFriendsListUpdated()
        {
            UpdateAllCardsAddFriendStatus();
        }

        private void UpdateAllCardsAddFriendStatus()
        {
            foreach (var card in _activePlayerCards.Values)
            {
                card.SetAddFriendButtonActive(CanAddFriend(card.UserId));
            }
        }

        private void HandleOnKickPlayerClicked(ProductUserId targetUserId)
        {
            Assert.IsNotNull(targetUserId, "[LobbyUIManager] targetUserId must not be null.");
            if (!_lobby.IsLobbyOwner) return;

            _lobby.KickMember(targetUserId, HandleKickMemberCompleted);
        }

        private void HandleKickMemberCompleted(bool success, string error)
        {
            if (!success && !string.IsNullOrEmpty(error))
            {
                NotificationManager.Show($"Failed to kick player: {error}", NotificationType.Error);
            }
        }

        private void RemovePlayerCard(ProductUserId userId)
        {
            string key = userId.ToString();
            if (_activePlayerCards.TryGetValue(key, out LobbyPlayerCardUI card))
            {
                card.gameObject.SetActive(false);
                _activePlayerCards.Remove(key);
            }
        }

        private void DeactivateAllCards()
        {
            for (int i = 0; i < _cardPool.Count; i++)
            {
                _cardPool[i].gameObject.SetActive(false);
            }
            _activePlayerCards.Clear();
        }

        private void SyncPlayerCards()
        {
            DeactivateAllCards();
            var memberIds = _lobby.GetCurrentMemberUserIds();
            for (int i = 0; i < memberIds.Count; i++)
            {
                AddPlayerCard(memberIds[i]);
            }
        }

        private Sprite GetRandomAvatar()
        {
            return playerCardImages[UnityEngine.Random.Range(0, playerCardImages.Count)];
        }

        private static string ResolveLobbyDisplayName(string address)
        {
            return LobbyManager.Instance?.ResolveDisplayName(address);
        }

        #endregion
    }
}