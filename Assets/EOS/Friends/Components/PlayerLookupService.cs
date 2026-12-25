using System;
using System.Collections.Generic;
using EOS.Auth;
using EOS.Core;
using Epic.OnlineServices;
using Epic.OnlineServices.Connect;
using UnityEngine.Assertions;

namespace EOS.Friends
{
    /// <summary>
    /// Resolves player identifiers (32-char PUID or external Epic/Steam accounts) to ProductUserId
    /// and performs batch PUID mapping for native platform friend lists.
    /// </summary>
    internal sealed class PlayerLookupService
    {
        private const int MaxExternalAccountQueryBatchSize = 128;

        private readonly ConnectInterface _connectHandle;

        private Action<PlayerLookupResult> _pendingLookupCallback;
        private string _pendingSearchIdentifier;
        private Func<string, FriendRelationStatus> _pendingRelationshipLookup;

        public PlayerLookupService(ConnectInterface connectHandle)
        {
            _connectHandle = connectHandle;
        }

        public void ResolvePlatformFriendsPuids(List<PlatformFriend> platformFriends, Action onComplete)
        {
            if (platformFriends == null || platformFriends.Count == 0 || _connectHandle == null)
            {
                onComplete?.Invoke();
                return;
            }

            QueryBatchMappings(
                platformFriends,
                LoginProvider.Epic,
                ExternalAccountType.Epic,
                onComplete: () => QueryBatchMappings(
                    platformFriends,
                    LoginProvider.Steam,
                    ExternalAccountType.Steam,
                    onComplete));
        }

        public void ResolveExternalPlatformPuid(FriendModel friend, Action<bool, ProductUserId> onComplete)
        {
            if (friend == null || string.IsNullOrEmpty(friend.PlatformUserId) || _connectHandle == null)
            {
                onComplete?.Invoke(false, null);
                return;
            }

            ProductUserId localPuid = GetLocalPuid();
            if (localPuid == null)
            {
                onComplete?.Invoke(false, null);
                return;
            }

            ExternalAccountType accountType = friend.Platform == LoginProvider.Epic
                ? ExternalAccountType.Epic
                : ExternalAccountType.Steam;

            var queryOptions = new QueryExternalAccountMappingsOptions
            {
                LocalUserId = localPuid,
                AccountIdType = accountType,
                ExternalAccountIds = new Utf8String[] { friend.PlatformUserId }
            };

            _connectHandle.QueryExternalAccountMappings(
                ref queryOptions,
                (this, friend, accountType, onComplete),
                HandleSinglePlatformResolveCallback);
        }

        public void ResolvePlayer(
            string identifier,
            Func<string, FriendRelationStatus> getRelationship,
            Action<PlayerLookupResult> onComplete)
        {
            Assert.IsNotNull(onComplete, "[PlayerLookupService] onComplete callback must not be null.");

            if (string.IsNullOrWhiteSpace(identifier))
            {
                onComplete(PlayerLookupResult.Failure(identifier, "Search query cannot be empty."));
                return;
            }

            string trimmed = identifier.Trim();

            string localPuidString = ConnectManager.Instance?.LocalProductUserIdString;
            if (string.Equals(trimmed, localPuidString, StringComparison.OrdinalIgnoreCase))
            {
                onComplete(PlayerLookupResult.Failure(identifier, "You cannot search or add yourself."));
                return;
            }

            // Case 1: Direct 32-character hexadecimal ProductUserId
            if (trimmed.Length == 32)
            {
                ProductUserId puid = ProductUserId.FromString(trimmed);
                if (puid != null && puid.IsValid())
                {
                    ProductUserId localPuid = GetLocalPuid();
                    if (localPuid != null && _connectHandle != null)
                    {
                        _pendingSearchIdentifier = trimmed;
                        _pendingLookupCallback = onComplete;
                        _pendingRelationshipLookup = getRelationship;

                        var queryOptions = new QueryProductUserIdMappingsOptions
                        {
                            LocalUserId = localPuid,
                            ProductUserIds = new[] { puid }
                        };

                        _connectHandle.QueryProductUserIdMappings(ref queryOptions, this, HandleQueryProductUserIdMappingsCallback);
                        return;
                    }

                    onComplete(PlayerLookupResult.Failure(trimmed, "Unable to verify player ID right now."));
                    return;
                }
            }

            // Case 2: External Account ID (e.g. Steam ID64) query via ConnectInterface
            ProductUserId callerPuid = GetLocalPuid();
            if (callerPuid != null && _connectHandle != null)
            {
                _pendingSearchIdentifier = trimmed;
                _pendingLookupCallback = onComplete;
                _pendingRelationshipLookup = getRelationship;

                var queryOptions = new QueryExternalAccountMappingsOptions
                {
                    LocalUserId = callerPuid,
                    AccountIdType = ExternalAccountType.Steam,
                    ExternalAccountIds = new Utf8String[] { trimmed }
                };

                _connectHandle.QueryExternalAccountMappings(ref queryOptions, this, HandleLookupExternalAccountMappingsCallback);
                return;
            }

            onComplete(PlayerLookupResult.Failure(trimmed, "Player not found. Provide a valid 32-character Product User ID."));
        }

