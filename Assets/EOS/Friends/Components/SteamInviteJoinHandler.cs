using System;
using EOS.Auth;
using EOS.Core;
using EOS.Lobby;
using EOS.Notification;
using UnityEngine;

namespace EOS.Friends
{
    internal enum SteamInviteTargetType
    {
        None,
        Lobby,
        DirectHost
    }

    /// <summary>
    /// Handles Steam invite connection strings received either via launch arguments
    /// (Environment.GetCommandLineArgs) or at runtime via GameRichPresenceJoinRequested.
    /// Automatically joins the target lobby or direct P2P host once EOS and networking are ready.
    /// </summary>
    internal sealed class SteamInviteJoinHandler : IDisposable
    {
        public const string LobbyArgKey = "+eos_lobby";
        public const string ConnectLobbyArgKey = "+connect_lobby";
        public const string HostArgKey = "+eos_host";

        private readonly Func<bool> _getUseLobbySystem;
        private readonly Func<ILobby> _getActiveLobby;

        private SteamInviteTargetType _pendingTargetType;
        private string _pendingTargetValue;
        private string _pendingLobbyAfterLeave;
        private bool _launchArgsParsed;
        private bool _isJoining;
        private bool _isSubscribed;

        public SteamInviteJoinHandler(Func<bool> getUseLobbySystem, Func<ILobby> getActiveLobby)
        {
            _getUseLobbySystem = getUseLobbySystem;
            _getActiveLobby = getActiveLobby;
        }

        public void Initialize()
        {
            if (!_launchArgsParsed)
            {
                _launchArgsParsed = true;
                ParseArgs(Environment.GetCommandLineArgs());
            }

            if (!_isSubscribed)
            {
                _isSubscribed = true;
                EOSSDKManager.SteamService.OnGameRichPresenceJoinRequested += HandleRuntimeConnectString;
            }
        }

        public void TryProcessPendingJoin()
        {
            if (_pendingTargetType == SteamInviteTargetType.None || string.IsNullOrEmpty(_pendingTargetValue))
            {
                return;
            }

            if (_isJoining)
            {
                return;
            }

            if (ConnectManager.Instance?.LocalProductUserId == null || !ConnectManager.Instance.LocalProductUserId.IsValid())
            {
                return;
            }

            SteamInviteTargetType targetType = _pendingTargetType;
            string targetValue = _pendingTargetValue;
            _pendingTargetType = SteamInviteTargetType.None;
            _pendingTargetValue = null;

            ExecuteJoin(targetType, targetValue);
        }

        public static string BuildLobbyConnectString(string joinCodeOrLobbyId)
            => string.IsNullOrEmpty(joinCodeOrLobbyId) ? null : $"{LobbyArgKey} {joinCodeOrLobbyId}";

        public static string BuildDirectHostConnectString(string hostAddress)
            => string.IsNullOrEmpty(hostAddress) ? null : $"{HostArgKey} {hostAddress}";

        private void HandleRuntimeConnectString(string connectString)
        {
            if (string.IsNullOrWhiteSpace(connectString)) return;

            string[] tokens = connectString.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (ParseArgs(tokens))
            {
                TryProcessPendingJoin();
            }
        }

        private bool ParseArgs(string[] args)
        {
            if (args == null || args.Length == 0) return false;

            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.IsNullOrEmpty(arg)) continue;

                if (TryExtractArgValue(args, ref i, LobbyArgKey, out string lobbyVal) ||
                    TryExtractArgValue(args, ref i, ConnectLobbyArgKey, out lobbyVal))
                {
                    SetPendingTarget(SteamInviteTargetType.Lobby, lobbyVal);
                    return true;
                }

                if (TryExtractArgValue(args, ref i, HostArgKey, out string hostVal))
                {
                    SetPendingTarget(SteamInviteTargetType.DirectHost, hostVal);
                    return true;
                }
            }

