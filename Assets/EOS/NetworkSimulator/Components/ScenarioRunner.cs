using UnityEngine;

namespace NetworkSimulator
{
    // AI implementation: Plain C# state machine running all 5 automated scenarios with zero Task/closure GC.
    // Preset count invariants are validated once in Start() rather than every frame.
    internal sealed class ScenarioRunner
    {
        private readonly NetworkSimulationController _controller;
        private readonly System.Random _random = new System.Random();

        private NetworkScenarioConfigurationSO _config;
        private int _presetCount;
        private bool _isRunning;
        private float _elapsed;
        private float _nextStepTime;
        private int _cycleIndex;
        private bool _unstableDegraded;

        public bool IsRunning => _isRunning;

        public ScenarioRunner(NetworkSimulationController controller)
        {
            _controller = controller;
        }

        public void Start(NetworkScenarioConfigurationSO config)
        {
            if (config == null || config.ScenarioType == NetworkScenarioType.None)
            {
                Stop();
                return;
            }

            _presetCount = config.PresetCount;
            bool requiresPresets =
                config.ScenarioType == NetworkScenarioType.ConnectionsCycle ||
                config.ScenarioType == NetworkScenarioType.RandomConnectionsSwap ||
                config.ScenarioType == NetworkScenarioType.UnstableConnection;

            if (requiresPresets && _presetCount == 0)
            {
                Stop();
                return;
            }

            _config = config;
            _isRunning = true;
            _elapsed = 0f;
            _nextStepTime = 0f;
            _cycleIndex = 0;
            _unstableDegraded = false;
        }

        public void Stop()
        {
            _isRunning = false;
            _elapsed = 0f;
            _nextStepTime = 0f;
        }

        public void Tick(float unscaledDt)
        {
            if (!_isRunning)
            {
                return;
            }

            _elapsed += unscaledDt;

            switch (_config.ScenarioType)
            {
                case NetworkScenarioType.ConnectionsCycle:
                    TickConnectionsCycle();
                    break;
                case NetworkScenarioType.RandomConnectionsSwap:
                    TickRandomSwap();
                    break;
                case NetworkScenarioType.UnstableConnection:
                    TickUnstableConnection();
                    break;
                case NetworkScenarioType.CurveDriven:
                    TickCurveDriven();
                    break;
                case NetworkScenarioType.AutomatedLagSpike:
                    TickAutomatedLagSpike();
                    break;
                default:
                    Stop();
                    break;
            }
        }

        private void TickConnectionsCycle()
        {
            if (_elapsed < _nextStepTime)
            {
                return;
            }

            _controller.ApplyPreset(_config.GetPreset(_cycleIndex));
            _cycleIndex = (_cycleIndex + 1) % _presetCount;
            _nextStepTime = _elapsed + (_config.ChangeIntervalMs * 0.001f);
        }

        private void TickRandomSwap()
        {
            if (_elapsed < _nextStepTime)
            {
                return;
            }

            int nextIndex = _random.Next(0, _presetCount);
            _controller.ApplyPreset(_config.GetPreset(nextIndex));
            _nextStepTime = _elapsed + (_config.ChangeIntervalMs * 0.001f);
        }

        private void TickUnstableConnection()
        {
            if (_elapsed < _nextStepTime)
            {
                return;
            }

            int index = (!_unstableDegraded || _presetCount == 1) ? 0 : _random.Next(1, _presetCount);
            _controller.ApplyPreset(_config.GetPreset(index));

            _unstableDegraded = !_unstableDegraded;
            float baseSec = _config.ChangeIntervalMs * 0.001f;
            float jitterSec = _config.UnstableIntervalJitterMs > 0
                ? (float)((_random.NextDouble() * 2.0 - 1.0) * (_config.UnstableIntervalJitterMs * 0.001))
                : 0f;
            _nextStepTime = _elapsed + Mathf.Max(0.1f, baseSec + jitterSec);
        }

        private void TickCurveDriven()
        {
            float duration = _config.CurveDurationSeconds;
            float normalizedTime;

            if (_config.LoopCurve)
            {
                normalizedTime = (_elapsed % duration) / duration;
            }
            else
            {
                normalizedTime = Mathf.Clamp01(_elapsed / duration);
                if (_elapsed >= duration)
                {
                    Stop();
                }
            }

            DirectionalProfile uplink = _controller.GetProfile(TrafficDirection.Uplink);
            uplink.PacketDelayMs = Mathf.Max(0, Mathf.RoundToInt(_config.DelayMsCurve.Evaluate(normalizedTime)));
            uplink.PacketJitterMs = Mathf.Max(0, Mathf.RoundToInt(_config.JitterMsCurve.Evaluate(normalizedTime)));
            uplink.PacketLossPercent = Mathf.Clamp(_config.LossPercentCurve.Evaluate(normalizedTime), 0f, 100f);
            uplink.BitrateCapKbps = Mathf.Max(0, Mathf.RoundToInt(_config.BitrateCapKbpsCurve.Evaluate(normalizedTime)));

            _controller.SetProfile(TrafficDirection.Uplink, in uplink);
            if (!_controller.IsAsymmetric)
            {
                _controller.SetProfile(TrafficDirection.Downlink, in uplink);
            }
        }

        private void TickAutomatedLagSpike()
        {
            if (_elapsed < _nextStepTime)
            {
                return;
            }

            _controller.TriggerLagSpike(_config.SpikeDurationMs, _config.SpikeLatencyMs);
            _nextStepTime = _elapsed + (_config.SpikeIntervalMs * 0.001f);
        }
    }
}
