using System;
using System.Collections.Generic;
using System.IO;
using Mirror;
using UnityEngine;

namespace NetworkSimulator
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkSimulatorTransport))]
    [DefaultExecutionOrder(-4)]
    public sealed class NetworkSimulator : MonoBehaviour, INetworkSimulatorApi
    {
        [Serializable]
        private sealed class CustomPresetSaveEntry
        {
            public string presetName;
            public bool asymmetric;
            public DirectionalProfile uplink;
            public DirectionalProfile downlink;
        }

        [Serializable]
        private sealed class CustomPresetSaveFile
        {
            public List<CustomPresetSaveEntry> presets = new List<CustomPresetSaveEntry>();
        }

        private const string CustomPresetsFileName = "netsim_custom_presets.json";

        public static INetworkSimulatorApi ActiveApi { get; private set; } = NullNetworkSimulatorApi.Instance;

        [Header("Transport & ScriptableObject Assets")]
        [SerializeField] private NetworkSimulatorTransport simulatorTransport;
        [SerializeField] private ProfilesPresetLibrarySO presetLibrary;
        [SerializeField] private NetworkScenarioConfigurationSO defaultScenario;
        [SerializeField] private bool startEnabled = true;
        [SerializeField] private bool autoRunScenario;

        private readonly List<NetworkProfilePresetSO> _customPresets = new List<NetworkProfilePresetSO>(8);
        private NetworkSimulationController _controller;
        private int _activePresetIndex = -1;

        private int LibraryPresetCount => presetLibrary != null ? presetLibrary.Count : 0;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            ActiveApi = NullNetworkSimulatorApi.Instance;
        }

        public bool IsSimulationEnabled
        {
            get => _controller.IsSimulationEnabled;
            set => _controller.IsSimulationEnabled = value;
        }

        public bool IsSimulatedDisconnected => _controller.IsSimulatedDisconnected;

        public bool IsAsymmetric
        {
            get => _controller.IsAsymmetric;
            set => _controller.IsAsymmetric = value;
        }

        public bool IsScenarioRunning => _controller.Scenarios.IsRunning;
        public NetworkScenarioConfigurationSO ActiveScenarioConfig =>
            _controller.Scenarios.ActiveConfig != null ? _controller.Scenarios.ActiveConfig : defaultScenario;
        public int ScenarioCurrentPresetIndex => _controller.Scenarios.CurrentPresetIndex;
        public int ScenarioNextPresetIndex => _controller.Scenarios.NextPresetIndex;
        public float ScenarioTimeToNextStepSec => _controller.Scenarios.TimeUntilNextStepSec;
        public int ActivePresetIndex => _activePresetIndex;
        public int PresetCount => LibraryPresetCount + _customPresets.Count;

#if UNITY_EDITOR
        private void OnValidate()
        {
            if (UnityEditor.EditorUtility.IsPersistent(this))
            {
                return;
            }

            TryGetComponent(out simulatorTransport);
            if (presetLibrary == null)
                Debug.LogWarning("[NetworkSimulator] ProfilesPresetLibrarySO is not assigned.", this);
            if (simulatorTransport == null)
                Debug.LogWarning("[NetworkSimulator] NetworkSimulatorTransport must be present on the same GameObject.", this);
        }