        private void QueryBatchMappings(
            List<PlatformFriend> platformFriends,
            LoginProvider provider,
            ExternalAccountType accountType,
            Action onComplete)
        {
            ProductUserId localPuid = GetLocalPuid();
            if (localPuid == null)
            {
                onComplete?.Invoke();
                return;
            }

            var matchingFriends = new List<PlatformFriend>();
            for (int i = 0; i < platformFriends.Count; i++)
            {
                PlatformFriend pf = platformFriends[i];
                if (pf.Platform == provider && !string.IsNullOrEmpty(pf.PlatformUserId))
                {
                    matchingFriends.Add(pf);
                }
            }

            if (matchingFriends.Count == 0)
            {
                onComplete?.Invoke();
                return;
            }

            QueryBatchChunk(matchingFriends, 0, accountType, onComplete);
        }

        private void QueryBatchChunk(
            List<PlatformFriend> matchingFriends,
            int offset,
            ExternalAccountType accountType,
            Action onComplete)
        {
            ProductUserId localPuid = GetLocalPuid();
            if (localPuid == null || _connectHandle == null || offset >= matchingFriends.Count)
            {
                onComplete?.Invoke();
                return;
            }

            int count = Math.Min(MaxExternalAccountQueryBatchSize, matchingFriends.Count - offset);
            var chunkIds = new Utf8String[count];
            for (int i = 0; i < count; i++)
            {
                chunkIds[i] = matchingFriends[offset + i].PlatformUserId;
            }

            var queryOptions = new QueryExternalAccountMappingsOptions
            {
                LocalUserId = localPuid,
                AccountIdType = accountType,
                ExternalAccountIds = chunkIds
            };

            _connectHandle.QueryExternalAccountMappings(
                ref queryOptions,
                (this, matchingFriends, offset, count, accountType, onComplete),
                HandleBatchMappingsCallback);
        }

        private static void HandleBatchMappingsCallback(ref QueryExternalAccountMappingsCallbackInfo data)
        {
            var (service, matchingFriends, offset, count, accountType, onComplete) =
                ((PlayerLookupService, List<PlatformFriend>, int, int, ExternalAccountType, Action))data.ClientData;

            ProductUserId localPuid = GetLocalPuid();
            if (data.ResultCode == Result.Success && localPuid != null && service._connectHandle != null)
            {
                for (int i = 0; i < count; i++)
                {
                    PlatformFriend pf = matchingFriends[offset + i];
                    var getOptions = new GetExternalAccountMappingsOptions
                    {
                        LocalUserId = localPuid,
                        AccountIdType = accountType,
                        TargetExternalUserId = pf.PlatformUserId
                    };

                    ProductUserId mapped = service._connectHandle.GetExternalAccountMapping(ref getOptions);
                    if (mapped != null && mapped.IsValid())
                    {
                        pf.ProductUserId = mapped.ToString();
                    }
                }
            }

            int nextOffset = offset + count;
            if (nextOffset < matchingFriends.Count)
            {
                service.QueryBatchChunk(matchingFriends, nextOffset, accountType, onComplete);
            }
            else
            {
                onComplete?.Invoke();
            }
        }

        private static void HandleSinglePlatformResolveCallback(ref QueryExternalAccountMappingsCallbackInfo data)
        {
            var (service, friend, accountType, onComplete) =
                ((PlayerLookupService, FriendModel, ExternalAccountType, Action<bool, ProductUserId>))data.ClientData;

            ProductUserId localPuid = GetLocalPuid();
            if (data.ResultCode == Result.Success && localPuid != null)
            {
                var getOptions = new GetExternalAccountMappingsOptions
                {
                    LocalUserId = localPuid,
                    AccountIdType = accountType,
                    TargetExternalUserId = friend.PlatformUserId
                };

                ProductUserId mapped = service._connectHandle.GetExternalAccountMapping(ref getOptions);
                if (mapped != null && mapped.IsValid())
                {
                    friend.ProductUserId = mapped.ToString();
                    onComplete?.Invoke(true, mapped);
                    return;
                }
            }

            onComplete?.Invoke(false, null);
        }