            return false;
        }

        private static bool TryExtractArgValue(string[] args, ref int index, string key, out string value)
        {
            string current = args[index];

            if (string.Equals(current, key, StringComparison.OrdinalIgnoreCase))
            {
                if (index + 1 < args.Length && !string.IsNullOrWhiteSpace(args[index + 1]))
                {
                    value = args[++index].Trim().Trim('"');
                    return !string.IsNullOrEmpty(value);
                }
            }
            else if (current.StartsWith(key + "=", StringComparison.OrdinalIgnoreCase))
            {
                value = current.Substring(key.Length + 1).Trim().Trim('"');
                return !string.IsNullOrEmpty(value);
            }

            value = null;
            return false;
        }

        private void SetPendingTarget(SteamInviteTargetType targetType, string targetValue)
        {
            if (string.IsNullOrWhiteSpace(targetValue)) return;

            _pendingTargetType = targetType;
            _pendingTargetValue = targetValue;
            Debug.Log($"[SteamInviteJoinHandler] Queued Steam invite join target: {targetType} = '{targetValue}'");
        }

        private void ExecuteJoin(SteamInviteTargetType targetType, string targetValue)
        {
            if (targetType == SteamInviteTargetType.Lobby)
            {
                ILobby activeLobby = _getActiveLobby();
                if (activeLobby == null)
                {
                    NotificationManager.Show("Failed to join Steam invite: Lobby system is unavailable.", NotificationType.Error);
                    return;
                }

                if (activeLobby.IsInLobby &&
                    (string.Equals(activeLobby.CurrentJoinCode, targetValue, StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(activeLobby.CurrentLobbyId, targetValue, StringComparison.Ordinal)))
                {
                    Debug.Log($"[SteamInviteJoinHandler] Already in target lobby '{targetValue}'. Skipping duplicate join.");
                    return;
                }

                _isJoining = true;
                NotificationManager.Show("Joining lobby from Steam invite...", NotificationType.Normal);

                if (activeLobby.IsInLobby)
                {
                    _pendingLobbyAfterLeave = targetValue;
                    activeLobby.LeaveLobby(HandleLeaveBeforeJoin);
                }
                else
                {
                    activeLobby.JoinLobbyByCode(targetValue, HandleLobbyJoinCompleted);
                }
            }
            else if (targetType == SteamInviteTargetType.DirectHost)
            {
                INetworkSessionService network = NetworkService.Current;
                if (network.IsClientConnected &&
                    string.Equals(network.CurrentHostAddress, targetValue, StringComparison.OrdinalIgnoreCase))
                {
                    Debug.Log($"[SteamInviteJoinHandler] Already connected to host '{targetValue}'. Skipping duplicate join.");
                    return;
                }

                _isJoining = true;
                NotificationManager.Show("Joining game from Steam invite...", NotificationType.Normal);
                network.StartClient(targetValue);
                _isJoining = false;
            }
        }

        private void HandleLeaveBeforeJoin(bool leftSuccessfully)
        {
            string target = _pendingLobbyAfterLeave;
            _pendingLobbyAfterLeave = null;

            ILobby activeLobby = _getActiveLobby();
            if (!leftSuccessfully || string.IsNullOrEmpty(target) || activeLobby == null)
            {
                _isJoining = false;
                NotificationManager.Show("Failed to leave current lobby before joining Steam invite.", NotificationType.Error);
                return;
            }

            activeLobby.JoinLobbyByCode(target, HandleLobbyJoinCompleted);
        }

        private void HandleLobbyJoinCompleted(bool success, string error)
        {
            _isJoining = false;

            if (!success)
            {
                string message = string.IsNullOrEmpty(error)
                    ? "Failed to join lobby from Steam invite."
                    : $"Failed to join lobby: {error}";
                Debug.LogWarning($"[SteamInviteJoinHandler] {message}");
                NotificationManager.Show(message, NotificationType.Error);
                return;
            }

            NotificationManager.Show("Joined lobby from Steam invite!", NotificationType.Normal);
        }

        public void Dispose()
        {
            if (_isSubscribed)
            {
                _isSubscribed = false;
                EOSSDKManager.SteamService.OnGameRichPresenceJoinRequested -= HandleRuntimeConnectString;
            }

            _pendingTargetType = SteamInviteTargetType.None;
            _pendingTargetValue = null;
            _pendingLobbyAfterLeave = null;
            _isJoining = false;
        }
    }
}
