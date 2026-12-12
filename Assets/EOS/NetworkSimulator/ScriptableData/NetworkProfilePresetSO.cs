using UnityEngine;

namespace NetworkSimulator
{
    // Single reusable network condition preset storing symmetric or asymmetric Uplink/Downlink profiles.
    [CreateAssetMenu(fileName = "NetworkProfilePreset", menuName = "Network Simulator/Network Profile Preset")]
    public sealed class NetworkProfilePresetSO : ScriptableObject
    {
        [SerializeField] private string presetName = "Default";
        [SerializeField, TextArea(2, 4)] private string description = string.Empty;
        [SerializeField] private bool asymmetric;

        [Header("Uplink (Outbound) — Also Used for Downlink When Asymmetric Is Off")]
        [SerializeField] private DirectionalProfile uplink;

        [Header("Downlink (Inbound) — Active Only When Asymmetric Is On")]
        [SerializeField] private DirectionalProfile downlink;

        public string PresetName => string.IsNullOrEmpty(presetName) ? name : presetName;
        public string Description => description;
        public bool Asymmetric => asymmetric;
        public DirectionalProfile Uplink => uplink;
        public DirectionalProfile Downlink => asymmetric ? downlink : uplink;

        public DirectionalProfile GetProfile(TrafficDirection direction) => direction switch
        {
            TrafficDirection.Uplink => uplink,
            TrafficDirection.Downlink => asymmetric ? downlink : uplink,
            _ => uplink
        };

        internal void ConfigureRuntime(
            string displayName,
            string desc,
            bool isAsymmetric,
            in DirectionalProfile uplinkProfile,
            in DirectionalProfile downlinkProfile)
        {
            presetName = displayName;
            name = displayName;
            description = desc;
            asymmetric = isAsymmetric;
            uplink = uplinkProfile;
            downlink = downlinkProfile;
            uplink.Clamp();
            downlink.Clamp();
        }

        private void OnValidate()
        {
            uplink.Clamp();
            downlink.Clamp();
        }
    }
}
