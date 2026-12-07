using System;
using System.Collections;
using System.Collections.Generic;
using EOS.Auth;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace EOS.Friends
{
    /// <summary>
    /// Slide-up toast button controller that listens to IFriendsService.OnNotificationReceived,
    /// queues incoming friend notifications, animates the toast up/down via coroutine,
    /// and optionally opens the Friends Overlay Notifications tab when clicked.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    public class FriendNotificationToastUI : MonoBehaviour
    {
        [Header("UI Bindings")]
        [SerializeField] private Button toastButton;
        [SerializeField] private Image userAvatar;
        [SerializeField] private TMP_Text titleText;
        [SerializeField] private TMP_Text messageText;
        [SerializeField] private CanvasGroup canvasGroup;

        [Header("Animation")]
        [SerializeField] private float slideDuration = 0.25f;
        [SerializeField] private float displayDuration = 4f;

        [Header("Behavior")]
        [SerializeField] private bool openNotificationsTabOnClick = true;

        private readonly Queue<FriendNotification> _pendingQueue = new();
        private IFriendsService _subscribedService;
        private Coroutine _toastCoroutine;
        private RectTransform _rectTransform;
        private Vector2 _lastRectSize;
        private bool _isHandlingDimensionChange;
        private float _shownAnchoredY;
        private float _hiddenAnchoredY;
        private bool _dismissRequested;
        private Sprite _createdAvatarSprite;
        private Texture2D _boundAvatarTexture;
        private bool _hasAvatarBound;

        public FriendNotification CurrentNotification { get; private set; }
        public bool IsShowing { get; private set; }

        public event Action<FriendNotification> OnToastClicked;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (UnityEditor.EditorUtility.IsPersistent(this))
            {
                return;
            }

            UnityEditor.EditorUtility.SetDirty(this);

            TryGetComponent(out toastButton);

            if (toastButton == null) Debug.LogWarning("[FriendNotificationToastUI] toastButton is not assigned.", this);
            if (userAvatar == null) Debug.LogWarning("[FriendNotificationToastUI] userAvatar is not assigned.", this);
            if (messageText == null) Debug.LogWarning("[FriendNotificationToastUI] messageText is not assigned.", this);
        }
#endif

        private void Awake()
        {
            toastButton.onClick.AddListener(HandleToastClicked);

            Canvas.ForceUpdateCanvases();
            _rectTransform = (RectTransform)transform;
            _lastRectSize = _rectTransform.rect.size;
            _shownAnchoredY = _rectTransform.anchoredPosition.y;
            _hiddenAnchoredY = ComputeHiddenPositionY();
            ApplyHiddenState();
        }

        private void OnRectTransformDimensionsChange()
        {
            RefreshAnchorsOnDimensionsChange();
        }

        private void RefreshAnchorsOnDimensionsChange()
        {
            if (_rectTransform == null || _isHandlingDimensionChange || !gameObject.activeInHierarchy)
            {
                return;
            }

            Vector2 currentSize = _rectTransform.rect.size;
            if (currentSize == _lastRectSize)
            {
                return;
            }

            _isHandlingDimensionChange = true;
            try
            {
                Canvas.ForceUpdateCanvases();
                _hiddenAnchoredY = ComputeHiddenPositionY();

                if (_toastCoroutine == null)
                {
                    float targetY = IsShowing ? _shownAnchoredY : _hiddenAnchoredY;
                    _rectTransform.anchoredPosition = new Vector2(_rectTransform.anchoredPosition.x, targetY);
                }

                _lastRectSize = _rectTransform.rect.size;
            }
            finally
            {
                _isHandlingDimensionChange = false;
            }
        }

        private void OnEnable()
        {
            FriendsManager.OnInitialized += HandleFriendsInitialized;
            LogoutManager.OnLogoutInitiated += HandleLoggedOut;
            SessionAuthCoordinator.OnLoggedOut += HandleLoggedOut;
            SubscribeFriendsService(FriendsManager.Instance);
        }

        private void OnDisable()
        {
            FriendsManager.OnInitialized -= HandleFriendsInitialized;
            LogoutManager.OnLogoutInitiated -= HandleLoggedOut;
            SessionAuthCoordinator.OnLoggedOut -= HandleLoggedOut;

            UnsubscribeFriendsService();
            StopToastImmediately();
        }

        private void OnDestroy()
        {
            toastButton.onClick.RemoveListener(HandleToastClicked);
            DestroyAvatarSprite();
        }

        public void EnqueueNotification(FriendNotification notification)
        {
            _pendingQueue.Enqueue(notification);

            if (_toastCoroutine == null)
            {
                _toastCoroutine = StartCoroutine(ProcessQueueRoutine());
            }
        }

        public void DismissCurrent()
        {
            if (IsShowing)
            {
                _dismissRequested = true;
            }
        }

        private void HandleFriendsInitialized()
        {
            SubscribeFriendsService(FriendsManager.Instance);
        }

        private void SubscribeFriendsService(IFriendsService service)
        {
            if (_subscribedService == service) return;

            _subscribedService = service;
            _subscribedService.OnNotificationReceived += HandleNotificationReceived;
        }

        private void UnsubscribeFriendsService()
        {
            if (_subscribedService == null) return;

            _subscribedService.OnNotificationReceived -= HandleNotificationReceived;
            _subscribedService = null;
        }

        private void HandleNotificationReceived(FriendNotification notification)
        {
            EnqueueNotification(notification);
        }

        private void HandleToastClicked()
        {
            if (!IsShowing) return;

            FriendNotification clicked = CurrentNotification;
            _pendingQueue.Clear();
            _dismissRequested = true;

            OnToastClicked?.Invoke(clicked);

            if (openNotificationsTabOnClick && FriendsOverlayManager.Instance != null)
            {
                FriendsOverlayManager.Instance.SelectTab(FriendsTabType.Notifications);
                FriendsOverlayManager.Instance.OpenOverlay();
            }
        }

        private void HandleLoggedOut()
        {
            _pendingQueue.Clear();
            StopToastImmediately();
            UnsubscribeFriendsService();
        }

        private IEnumerator ProcessQueueRoutine()
        {
            while (_pendingQueue.Count > 0)
            {
                CurrentNotification = _pendingQueue.Dequeue();
                _dismissRequested = false;
                IsShowing = true;

                BindNotification(CurrentNotification);
                Canvas.ForceUpdateCanvases();
                _hiddenAnchoredY = ComputeHiddenPositionY();
                SetInteractable(true);

                // Slide up into view
                yield return SlideRoutine(true);

                // Hold until displayDuration elapses or user clicks/dismisses
                float holdElapsed = 0f;
                float holdDuration = Mathf.Max(0f, displayDuration);
                while (holdElapsed < holdDuration && !_dismissRequested)
                {
                    holdElapsed += Time.unscaledDeltaTime;
                    yield return null;
                }

                // Slide back down
                SetInteractable(false);
                yield return SlideRoutine(false);

                IsShowing = false;
            }

            ApplyHiddenState();
            _toastCoroutine = null;
        }

        private IEnumerator SlideRoutine(bool showing)
        {
            float startY = _rectTransform.anchoredPosition.y;
            float startAlpha = canvasGroup.alpha;
            float targetAlpha = showing ? 1f : 0f;
            float duration = Mathf.Max(0.01f, slideDuration);
            float elapsed = 0f;

            while (elapsed < duration)
            {
                elapsed += Time.unscaledDeltaTime;
                float t = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(elapsed / duration));
                float targetY = showing ? _shownAnchoredY : _hiddenAnchoredY;
                _rectTransform.anchoredPosition = new Vector2(_rectTransform.anchoredPosition.x, Mathf.Lerp(startY, targetY, t));
                canvasGroup.alpha = Mathf.Lerp(startAlpha, targetAlpha, t);
                yield return null;
            }

            float finalY = showing ? _shownAnchoredY : _hiddenAnchoredY;
            _rectTransform.anchoredPosition = new Vector2(_rectTransform.anchoredPosition.x, finalY);
            canvasGroup.alpha = targetAlpha;
        }

        private void BindNotification(FriendNotification notification)
        {
            titleText.text = notification.GetDefaultTitle();
            messageText.text = notification.GetDefaultMessage();
            UpdateAvatarDisplay(notification.AvatarTexture);
        }

        private void UpdateAvatarDisplay(Texture2D texture)
        {
            if (_hasAvatarBound && _boundAvatarTexture == texture)
            {
                return;
            }

            DestroyAvatarSprite();
            _hasAvatarBound = true;
            _boundAvatarTexture = texture;

            if (texture != null)
            {
                _createdAvatarSprite = Sprite.Create(
                    texture,
                    new Rect(0, 0, texture.width, texture.height),
                    new Vector2(0.5f, 0.5f));
                userAvatar.sprite = _createdAvatarSprite;
                userAvatar.color = Color.white;
            }
            else
            {
                userAvatar.sprite = null;
                userAvatar.color = new Color(0.1843f, 0.1843f, 0.2039f, 1f);
            }
        }

        private void DestroyAvatarSprite()
        {
            if (_createdAvatarSprite != null)
            {
                Destroy(_createdAvatarSprite);
                _createdAvatarSprite = null;
            }
            _boundAvatarTexture = null;
            _hasAvatarBound = false;
        }

        private float ComputeHiddenPositionY()
        {
            RectTransform parentRect = _rectTransform.parent as RectTransform;
            float scaleY = Mathf.Abs(_rectTransform.localScale.y);

            float shownLocalY = _rectTransform.localPosition.y + (_shownAnchoredY - _rectTransform.anchoredPosition.y);
            float shownTop = shownLocalY + (_rectTransform.rect.yMax * scaleY);
            float distanceToBottomEdge = shownTop - parentRect.rect.yMin;
            return _shownAnchoredY - distanceToBottomEdge;
        }

        private void SetInteractable(bool interactable)
        {
            toastButton.interactable = interactable;
            canvasGroup.interactable = interactable;
            canvasGroup.blocksRaycasts = interactable;
        }

        private void ApplyHiddenState()
        {
            IsShowing = false;
            _rectTransform.anchoredPosition = new Vector2(_rectTransform.anchoredPosition.x, _hiddenAnchoredY);
            canvasGroup.alpha = 0f;
            SetInteractable(false);
        }

        private void StopToastImmediately()
        {
            if (_toastCoroutine != null)
            {
                StopCoroutine(_toastCoroutine);
                _toastCoroutine = null;
            }
            _dismissRequested = false;
            ApplyHiddenState();
        }
    }
}

