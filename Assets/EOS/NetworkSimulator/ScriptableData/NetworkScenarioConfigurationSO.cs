using System.Collections.Generic;
using UnityEngine;

namespace NetworkSimulator
{
    // Single ScriptableObject configuring all 5 automated network scenarios from the spec.
    [CreateAssetMenu(fileName = "NetworkScenarioConfiguration", menuName = "Network Simulator/Network Scenario Configuration")]
    public sealed class NetworkScenarioConfigurationSO : ScriptableObject
    {
        [Header("Scenario Mode")]
        [SerializeField] private NetworkScenarioType scenarioType = NetworkScenarioType.ConnectionsCycle;

        [Header("Preset Cycling / Random Swap / Unstable Connection")]
        [Tooltip("Used by ConnectionsCycle, RandomConnectionsSwap, and UnstableConnection (index 0 = baseline, others = degraded).")]
        [SerializeField] private List<NetworkProfilePresetSO> presets = new List<NetworkProfilePresetSO>();
        [SerializeField, Min(100)] private int changeIntervalMs = 5000;
        [SerializeField, Min(0)] private int unstableIntervalJitterMs = 1500;

        [Header("Curve-Driven Parameters")]
        [SerializeField, Min(0.5f)] private float curveDurationSeconds = 20f;
        [SerializeField] private bool loopCurve = true;
        [SerializeField] private AnimationCurve delayMsCurve = AnimationCurve.Linear(0f, 20f, 1f, 250f);
        [SerializeField] private AnimationCurve jitterMsCurve = AnimationCurve.Linear(0f, 5f, 1f, 60f);
        [SerializeField] private AnimationCurve lossPercentCurve = AnimationCurve.Linear(0f, 0f, 1f, 10f);
        [SerializeField] private AnimationCurve bitrateCapKbpsCurve = AnimationCurve.Constant(0f, 1f, 0f);

        [Header("Automated Lag Spike")]
        [SerializeField, Min(250)] private int spikeIntervalMs = 6000;
        [SerializeField, Min(50)] private int spikeDurationMs = 1200;
        [SerializeField, Min(0)] private int spikeLatencyMs = 450;

        public NetworkScenarioType ScenarioType => scenarioType;
        public int PresetCount => presets.Count;
        public int ChangeIntervalMs => changeIntervalMs;
        public int UnstableIntervalJitterMs => unstableIntervalJitterMs;
        public float CurveDurationSeconds => curveDurationSeconds;
        public bool LoopCurve => loopCurve;
        public AnimationCurve DelayMsCurve => delayMsCurve;
        public AnimationCurve JitterMsCurve => jitterMsCurve;
        public AnimationCurve LossPercentCurve => lossPercentCurve;
        public AnimationCurve BitrateCapKbpsCurve => bitrateCapKbpsCurve;
        public int SpikeIntervalMs => spikeIntervalMs;
        public int SpikeDurationMs => spikeDurationMs;
        public int SpikeLatencyMs => spikeLatencyMs;

        public NetworkProfilePresetSO GetPreset(int index) =>
            (uint)index < (uint)presets.Count ? presets[index] : null;

        private void OnValidate()
        {
            if (changeIntervalMs < 100) changeIntervalMs = 100;
            if (unstableIntervalJitterMs < 0) unstableIntervalJitterMs = 0;
            if (curveDurationSeconds < 0.5f) curveDurationSeconds = 0.5f;
            if (spikeIntervalMs < 250) spikeIntervalMs = 250;
            if (spikeDurationMs < 50) spikeDurationMs = 50;
            if (spikeLatencyMs < 0) spikeLatencyMs = 0;
        }
    }
}
