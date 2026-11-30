#if STEAMWORKS
using System;
using System.Collections.Generic;
using UnityEngine;
using Steamworks;

namespace EOS.Core
{
    // AI implementation: Shared Steam profile helpers (avatar textures and persona names) used by the Steam friends provider
    // and the local player identity, so avatar decoding lives in exactly one place.
    internal static class SteamProfileUtility
    {
        private static readonly Dictionary<ulong, Texture2D> s_avatarCache = new();

        public static Texture2D GetLocalAvatar()
        {
            return SteamManager.Initialized ? GetOrCreateAvatar(SteamUser.GetSteamID()) : null;
        }

        public static Texture2D GetOrCreateAvatar(CSteamID steamId, int imageId = -1)
        {
            ulong key = steamId.m_SteamID;
                if (imageId < 0)
                {
                    if (s_avatarCache.TryGetValue(key, out Texture2D cachedTexture) && cachedTexture != null)
                    {
                        return cachedTexture;
                    }
                    imageId = SteamFriends.GetLargeFriendAvatar(steamId);
                }

                if (imageId <= 0 || !SteamUtils.GetImageSize(imageId, out uint width, out uint height) || width == 0 || height == 0)
                {
                    return null;
                }

            if (s_avatarCache.TryGetValue(key, out Texture2D existing) && existing != null &&
                (existing.width > width || existing.height > height))
            {
                return existing;
            }

            int rowSize = (int)width * 4;
            int byteCount = rowSize * (int)height;
            byte[] rgba = new byte[byteCount];
            if (!SteamUtils.GetImageRGBA(imageId, rgba, byteCount))
            {
                return null;
            }

                // Steam returns rows top-to-bottom; flip in-place for Unity's bottom-to-top layout
                byte[] tempRow = new byte[rowSize];
            int halfHeight = (int)height / 2;
            for (int y = 0; y < halfHeight; y++)
            {
                int topOffset = y * rowSize;
                int bottomOffset = ((int)height - 1 - y) * rowSize;
                Buffer.BlockCopy(rgba, topOffset, tempRow, 0, rowSize);
                Buffer.BlockCopy(rgba, bottomOffset, rgba, topOffset, rowSize);
                Buffer.BlockCopy(tempRow, 0, rgba, bottomOffset, rowSize);
            }

            var texture = new Texture2D((int)width, (int)height, TextureFormat.RGBA32, false);
            texture.LoadRawTextureData(rgba);
            texture.Apply();
            s_avatarCache[key] = texture;
            return texture;
        }

        /// <summary>Persona name of a Steam user if Steam already has it cached locally; null otherwise.</summary>
        public static string GetCachedPersonaName(ulong steamId64)
        {
            if (!SteamManager.Initialized) return null;

            string name = SteamFriends.GetFriendPersonaName(new CSteamID(steamId64));
            return string.IsNullOrWhiteSpace(name) || name == "[unknown]" ? null : name;
        }

        public static void EvictAvatar(ulong steamId64)
        {
            s_avatarCache.Remove(steamId64);
        }

        public static void ClearAvatars()
        {
            foreach (Texture2D texture in s_avatarCache.Values)
            {
                if (texture != null)
                {
                    UnityEngine.Object.Destroy(texture);
                }
            }
            s_avatarCache.Clear();
        }
    }
}
#endif