        private static void HandleLookupExternalAccountMappingsCallback(ref QueryExternalAccountMappingsCallbackInfo data)
        {
            if (data.ClientData is not PlayerLookupService service) return;

            Action<PlayerLookupResult> callback = service._pendingLookupCallback;
            string identifier = service._pendingSearchIdentifier;
            Func<string, FriendRelationStatus> getRelationship = service._pendingRelationshipLookup;
            service.ClearPendingLookup();

            if (data.ResultCode != Result.Success)
            {
                callback?.Invoke(PlayerLookupResult.Failure(identifier, "Player not found on the network."));
                return;
            }

            var getOptions = new GetExternalAccountMappingsOptions
            {
                LocalUserId = GetLocalPuid(),
                AccountIdType = ExternalAccountType.Steam,
                TargetExternalUserId = identifier
            };

            ProductUserId mappedPuid = service._connectHandle.GetExternalAccountMapping(ref getOptions);
            if (mappedPuid != null && mappedPuid.IsValid())
            {
                string puidStr = mappedPuid.ToString();
                FriendRelationStatus status = getRelationship != null ? getRelationship(puidStr) : FriendRelationStatus.None;
                string resolvedName = identifier;

                var copyOptions = new CopyProductUserInfoOptions { TargetUserId = mappedPuid };
                if (service._connectHandle.CopyProductUserInfo(ref copyOptions, out ExternalAccountInfo? userInfo) == Result.Success &&
                    userInfo.HasValue && !string.IsNullOrEmpty(userInfo.Value.DisplayName))
                {
                    resolvedName = userInfo.Value.DisplayName;
                }

                var model = new FriendModel
                {
                    ProductUserId = puidStr,
                    PlatformUserId = identifier,
                    DisplayName = resolvedName,
                    Platform = LoginProvider.Steam,
                    Status = status,
                    Presence = FriendPresenceState.Online
                };
                callback?.Invoke(PlayerLookupResult.Success(identifier, model));
            }
            else
            {
                callback?.Invoke(PlayerLookupResult.Failure(identifier, "Player does not have an active cross-play account."));
            }
        }

        private static void HandleQueryProductUserIdMappingsCallback(ref QueryProductUserIdMappingsCallbackInfo data)
        {
            if (data.ClientData is not PlayerLookupService service) return;

            Action<PlayerLookupResult> callback = service._pendingLookupCallback;
            string identifier = service._pendingSearchIdentifier;
            Func<string, FriendRelationStatus> getRelationship = service._pendingRelationshipLookup;
            service.ClearPendingLookup();

            if (data.ResultCode != Result.Success || service._connectHandle == null)
            {
                callback?.Invoke(PlayerLookupResult.Failure(identifier, "Player not found."));
                return;
            }

            ProductUserId targetPuid = ProductUserId.FromString(identifier);

            bool foundAccount = false;
            string displayName = null;
            LoginProvider platform = LoginProvider.None;

            var copyOptions = new CopyProductUserInfoOptions { TargetUserId = targetPuid };
            if (service._connectHandle.CopyProductUserInfo(ref copyOptions, out ExternalAccountInfo? userInfo) == Result.Success &&
                userInfo.HasValue)
            {
                foundAccount = true;
                displayName = userInfo.Value.DisplayName;
                platform = MapExternalAccountType(userInfo.Value.AccountIdType);
            }

            if (string.IsNullOrEmpty(displayName))
            {
                var countOptions = new GetProductUserExternalAccountCountOptions { TargetUserId = targetPuid };
                uint count = service._connectHandle.GetProductUserExternalAccountCount(ref countOptions);
                for (uint i = 0; i < count; i++)
                {
                    var copyByIndex = new CopyProductUserExternalAccountByIndexOptions
                    {
                        TargetUserId = targetPuid,
                        ExternalAccountInfoIndex = i
                    };
                    if (service._connectHandle.CopyProductUserExternalAccountByIndex(ref copyByIndex, out ExternalAccountInfo? extInfo) == Result.Success &&
                        extInfo.HasValue)
                    {
                        foundAccount = true;
                        if (!string.IsNullOrEmpty(extInfo.Value.DisplayName))
                        {
                            displayName = extInfo.Value.DisplayName;
                            platform = MapExternalAccountType(extInfo.Value.AccountIdType);
                            break;
                        }
                        if (platform == LoginProvider.None)
                        {
                            platform = MapExternalAccountType(extInfo.Value.AccountIdType);
                        }
                    }
                }
            }

            if (!foundAccount)
            {
                callback?.Invoke(PlayerLookupResult.Failure(identifier, "Player not found."));
                return;
            }

            if (string.IsNullOrEmpty(displayName))
            {
                displayName = "Player";
            }

            string canonicalPuid = targetPuid.ToString();
            FriendRelationStatus status = getRelationship != null ? getRelationship(canonicalPuid) : FriendRelationStatus.None;
            var model = new FriendModel
            {
                ProductUserId = canonicalPuid,
                DisplayName = displayName,
                Platform = platform,
                Status = status,
                Presence = FriendPresenceState.Online
            };

            callback?.Invoke(PlayerLookupResult.Success(identifier, model));
        }

        private void ClearPendingLookup()
        {
            _pendingLookupCallback = null;
            _pendingSearchIdentifier = null;
            _pendingRelationshipLookup = null;
        }

        private static ProductUserId GetLocalPuid()
        {
            return ConnectManager.Instance?.LocalProductUserId;
        }

        private static LoginProvider MapExternalAccountType(ExternalAccountType type)
        {
            return type switch
            {
                ExternalAccountType.Epic => LoginProvider.Epic,
                ExternalAccountType.Steam => LoginProvider.Steam,
                _ => LoginProvider.Guest
            };
        }
    }
}

