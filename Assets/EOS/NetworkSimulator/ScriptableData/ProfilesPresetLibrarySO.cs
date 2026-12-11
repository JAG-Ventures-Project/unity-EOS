using System.Collections.Generic;
using UnityEngine;

namespace NetworkSimulator
{
    // Catalog of NetworkProfilePresetSO assets for runtime hot-swapping in Gizmos Debug UI.
    [CreateAssetMenu(fileName = "ProfilesPresetLibrary", menuName = "Network Simulator/Profiles Preset Library")]
    public sealed class ProfilesPresetLibrarySO : ScriptableObject
    {
        [SerializeField] private NetworkProfilePresetSO defaultPreset;
        [SerializeField] private List<NetworkProfilePresetSO> presets = new List<NetworkProfilePresetSO>();

        public NetworkProfilePresetSO DefaultPreset => defaultPreset;
        public int Count => presets.Count;

        public NetworkProfilePresetSO GetAt(int index) =>
            (uint)index < (uint)presets.Count ? presets[index] : null;

        public int IndexOf(NetworkProfilePresetSO preset)
        {
            for (int i = 0; i < presets.Count; i++)
            {
                if (presets[i] == preset)
                {
                    return i;
                }
            }
            return -1;
        }
    }
}