#endif

        private void Awake()
        {
            _controller = new NetworkSimulationController
            {
                IsSimulationEnabled = startEnabled
            };

            simulatorTransport.AttachController(_controller);
            ActiveApi = this;
            LoadCustomPresetsFromDisk();

            if (presetLibrary != null && presetLibrary.DefaultPreset != null)
            {
                SwapPreset(presetLibrary.DefaultPreset);
            }
            else if (presetLibrary != null && presetLibrary.Count > 0)
            {
                SwapPreset(0);
            }
        }

        private void Start()
        {
            if (autoRunScenario && defaultScenario != null)
            {
                StartScenario(defaultScenario);
            }
        }

        private void Update()
        {
            float dt = Time.unscaledDeltaTime;
            _controller.UpdateMeasuredRtt(SampleCurrentMirrorRttMs(), dt);
            _controller.Tick(dt);
        }

        private static float SampleCurrentMirrorRttMs()
        {
            if (NetworkClient.isConnected && !NetworkServer.active)
            {
                return Mathf.Max(0f, (float)(NetworkTime.rtt * 1000.0));
            }

            if (NetworkServer.active)
            {
                float sum = 0f;
                int count = 0;
                foreach (NetworkConnectionToClient conn in NetworkServer.connections.Values)
                {
                    if (conn == null || conn is LocalConnectionToClient || conn.connectionId == 0)
                    {
                        continue;
                    }

                    sum += Mathf.Max(0f, (float)(conn.rtt * 1000.0));
                    count++;
                }

                return count > 0 ? sum / count : 0f;
            }

            return 0f;
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(ActiveApi, this))
            {
                ActiveApi = NullNetworkSimulatorApi.Instance;
            }

            _controller?.Shutdown();

            for (int i = 0; i < _customPresets.Count; i++)
            {
                if (_customPresets[i] != null)
                {
                    Destroy(_customPresets[i]);
                }
            }
            _customPresets.Clear();
        }

        public string GetPresetName(int index)
        {
            NetworkProfilePresetSO preset = ResolvePresetAt(index);
            return preset != null ? preset.PresetName : string.Empty;
        }

        public bool IsCustomPreset(int index)
        {
            int libCount = LibraryPresetCount;
            return index >= libCount && index < libCount + _customPresets.Count;
        }

        public int CreateCustomPreset(string presetName)
        {
            string trimmed = string.IsNullOrWhiteSpace(presetName)
                ? "Custom " + (_customPresets.Count + 1)
                : presetName.Trim();

            DirectionalProfile uplink = _controller.GetProfile(TrafficDirection.Uplink);
            DirectionalProfile downlink = _controller.GetProfile(TrafficDirection.Downlink);
            bool asymmetric = _controller.IsAsymmetric;

            int libCount = LibraryPresetCount;
            for (int i = 0; i < _customPresets.Count; i++)
            {
                if (string.Equals(_customPresets[i].PresetName, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    _customPresets[i].ConfigureRuntime(trimmed, "Runtime custom preset", asymmetric, in uplink, in downlink);
                    _activePresetIndex = libCount + i;
                    SaveCustomPresetsToDisk();
                    return _activePresetIndex;
                }
            }

            NetworkProfilePresetSO created = ScriptableObject.CreateInstance<NetworkProfilePresetSO>();
            created.ConfigureRuntime(trimmed, "Runtime custom preset", asymmetric, in uplink, in downlink);
            _customPresets.Add(created);
            _activePresetIndex = libCount + _customPresets.Count - 1;
            SaveCustomPresetsToDisk();
            return _activePresetIndex;
        }

        public bool DeleteCustomPreset(int index)
        {
            int libCount = LibraryPresetCount;
            int customIdx = index - libCount;
            if ((uint)customIdx >= (uint)_customPresets.Count)
            {
                return false;
            }

            NetworkProfilePresetSO removed = _customPresets[customIdx];
            _customPresets.RemoveAt(customIdx);
            if (removed != null)
            {
                Destroy(removed);
            }

            if (_activePresetIndex == index)
            {
                _activePresetIndex = -1;
            }
            else if (_activePresetIndex > index)
            {
                _activePresetIndex--;
            }

            SaveCustomPresetsToDisk();
            return true;
        }

        public DirectionalProfile GetActiveProfile(TrafficDirection direction) =>
            _controller.GetProfile(direction);

        public void SetActiveProfile(TrafficDirection direction, in DirectionalProfile profile) =>
            _controller.SetProfile(direction, in profile);

        public void SwapPreset(int presetIndex)
        {
            NetworkProfilePresetSO preset = ResolvePresetAt(presetIndex);
            if (preset == null)
            {
                return;
            }

            _activePresetIndex = presetIndex;
            _controller.ApplyPreset(preset);
        }

        public void SwapPreset(NetworkProfilePresetSO preset)
        {
            if (preset == null)
            {
                return;
            }

            int libIdx = presetLibrary != null ? presetLibrary.IndexOf(preset) : -1;
            if (libIdx >= 0)
            {
                _activePresetIndex = libIdx;
            }
            else
            {
                int customIdx = _customPresets.IndexOf(preset);
                _activePresetIndex = customIdx >= 0 ? LibraryPresetCount + customIdx : -1;
            }

            _controller.ApplyPreset(preset);
        }

        private NetworkProfilePresetSO ResolvePresetAt(int index)
        {
            int libCount = LibraryPresetCount;
            if (index < 0)
            {
                return null;
            }

            if (index < libCount)
            {
                return presetLibrary.GetAt(index);
            }

            int customIdx = index - libCount;
            return (uint)customIdx < (uint)_customPresets.Count ? _customPresets[customIdx] : null;
        }

        private string GetCustomPresetsPath() => Path.Combine(Application.persistentDataPath, CustomPresetsFileName);

        private void LoadCustomPresetsFromDisk()
        {
            string path = GetCustomPresetsPath();
            if (!File.Exists(path))
            {
                return;
            }

            try
            {
                string json = File.ReadAllText(path);
                CustomPresetSaveFile save = JsonUtility.FromJson<CustomPresetSaveFile>(json);
                if (save == null || save.presets == null)
                {
                    return;
                }

                for (int i = 0; i < save.presets.Count; i++)
                {
                    CustomPresetSaveEntry entry = save.presets[i];
                    if (entry == null || string.IsNullOrWhiteSpace(entry.presetName))
                    {
                        continue;
                    }

                    NetworkProfilePresetSO runtimePreset = ScriptableObject.CreateInstance<NetworkProfilePresetSO>();
                    runtimePreset.ConfigureRuntime(entry.presetName, "Runtime custom preset", entry.asymmetric, in entry.uplink, in entry.downlink);
                    _customPresets.Add(runtimePreset);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NetworkSimulator] Failed to load custom presets: " + ex.Message);
            }
        }

        private void SaveCustomPresetsToDisk()
        {
            try
            {
                CustomPresetSaveFile save = new CustomPresetSaveFile();
                for (int i = 0; i < _customPresets.Count; i++)
                {
                    NetworkProfilePresetSO p = _customPresets[i];
                    if (p == null)
                    {
                        continue;
                    }

                    save.presets.Add(new CustomPresetSaveEntry
                    {
                        presetName = p.PresetName,
                        asymmetric = p.Asymmetric,
                        uplink = p.Uplink,
                        downlink = p.Downlink
                    });
                }

                File.WriteAllText(GetCustomPresetsPath(), JsonUtility.ToJson(save, true));
            }
            catch (Exception ex)
            {
                Debug.LogWarning("[NetworkSimulator] Failed to save custom presets: " + ex.Message);
            }
        }

        public void SimulateDisconnect()
        {
            _controller.SimulateDisconnect();
            simulatorTransport.ApplySimulatedDisconnect();
        }

        public void SimulateReconnect()
        {
            _controller.SimulateReconnect();
            simulatorTransport.ApplySimulatedReconnect();
        }

        public void TriggerLagSpike(int durationMs, int extraLatencyMs) =>
            _controller.TriggerLagSpike(durationMs, extraLatencyMs);

        public void StartScenario(NetworkScenarioConfigurationSO scenarioConfig) =>
            _controller.Scenarios.Start(scenarioConfig);

        public void StartActiveScenario()
        {
            if (defaultScenario != null)
            {
                _controller.Scenarios.Start(defaultScenario);
            }
        }

        public void StopScenario() => _controller.Scenarios.Stop();

        public float EstimatedBaseRttMs => _controller.EstimatedBaseRttMs;
        public int AddedRttDelayMs => _controller.AddedRttDelayMs;

        public DirectionTelemetryReport GetTelemetry(TrafficDirection direction) =>
            _controller.Telemetry.GetReport(direction);
    }
}
