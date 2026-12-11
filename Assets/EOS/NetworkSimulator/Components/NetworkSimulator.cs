using UnityEngine;

namespace NetworkSimulator
{
    [DisallowMultipleComponent]
    [RequireComponent(typeof(NetworkSimulatorTransport))]
    [DefaultExecutionOrder(-4)]
    public sealed class NetworkSimulator : MonoBehaviour, INetworkSimulatorApi
    {
        public static INetworkSimulatorApi ActiveApi { get; private set; } = NullNetworkSimulatorApi.Instance;

        [Header("Transport & ScriptableObject Assets")]
        [SerializeField] private NetworkSimulatorTransport simulatorTransport;
        [SerializeField] private ProfilesPresetLibrarySO presetLibrary;
        [SerializeField] private NetworkScenarioConfigurationSO defaultScenario;
        [SerializeField] private bool startEnabled = true;
        [SerializeField] private bool autoRunScenario;

        private NetworkSimulationController _controller;
        private int _activePresetIndex = -1;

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
        public int ActivePresetIndex => _activePresetIndex;
        public int PresetCount => presetLibrary != null ? presetLibrary.Count : 0;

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

            if (presetLibrary.DefaultPreset != null)
            {
                SwapPreset(presetLibrary.DefaultPreset);
            }
            else if (presetLibrary.Count > 0)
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
            _controller.Tick(Time.unscaledDeltaTime);
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(ActiveApi, this))
            {
                ActiveApi = NullNetworkSimulatorApi.Instance;
            }

            _controller?.Shutdown();
        }

        public string GetPresetName(int index) =>
            presetLibrary.GetAt(index).PresetName;

        public DirectionalProfile GetActiveProfile(TrafficDirection direction) =>
            _controller.GetProfile(direction);

        public void SetActiveProfile(TrafficDirection direction, in DirectionalProfile profile) =>
            _controller.SetProfile(direction, in profile);

        public void SwapPreset(int presetIndex)
        {
            NetworkProfilePresetSO preset = presetLibrary.GetAt(presetIndex);
            _activePresetIndex = presetIndex;
            _controller.ApplyPreset(preset);
        }

        public void SwapPreset(NetworkProfilePresetSO preset)
        {
            _activePresetIndex = presetLibrary.IndexOf(preset);
            _controller.ApplyPreset(preset);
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

        public DirectionTelemetryReport GetTelemetry(TrafficDirection direction) =>
            _controller.Telemetry.GetReport(direction);
    }
}
