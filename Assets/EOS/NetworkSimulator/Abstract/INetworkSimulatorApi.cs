namespace NetworkSimulator
{
    public interface INetworkSimulatorApi
    {
        bool IsSimulationEnabled { get; set; }
        bool IsSimulatedDisconnected { get; }
        bool IsAsymmetric { get; set; }
        bool IsScenarioRunning { get; }
        int ActivePresetIndex { get; }
        int PresetCount { get; }

        string GetPresetName(int index);
        DirectionalProfile GetActiveProfile(TrafficDirection direction);
        void SetActiveProfile(TrafficDirection direction, in DirectionalProfile profile);
        void SwapPreset(int presetIndex);
        void SwapPreset(NetworkProfilePresetSO preset);

        void SimulateDisconnect();
        void SimulateReconnect();
        void TriggerLagSpike(int durationMs, int extraLatencyMs);

        void StartScenario(NetworkScenarioConfigurationSO scenarioConfig);
        void StartActiveScenario();
        void StopScenario();

        DirectionTelemetryReport GetTelemetry(TrafficDirection direction);
    }

    /// <summary>
    /// Null-Object fallback so UI/callers never require speculative null checks.
    /// </summary>
    internal sealed class NullNetworkSimulatorApi : INetworkSimulatorApi
    {
        public static readonly NullNetworkSimulatorApi Instance = new NullNetworkSimulatorApi();

        public bool IsSimulationEnabled { get => false; set { } }
        public bool IsSimulatedDisconnected => false;
        public bool IsAsymmetric { get => false; set { } }
        public bool IsScenarioRunning => false;
        public int ActivePresetIndex => -1;
        public int PresetCount => 0;

        public string GetPresetName(int index) => string.Empty;
        public DirectionalProfile GetActiveProfile(TrafficDirection direction) => default;
        public void SetActiveProfile(TrafficDirection direction, in DirectionalProfile profile) { }
        public void SwapPreset(int presetIndex) { }
        public void SwapPreset(NetworkProfilePresetSO preset) { }
        public void SimulateDisconnect() { }
        public void SimulateReconnect() { }
        public void TriggerLagSpike(int durationMs, int extraLatencyMs) { }
        public void StartScenario(NetworkScenarioConfigurationSO scenarioConfig) { }
        public void StartActiveScenario() { }
        public void StopScenario() { }
        private static readonly DirectionTelemetryReport EmptyReport = new DirectionTelemetryReport();
        public DirectionTelemetryReport GetTelemetry(TrafficDirection direction) => EmptyReport;
    }
}
