using EOS.Core;
using EOS.Friends;
using EOS.Lobby;
using UnityEngine;
using UnityEngine.UI;

namespace EOS.Test.Cursor
{
    public class EndGame : MonoBehaviour
    {
        [SerializeField] private Button endGameButton;

        private ILobby _lobby;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (UnityEditor.EditorUtility.IsPersistent(this))
            {
                return;
            }

            if (endGameButton == null) Debug.LogWarning("[EndGame] endGameButton is null! Please assign in inspector.", this);
        }
#endif

        private void Awake()
        {
            endGameButton.onClick.AddListener(OnEndGameButtonClicked);
            _lobby = LobbyManager.Instance;
        }

        private void OnDestroy()
        {
            endGameButton.onClick.RemoveListener(OnEndGameButtonClicked);
        }

        private void OnEndGameButtonClicked()
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EndGame] OnEndGameButtonClicked | UseLobby={FriendsManager.UseLobbySystem}, IsServerActive={NetworkService.Current.IsServerActive}, IsClientConnected={NetworkService.Current.IsClientConnected}");
            endGameButton.interactable = false;

            if (!FriendsManager.UseLobbySystem)
            {
                NetworkService.Current.StopNetwork();
                return;
            }

            var lobby = _lobby ?? LobbyManager.Instance;

            // Host/Server check: host resets the match state in EOS lobby and brings all players back
            if (NetworkService.Current.IsServerActive)
            {
                if (lobby != null)
                {
                    lobby.ResetMatchState(HandleHostResetMatchCallback);
                }
                else
                {
                    NetworkService.Current.StopNetwork();
                }
            }
            else
            {
                // Client: leave the old EOS lobby and stop client
                if (lobby != null && lobby.IsInLobby)
                {
                    lobby.LeaveLobby(HandleClientLeaveLobbyCallback);
                }
                else
                {
                    NetworkService.Current.StopNetwork();
                }
            }
        }

        private void HandleHostResetMatchCallback(bool success, string error)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EndGame] HandleHostResetMatchCallback | success={success}, error='{error}' -> calling StopNetwork()");
            if (!success)
            {
                Debug.LogWarning($"[EndGame] Host reset match callback note: {error}");
            }

            // Stop host in network session: disconnects all clients and automatically loads offlineScene
            NetworkService.Current.StopNetwork();
        }

        private void HandleClientLeaveLobbyCallback(bool success)
        {
            global::EOS.Core.EOSSDKManager.LogConnection($"[CONN-TRACE][t={Time.realtimeSinceStartup:F2}s][f={Time.frameCount}][EndGame] HandleClientLeaveLobbyCallback | success={success} -> calling StopNetwork()");
            NetworkService.Current.StopNetwork();
        }
    }
}