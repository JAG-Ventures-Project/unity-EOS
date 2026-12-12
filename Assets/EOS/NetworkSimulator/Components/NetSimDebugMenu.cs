using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using EOS.Core;
using EOS.P2P;
using Epic.OnlineServices;
using Epic.OnlineServices.P2P;
using Mirror;
using UnityEngine;

namespace NetworkSimulator
{
    // AI implementation: Standalone bottom-left IMGUI Gizmos Debug Menu (Editor & Builds),
    // styled after PlayerDebugMenu (tabs, foldouts, [-] [value] [+] steppers, collapsed corner pill)
    // and NetworkTransformGizmos Diagnostics (steel-blue headers, per-direction wire/interval/integrity stats,
    // full EOS.Test.Analytics readouts, and one line per remote player ping).
    [DisallowMultipleComponent]
    public sealed class NetSimDebugMenu : MonoBehaviour
    {
        private enum DebugMenuTab : byte
        {
            Simulator = 0,
            Diagnostics = 1
        }

        // Small value-type entry (16 bytes <= 32-byte struct threshold per design_patterns.md §2.6).
        private readonly struct RemotePingEntry
        {
            public readonly int ConnectionId;
            public readonly int PingMs;
            public readonly string DisplayName;

            public RemotePingEntry(int connectionId, int pingMs, string displayName)
            {
                ConnectionId = connectionId;
                PingMs = pingMs;
                DisplayName = displayName;
            }
        }

        private const float PanelWidth = 376f;
        private const float Margin = 12f;
        private const float HeaderHeight = 24f;
        private const float TabBarHeight = 22f;
        private const float Pad = 8f;
        private const float RowHeight = 20f;
        private const float RowSpacing = 3f;
        private const float SectionHeaderHeight = 20f;
        private const float DiagLineHeight = 16f;
        private const float CollapsedPillWidth = 148f;
        private const float CollapsedPillHeight = 26f;

        private const int DefaultManualSpikeDurationMs = 1500;
        private const int DefaultManualSpikeLatencyMs = 400;

        private static NetSimDebugMenu _instance;
        private static Rect _lastMenuGuiRect;

        [Header("Optional Reference (Auto-Resolves NetworkSimulator.ActiveApi If Empty)")]
        [SerializeField] private NetworkSimulator networkSimulator;

        [Header("Initial Menu State")]
        [SerializeField] private bool startCollapsed;

        // Menu state
        private DebugMenuTab _activeTab = DebugMenuTab.Simulator;
        private TrafficDirection _editingDirection = TrafficDirection.Uplink;
        private bool _isCollapsed;
        private bool _showPresetsSection = true;
        private bool _showProfileSection = true;
        private bool _showScenarioSection = true;
        private Vector2 _scrollPos;
        private string _statusToast;
        private double _statusToastUntil;
        private string _newCustomPresetName = "Custom 1";

        // Per-field text buffers for numeric steppers (matches PlayerDebugMenu)
        private readonly Dictionary<string, string> _fieldBuffers = new Dictionary<string, string>(12);
        private readonly StringBuilder _sb = new StringBuilder(192);

        // Decoupled live Mirror message, raw data payload, & Transport wire telemetry
        private readonly LiveTelemetryCollector _mirrorTelemetry = new LiveTelemetryCollector();
        private readonly LiveTelemetryCollector _payloadTelemetry = new LiveTelemetryCollector();
        private readonly LiveTelemetryCollector _wireTelemetry = new LiveTelemetryCollector();
        private Transport _hookedTransport;
        private bool _wasNetActive;

        // Self-contained Mirror + EOS diagnostics (zero dependency on EOS.Test.Analytics)
        private const float EosRoutePollIntervalSec = 2.0f;
        private const float PingRefreshIntervalSec = 0.5f;

        private readonly List<RemotePingEntry> _remotePings = new List<RemotePingEntry>(8);
        private float _eosPollTimer = EosRoutePollIntervalSec;
        private float _pingRefreshTimer = PingRefreshIntervalSec;
        private string _cachedNatType = "Unknown";
        private ulong _eosIncomingQueued;
        private ulong _eosOutgoingQueued;
        private float _avgRemoteClientRttMs;

        // Cached IMGUI textures & styles
        private Texture2D _panelBgTex;
        private Texture2D _headerBgTex;
        private Texture2D _sectionBgTex;
        private Texture2D _activeBtnTex;
        private Texture2D _onBtnTex;
        private Texture2D _dangerBtnTex;

        private GUIStyle _panelBoxStyle;
        private GUIStyle _headerStyle;
        private GUIStyle _badgeStyle;
        private GUIStyle _sectionButtonStyle;
        private GUIStyle _diagHeaderStyle;
        private GUIStyle _labelStyle;
        private GUIStyle _fieldLabelStyle;
        private GUIStyle _mutedStyle;
        private GUIStyle _buttonStyle;
        private GUIStyle _activeButtonStyle;
        private GUIStyle _onButtonStyle;
        private GUIStyle _dangerButtonStyle;
        private GUIStyle _textFieldStyle;
        private GUIStyle _toastStyle;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStaticState()
        {
            _instance = null;
            _lastMenuGuiRect = Rect.zero;
        }

        public static bool IsScreenPointOverMenu(Vector2 screenPosition)
        {
            if (_instance == null || !_instance.isActiveAndEnabled)
            {
                return false;
            }

            Vector2 guiPos = new Vector2(screenPosition.x, Screen.height - screenPosition.y);
            return _lastMenuGuiRect.Contains(guiPos);
        }

        private INetworkSimulatorApi Api => networkSimulator != null
            ? networkSimulator
            : NetworkSimulator.ActiveApi;

#if UNITY_EDITOR
        private void OnValidate()
        {
            TryGetComponent(out networkSimulator);
        }
#endif

        private void Awake()
        {
            if (_instance != null && _instance != this)
            {
                Destroy(gameObject);
                return;
            }

            _instance = this;
            _isCollapsed = startCollapsed;
        }

        private void OnEnable()
        {
            HookNetworkEvents();
            if (!_isCollapsed)
            {
                QueryEosRouteStatus();
                RefreshRemotePings();
            }
        }

        private void OnDisable()
        {
            UnhookNetworkEvents();
            _remotePings.Clear();
            _lastMenuGuiRect = Rect.zero;
        }

        private void OnDestroy()
        {
            if (_instance == this)
            {
                _instance = null;
                _lastMenuGuiRect = Rect.zero;
            }

            DestroyTexture(ref _panelBgTex);
            DestroyTexture(ref _headerBgTex);
            DestroyTexture(ref _sectionBgTex);
            DestroyTexture(ref _activeBtnTex);
            DestroyTexture(ref _onBtnTex);
            DestroyTexture(ref _dangerBtnTex);
        }

        private void Update()
        {
            bool netActive = NetworkServer.active || NetworkClient.active;
            if (_hookedTransport != Transport.active || (netActive && !_wasNetActive))
            {
                HookTransport(forceRebind: true);
            }
            _wasNetActive = netActive;

            float dt = Time.unscaledDeltaTime;
            _mirrorTelemetry.Tick(dt);
            _payloadTelemetry.Tick(dt);
            _wireTelemetry.Tick(dt);

            if (_isCollapsed)
            {
                return;
            }

            _pingRefreshTimer += dt;
            if (_pingRefreshTimer >= PingRefreshIntervalSec)
            {
                _pingRefreshTimer = 0f;
                RefreshRemotePings();
            }

            _eosPollTimer += dt;
            if (_eosPollTimer >= EosRoutePollIntervalSec)
            {
                _eosPollTimer = 0f;
                QueryEosRouteStatus();
            }
        }

        private void OnGUI()
        {
            EnsureStyles();

            if (_isCollapsed)
            {
                Rect pillRect = new Rect(
                    Margin,
                    Screen.height - CollapsedPillHeight - Margin,
                    CollapsedPillWidth,
                    CollapsedPillHeight);

                _lastMenuGuiRect = pillRect;

                if (GUI.Button(pillRect, "[+] Network Sim", _buttonStyle))
                {
                    _isCollapsed = false;
                    QueryEosRouteStatus();
                    RefreshRemotePings();
                }

                return;
            }

            INetworkSimulatorApi api = Api;
            bool hasToast = !string.IsNullOrEmpty(_statusToast) && Time.unscaledTimeAsDouble < _statusToastUntil;
            float contentHeight = CalculateContentHeight(api, hasToast);
            float maxPanelHeight = Mathf.Max(160f, Screen.height - Margin * 2f);
            float desiredPanelHeight = HeaderHeight + TabBarHeight + 8f + Pad + contentHeight;
            float panelHeight = Mathf.Min(desiredPanelHeight, maxPanelHeight);
            bool needsScroll = desiredPanelHeight > maxPanelHeight + 0.5f;

            // Bottom-left corner placement
            float panelX = Margin;
            float panelY = Mathf.Max(Margin, Screen.height - panelHeight - Margin);
            Rect panelRect = new Rect(panelX, panelY, PanelWidth, panelHeight);
            _lastMenuGuiRect = panelRect;

            GUI.Box(panelRect, GUIContent.none, _panelBoxStyle);
            GUI.DrawTexture(new Rect(panelX + 1f, panelY + 1f, PanelWidth - 2f, HeaderHeight), _headerBgTex);

            GUI.Label(new Rect(panelX + Pad, panelY + 3f, 118f, 18f), "NETWORK SIM", _headerStyle);
            string badge = _activeTab == DebugMenuTab.Simulator ? "[SIMULATOR]" : "[DIAGNOSTICS]";
            GUI.Label(new Rect(panelX + Pad + 98f, panelY + 3f, 120f, 18f), badge, _badgeStyle);

            if (GUI.Button(new Rect(panelX + PanelWidth - 30f, panelY + 3f, 22f, 18f), "–", _buttonStyle))
            {
                GUI.FocusControl(null);
                _isCollapsed = true;
                return;
            }

            // Tab bar: [Simulator] | [Diagnostics]
            float tabY = panelY + HeaderHeight + 4f;
            const float tabGap = 4f;
            float tabW = (PanelWidth - Pad * 2f - tabGap) * 0.5f;

            if (GUI.Button(
                new Rect(panelX + Pad, tabY, tabW, TabBarHeight),
                "Simulator",
                _activeTab == DebugMenuTab.Simulator ? _activeButtonStyle : _buttonStyle))
            {
                if (_activeTab != DebugMenuTab.Simulator)
                {
                    GUI.FocusControl(null);
                    _activeTab = DebugMenuTab.Simulator;
                    _scrollPos = Vector2.zero;
                }
            }

            if (GUI.Button(
                new Rect(panelX + Pad + tabW + tabGap, tabY, tabW, TabBarHeight),
                "Diagnostics",
                _activeTab == DebugMenuTab.Diagnostics ? _activeButtonStyle : _buttonStyle))
            {
                if (_activeTab != DebugMenuTab.Diagnostics)
                {
                    GUI.FocusControl(null);
                    _activeTab = DebugMenuTab.Diagnostics;
                    _scrollPos = Vector2.zero;
                    QueryEosRouteStatus();
                    RefreshRemotePings();
                }
            }

            float topOffset = HeaderHeight + TabBarHeight + 8f;
            Rect viewportRect = new Rect(
                panelX + Pad,
                panelY + topOffset,
                PanelWidth - Pad * 2f,
                panelHeight - topOffset - Pad * 0.5f);

            float innerWidth = needsScroll ? viewportRect.width - 16f : viewportRect.width;
            Rect contentRect = new Rect(0f, 0f, innerWidth, contentHeight);

            if (needsScroll)
            {
                _scrollPos = GUI.BeginScrollView(viewportRect, _scrollPos, contentRect, false, true);
                DrawPanelContents(api, innerWidth, hasToast);
                GUI.EndScrollView();
            }
            else
            {
                GUI.BeginGroup(viewportRect);
                DrawPanelContents(api, innerWidth, hasToast);
                GUI.EndGroup();
            }
        }

        private float CalculateContentHeight(INetworkSimulatorApi api, bool hasToast)
        {
            float h = _activeTab == DebugMenuTab.Simulator
                ? CalculateSimulatorTabHeight(api)
                : CalculateDiagnosticsTabHeight();

            if (hasToast)
            {
                h += 18f;
            }

            return h + 4f;
        }

        private float CalculateSimulatorTabHeight(INetworkSimulatorApi api)
        {
            float h = 0f;

            // Live 4-line summary + Quick action row
            h += 17f * 4f + 4f;
            h += 22f + 6f;

            // Presets section
            h += SectionHeaderHeight + RowSpacing;
            if (_showPresetsSection)
            {
                int presetCount = api.PresetCount;
                if (presetCount > 0)
                {
                    int rows = (presetCount + 1) / 2;
                    h += rows * (RowHeight + RowSpacing);
                }
                else
                {
                    h += 17f;
                }
                h += RowHeight + RowSpacing + 4f; // Custom preset name + Save / Del row
            }

            // Profile parameters section
            h += SectionHeaderHeight + RowSpacing;
            if (_showProfileSection)
            {
                h += RowHeight + RowSpacing; // Asymmetric toggle
                if (api.IsAsymmetric)
                {
                    h += RowHeight + RowSpacing; // Direction tabs
                }
                int geRows = api.GetActiveProfile(_editingDirection).GilbertElliottEnabled ? 5 : 1;
                h += (7 + geRows) * (RowHeight + RowSpacing) + 4f; // 6 numeric rows + GE toggle (+ 4 GE rows) + Blackhole toggle
            }

            // Scenario section
            h += SectionHeaderHeight + RowSpacing;
            if (_showScenarioSection)
            {
                h += (RowHeight + RowSpacing) + 4f; // Run/Stop + Clear row
                NetworkScenarioConfigurationSO scen = api.ActiveScenarioConfig;
                if (scen == null)
                {
                    h += DiagLineHeight + 4f;
                }
                else
                {
                    h += DiagLineHeight; // Mode line
                    if (api.IsScenarioRunning)
                    {
                        h += DiagLineHeight * 2f; // Playing + Next lines
                    }
                    if (scen.PresetCount > 0)
                    {
                        h += DiagLineHeight * (scen.PresetCount + 1); // Header + preset list
                    }
                    h += 4f;
                }
            }

            return h;
        }

        private float CalculateDiagnosticsTabHeight()
        {
            float h = 0f;
            // Reset Stats button row
            h += RowHeight + 6f;
            // Uplink block: header + 5 lines (Final Size, Orig Data, Freq, Interval, BW) + spacing
            h += 18f + DiagLineHeight * 5f + 6f;
            // Downlink & EOS Wire block: header + 7 lines (Final Size, Orig Data, Freq, Interval, BW, Wire RX, EOS Wire) + spacing
            h += 18f + DiagLineHeight * 7f + 6f;
            // Latency, Diagnostics & Integrity block: header + 3 lines + spacing
            h += 18f + DiagLineHeight * 3f + 6f;
            // Player Pings block: header + at least 1 row (or 1 per remote player)
            int pingRows = _remotePings.Count > 0 ? _remotePings.Count : 1;
            h += 18f + DiagLineHeight * pingRows + 6f;
            return h;
        }

        private void DrawPanelContents(INetworkSimulatorApi api, float width, bool hasToast)
        {
            float y = 0f;

            if (_activeTab == DebugMenuTab.Simulator)
            {
                DrawSimulatorTab(api, ref y, width);
            }
            else
            {
                DrawDiagnosticsTab(api, ref y, width);
            }

            if (hasToast)
            {
                GUI.Label(new Rect(2f, y, width, 18f), _statusToast, _toastStyle);
            }
        }

        // ==================== TAB 1: SIMULATOR (Attachment 2 Style) ====================
        private void DrawSimulatorTab(INetworkSimulatorApi api, ref float y, float width)
        {
            DirectionTelemetryReport simUp = api.GetTelemetry(TrafficDirection.Uplink);
            DirectionTelemetryReport simDn = api.GetTelemetry(TrafficDirection.Downlink);
            DirectionTelemetryReport msgUp = _mirrorTelemetry.GetReport(TrafficDirection.Uplink);
            DirectionTelemetryReport msgDn = _mirrorTelemetry.GetReport(TrafficDirection.Downlink);
            float upKBps = simUp.TotalPackets > 0 ? simUp.CurrentKBps : msgUp.CurrentKBps;
            float dnKBps = simDn.TotalPackets > 0 ? simDn.CurrentKBps : msgDn.CurrentKBps;

            string activePresetName;
            if (api.IsScenarioRunning && api.ActiveScenarioConfig != null && api.ScenarioCurrentPresetIndex >= 0)
            {
                NetworkProfilePresetSO scenPreset = api.ActiveScenarioConfig.GetPreset(api.ScenarioCurrentPresetIndex);
                activePresetName = scenPreset != null ? scenPreset.PresetName : "Scenario";
            }
            else if (api.ActivePresetIndex >= 0 && api.ActivePresetIndex < api.PresetCount)
            {
                activePresetName = api.GetPresetName(api.ActivePresetIndex);
            }
            else
            {
                activePresetName = "Custom";
            }

            _sb.Clear();
            _sb.Append("Preset   : <b>").Append(activePresetName).Append("</b>");
            if (api.IsSimulatedDisconnected) _sb.Append("  <color=#FF6B6B>[DISCONNECTED]</color>");
            else if (Transport.active != null && !(Transport.active is NetworkSimulatorTransport))
                _sb.Append("  <color=#FF6B6B>[TRANSPORT NOT WRAPPED]</color>");
            GUI.Label(new Rect(0f, y, width, 17f), _sb.ToString(), _labelStyle);
            y += 17f;

            _sb.Clear();
            _sb.Append("Ping Comp: Base <b>").Append(Mathf.RoundToInt(api.EstimatedBaseRttMs))
               .Append(" ms</b> + Sim <b>+").Append(api.AddedRttDelayMs)
               .Append(" ms</b> = <b>").Append(Mathf.RoundToInt(api.EstimatedBaseRttMs) + api.AddedRttDelayMs).Append(" ms</b>");
            GUI.Label(new Rect(0f, y, width, 17f), _sb.ToString(), _labelStyle);
            y += 17f;

            _sb.Clear();
            _sb.Append("Uplink   : <b>+").Append(simUp.EffectiveDelayMs).Append(" ms</b> | ")
               .Append(upKBps.ToString("0.00", CultureInfo.InvariantCulture)).Append(" KB/s | drop ").Append(simUp.DroppedPackets);
            GUI.Label(new Rect(0f, y, width, 17f), _sb.ToString(), _labelStyle);
            y += 17f;

            _sb.Clear();
            _sb.Append("Downlink : <b>+").Append(simDn.EffectiveDelayMs).Append(" ms</b> | ")
               .Append(dnKBps.ToString("0.00", CultureInfo.InvariantCulture)).Append(" KB/s | drop ").Append(simDn.DroppedPackets);
            GUI.Label(new Rect(0f, y, width, 17f), _sb.ToString(), _labelStyle);
            y += 17f + 4f;

            // Quick Actions: Sim ON/OFF | Disconnect/Reconnect | Lag Spike
            const float gap = 4f;
            float btnW = (width - gap * 2f) / 3f;

            bool simOn = api.IsSimulationEnabled;
            if (GUI.Button(new Rect(0f, y, btnW, 22f), simOn ? "Sim: ON" : "Sim: OFF", simOn ? _onButtonStyle : _buttonStyle))
            {
                api.IsSimulationEnabled = !simOn;
                ShowToast(api.IsSimulationEnabled ? "Simulation enabled" : "Simulation bypassed");
            }

            bool isDisc = api.IsSimulatedDisconnected;
            if (GUI.Button(
                new Rect(btnW + gap, y, btnW, 22f),
                isDisc ? "Reconnect" : "Disconnect",
                isDisc ? _onButtonStyle : _dangerButtonStyle))
            {
                if (isDisc)
                {
                    api.SimulateReconnect();
                    ShowToast("Simulated reconnect");
                }
                else
                {
                    api.SimulateDisconnect();
                    ShowToast("Simulated disconnect");
                }
            }

            if (GUI.Button(new Rect((btnW + gap) * 2f, y, btnW, 22f), "Lag Spike", _buttonStyle))
            {
                api.TriggerLagSpike(DefaultManualSpikeDurationMs, DefaultManualSpikeLatencyMs);
                ShowToast("Lag spike (+400 ms / 1.5s)");
            }

            y += 22f + 6f;

            // --- Presets Foldout ---
            if (DrawFoldoutHeader(ref y, width, "Presets", _showPresetsSection))
            {
                _showPresetsSection = !_showPresetsSection;
            }

            if (_showPresetsSection)
            {
                int presetCount = api.PresetCount;
                if (presetCount == 0)
                {
                    GUI.Label(new Rect(4f, y, width - 4f, 17f), "No ProfilesPresetLibrary assigned.", _mutedStyle);
                    y += 17f + 4f;
                }
                else
                {
                    const int cols = 2;
                    const float pGap = 3f;
                    float pW = (width - pGap * (cols - 1)) / cols;
                    int activeIdx = api.ActivePresetIndex;

                    for (int i = 0; i < presetCount; i++)
                    {
                        int row = i / cols;
                        int col = i % cols;
                        Rect r = new Rect(col * (pW + pGap), y + row * (RowHeight + RowSpacing), pW, RowHeight);
                        GUIStyle style = i == activeIdx ? _activeButtonStyle : _buttonStyle;
                        string label = api.IsCustomPreset(i) ? "* " + api.GetPresetName(i) : api.GetPresetName(i);
                        if (GUI.Button(r, label, style))
                        {
                            GUI.FocusControl(null);
                            _fieldBuffers.Clear();
                            api.SwapPreset(i);
                            if (api.IsCustomPreset(i))
                            {
                                _newCustomPresetName = api.GetPresetName(i);
                            }
                            ShowToast("Preset: " + api.GetPresetName(i));
                        }
                    }

                    int totalRows = (presetCount + cols - 1) / cols;
                    y += totalRows * (RowHeight + RowSpacing);
                }

                // In-game Custom Preset Create / Overwrite / Delete row
                const float saveBtnW = 54f;
                const float delBtnW = 42f;
                const float cGap = 3f;
                float nameFieldW = width - saveBtnW - delBtnW - cGap * 2f;

                GUI.SetNextControlName("NSM_CustomPresetName");
                _newCustomPresetName = GUI.TextField(new Rect(0f, y, nameFieldW, RowHeight), _newCustomPresetName, 28, _textFieldStyle);

                if (GUI.Button(new Rect(nameFieldW + cGap, y, saveBtnW, RowHeight), "Save", _onButtonStyle))
                {
                    GUI.FocusControl(null);
                    int savedIdx = api.CreateCustomPreset(_newCustomPresetName);
                    if (savedIdx >= 0)
                    {
                        string savedName = api.GetPresetName(savedIdx);
                        _newCustomPresetName = savedName;
                        ShowToast("Saved custom: " + savedName);
                    }
                }

                bool canDelete = api.IsCustomPreset(api.ActivePresetIndex);
                bool prevEnabled = GUI.enabled;
                GUI.enabled = canDelete;
                if (GUI.Button(new Rect(nameFieldW + cGap + saveBtnW + cGap, y, delBtnW, RowHeight), "Del", canDelete ? _dangerButtonStyle : _buttonStyle))
                {
                    GUI.FocusControl(null);
                    string deletedName = api.GetPresetName(api.ActivePresetIndex);
                    if (api.DeleteCustomPreset(api.ActivePresetIndex))
                    {
                        ShowToast("Deleted: " + deletedName);
                    }
                }
                GUI.enabled = prevEnabled;

                y += RowHeight + RowSpacing + 4f;
            }

            // --- Profile Parameters Foldout ---
            if (DrawFoldoutHeader(ref y, width, "Impairment Profile", _showProfileSection))
            {
                _showProfileSection = !_showProfileSection;
            }

            if (_showProfileSection)
            {
                bool asym = api.IsAsymmetric;
                if (DrawToggleRow(ref y, width, "Asymmetric Up / Dn", ref asym, dangerWhenOn: false))
                {
                    GUI.FocusControl(null);
                    _fieldBuffers.Clear();
                    api.IsAsymmetric = asym;
                    if (!asym)
                    {
                        _editingDirection = TrafficDirection.Uplink;
                    }
                }

                if (api.IsAsymmetric)
                {
                    float halfW = (width - 4f) * 0.5f;
                    if (GUI.Button(new Rect(0f, y, halfW, RowHeight), "Uplink (Out)",
                        _editingDirection == TrafficDirection.Uplink ? _activeButtonStyle : _buttonStyle))
                    {
                        GUI.FocusControl(null);
                        _fieldBuffers.Clear();
                        _editingDirection = TrafficDirection.Uplink;
                    }

                    if (GUI.Button(new Rect(halfW + 4f, y, halfW, RowHeight), "Downlink (In)",
                        _editingDirection == TrafficDirection.Downlink ? _activeButtonStyle : _buttonStyle))
                    {
                        GUI.FocusControl(null);
                        _fieldBuffers.Clear();
                        _editingDirection = TrafficDirection.Downlink;
                    }

                    y += RowHeight + RowSpacing;
                }

                DirectionalProfile profile = api.GetActiveProfile(_editingDirection);
                string dirKey = _editingDirection == TrafficDirection.Uplink ? "U_" : "D_";
                bool changed = false;

                changed |= DrawIntRow(ref y, width, dirKey + "Delay", "Delay (ms)", ref profile.PacketDelayMs, 0, 5000, 10);
                changed |= DrawIntRow(ref y, width, dirKey + "Jitter", "Jitter (ms)", ref profile.PacketJitterMs, 0, 1000, 5);
                changed |= DrawFloatRow(ref y, width, dirKey + "LossPct", "Loss (%)", ref profile.PacketLossPercent, 0f, 100f, 1f);
                changed |= DrawIntRow(ref y, width, dirKey + "LossInt", "Loss N-th", ref profile.PacketLossInterval, 0, 100, 1);

                changed |= DrawToggleRow(ref y, width, "Gilbert-Elliott", ref profile.GilbertElliottEnabled, dangerWhenOn: false);
                if (profile.GilbertElliottEnabled)
                {
                    changed |= DrawFloatRow(ref y, width, dirKey + "GeP", "GE p (G->B)", ref profile.GoodToBadProb, 0f, 1f, 0.005f);
                    changed |= DrawFloatRow(ref y, width, dirKey + "GeR", "GE r (B->G)", ref profile.BadToGoodProb, 0f, 1f, 0.05f);
                    changed |= DrawFloatRow(ref y, width, dirKey + "GeGood", "GE Good Loss", ref profile.GoodStateLoss, 0f, 1f, 0.005f);
                    changed |= DrawFloatRow(ref y, width, dirKey + "GeBad", "GE Bad Loss", ref profile.BadStateLoss, 0f, 1f, 0.05f);
                }

                changed |= DrawIntRow(ref y, width, dirKey + "Infl", "Inflation (B)", ref profile.PacketInflationBytes, 0, 4096, 64);
                changed |= DrawIntRow(ref y, width, dirKey + "Cap", "Bitrate (kbps)", ref profile.BitrateCapKbps, 0, 50000, 128);
                changed |= DrawToggleRow(ref y, width, "Blackhole", ref profile.BlackholeEnabled, dangerWhenOn: true);

                if (changed)
                {
                    api.SetActiveProfile(_editingDirection, in profile);
                }

                y += 4f;
            }

            // --- Scenario Foldout ---
            if (DrawFoldoutHeader(ref y, width, "Automated Scenario", _showScenarioSection))
            {
                _showScenarioSection = !_showScenarioSection;
            }

            if (_showScenarioSection)
            {
                bool running = api.IsScenarioRunning;
                float halfW = (width - 4f) * 0.5f;
                if (GUI.Button(
                    new Rect(0f, y, halfW, RowHeight),
                    running ? "Stop Scenario" : "Run Scenario",
                    running ? _dangerButtonStyle : _onButtonStyle))
                {
                    if (running)
                    {
                        api.StopScenario();
                        ShowToast("Scenario stopped");
                    }
                    else
                    {
                        api.StartActiveScenario();
                        ShowToast("Scenario started");
                    }
                }

                if (GUI.Button(new Rect(halfW + 4f, y, halfW, RowHeight), "Clear Impairment", _buttonStyle))
                {
                    GUI.FocusControl(null);
                    _fieldBuffers.Clear();
                    DirectionalProfile clean = default;
                    api.IsAsymmetric = false;
                    api.SetActiveProfile(TrafficDirection.Uplink, in clean);
                    ShowToast("Impairment cleared");
                }

                y += RowHeight + RowSpacing + 4f;

                NetworkScenarioConfigurationSO scen = api.ActiveScenarioConfig;
                if (scen == null)
                {
                    GUI.Label(new Rect(4f, y, width - 4f, DiagLineHeight), "No NetworkScenarioConfiguration assigned.", _mutedStyle);
                    y += DiagLineHeight + 4f;
                }
                else
                {
                    _sb.Clear();
                    _sb.Append("Mode    : <b>").Append(FormatScenarioType(scen.ScenarioType)).Append("</b>");
                    if (running) _sb.Append("  <color=#5CE67A>[RUNNING]</color>");
                    GUI.Label(new Rect(4f, y, width - 4f, DiagLineHeight), _sb.ToString(), _fieldLabelStyle);
                    y += DiagLineHeight;

                    int curIdx = api.ScenarioCurrentPresetIndex;
                    int nextIdx = api.ScenarioNextPresetIndex;

                    if (running)
                    {
                        NetworkProfilePresetSO curPreset = curIdx >= 0 ? scen.GetPreset(curIdx) : null;
                        NetworkProfilePresetSO nextPreset = nextIdx >= 0 ? scen.GetPreset(nextIdx) : null;

                        _sb.Clear();
                        _sb.Append("Playing : ");
                        if (curPreset != null)
                        {
                            _sb.Append("<color=#5CE67A><b>").Append(curPreset.PresetName).Append("</b></color>");
                        }
                        else
                        {
                            _sb.Append("<b>").Append(FormatScenarioType(scen.ScenarioType)).Append("</b>");
                        }
                        GUI.Label(new Rect(4f, y, width - 4f, DiagLineHeight), _sb.ToString(), _fieldLabelStyle);
                        y += DiagLineHeight;

                        _sb.Clear();
                        _sb.Append("Next    : ");
                        if (nextPreset != null)
                        {
                            _sb.Append("<color=#73D9FF><b>").Append(nextPreset.PresetName).Append("</b></color>")
                               .Append("  (").Append(api.ScenarioTimeToNextStepSec.ToString("0.0", CultureInfo.InvariantCulture)).Append("s)");
                        }
                        else
                        {
                            _sb.Append("in ").Append(api.ScenarioTimeToNextStepSec.ToString("0.0", CultureInfo.InvariantCulture)).Append('s');
                        }
                        GUI.Label(new Rect(4f, y, width - 4f, DiagLineHeight), _sb.ToString(), _fieldLabelStyle);
                        y += DiagLineHeight;
                    }

                    int scenPresetCount = scen.PresetCount;
                    if (scenPresetCount > 0)
                    {
                        _sb.Clear();
                        _sb.Append("Queue (").Append(scenPresetCount).Append(" presets):");
                        GUI.Label(new Rect(4f, y, width - 4f, DiagLineHeight), _sb.ToString(), _mutedStyle);
                        y += DiagLineHeight;

                        for (int i = 0; i < scenPresetCount; i++)
                        {
                            NetworkProfilePresetSO item = scen.GetPreset(i);
                            string itemName = item != null ? item.PresetName : "(Missing)";
                            bool isCurrent = running && i == curIdx;
                            bool isNext = running && i == nextIdx && i != curIdx;

                            _sb.Clear();
                            if (isCurrent)
                            {
                                _sb.Append("<color=#5CE67A>▶ ").Append(i + 1).Append(". <b>").Append(itemName).Append("</b> [PLAYING]</color>");
                            }
                            else if (isNext)
                            {
                                _sb.Append("<color=#73D9FF>→ ").Append(i + 1).Append(". ").Append(itemName).Append(" [NEXT]</color>");
                            }
                            else
                            {
                                _sb.Append("  ").Append(i + 1).Append(". ").Append(itemName);
                            }

                            GUI.Label(new Rect(4f, y, width - 4f, DiagLineHeight), _sb.ToString(), isCurrent || isNext ? _fieldLabelStyle : _mutedStyle);
                            y += DiagLineHeight;
                        }
                    }

                    y += 4f;
                }
            }
        }

        // ==================== TAB 2: DIAGNOSTICS (Attachment 1 Style) ====================
        private void DrawDiagnosticsTab(INetworkSimulatorApi api, ref float y, float width)
        {
            if (GUI.Button(new Rect(0f, y, width, RowHeight), "Reset Diagnostics Stats", _buttonStyle))
            {
                _mirrorTelemetry.Reset();
                _payloadTelemetry.Reset();
                _wireTelemetry.Reset();
                ShowToast("Diagnostics stats reset");
            }
            y += RowHeight + 6f;

            DirectionTelemetryReport simUp = api.GetTelemetry(TrafficDirection.Uplink);
            DirectionTelemetryReport simDn = api.GetTelemetry(TrafficDirection.Downlink);
            DirectionTelemetryReport msgUp = _mirrorTelemetry.GetReport(TrafficDirection.Uplink);
            DirectionTelemetryReport msgDn = _mirrorTelemetry.GetReport(TrafficDirection.Downlink);
            DirectionTelemetryReport payUp = _payloadTelemetry.GetReport(TrafficDirection.Uplink);
            DirectionTelemetryReport payDn = _payloadTelemetry.GetReport(TrafficDirection.Downlink);
            DirectionTelemetryReport wireRx = _wireTelemetry.GetReport(TrafficDirection.Downlink);

            // Prefer simulator pipeline packet stats when wire packets are flowing through it;
            // fall back seamlessly to Mirror NetworkDiagnostics (so solo Host / non-wrapped transports still update live).
            DirectionTelemetryReport up = simUp.TotalPackets > 0 ? simUp : msgUp;
            DirectionTelemetryReport dn = simDn.TotalPackets > 0 ? simDn : msgDn;

            // --- Block 1: Uplink (TX / Outbound) ---
            bool usingSimUp = simUp.TotalPackets > 0;
            GUI.Label(new Rect(0f, y, width, 18f), usingSimUp ? "UPLINK  (Wire Batch TX)" : "UPLINK  (Mirror Msg TX)", _diagHeaderStyle);
            y += 18f;

            _sb.Clear();
            _sb.Append("Final Size : <b>").Append(up.LastSizeBytes).Append(" B</b>  avg ")
               .Append(up.AvgSizeBytes.ToString("0.0", CultureInfo.InvariantCulture)).Append(" | ")
               .Append(up.MinSizeBytes).Append('-').Append(up.MaxSizeBytes).Append(" B");
            if (simUp.InflatedBytesPerSec > 0)
            {
                _sb.Append(" (infl +").Append(simUp.InflatedBytesPerSec).Append(" B/s)");
            }
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            float upOverheadAvg = Mathf.Max(0f, up.AvgSizeBytes - payUp.AvgSizeBytes);
            _sb.Clear();
            _sb.Append("Orig Data  : <b>").Append(payUp.LastSizeBytes).Append(" B</b>  avg ")
               .Append(payUp.AvgSizeBytes.ToString("0.0", CultureInfo.InvariantCulture)).Append(" | ")
               .Append(payUp.MinSizeBytes).Append('-').Append(payUp.MaxSizeBytes)
               .Append(" B  <color=#99A6B5>(hdr +").Append(upOverheadAvg.ToString("0.0", CultureInfo.InvariantCulture)).Append(" B)</color>");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            _sb.Clear();
            _sb.Append("Freq (TX)  : <b>").Append(up.PacketsPerSec.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" Hz</b> | tot ").Append(up.TotalPackets)
               .Append(" | drop ").Append(simUp.DroppedPackets)
               .Append(" | q ").Append(simUp.QueuedPackets);
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            _sb.Clear();
            _sb.Append("Interval   : avg ").Append(up.AvgIntervalMs.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" ms | jit ±").Append(up.IntervalJitterMs.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" | p95 ").Append(up.P95IntervalMs)
               .Append(" | max ").Append(up.MaxIntervalMs).Append(" ms");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            _sb.Clear();
            _sb.Append("Uplink BW  : <b>").Append(up.CurrentKBps.ToString("0.00", CultureInfo.InvariantCulture))
               .Append(" KB/s</b> (").Append(up.CurrentKbps.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" kbps) | avg ").Append(up.AvgKBps.ToString("0.00", CultureInfo.InvariantCulture))
               .Append(" | tot ").Append(up.TotalKB.ToString("0.0", CultureInfo.InvariantCulture)).Append(" KB");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight + 6f;

            // --- Block 2: Downlink (RX / Inbound) & EOS Wire ---
            bool usingSimDn = simDn.TotalPackets > 0;
            GUI.Label(new Rect(0f, y, width, 18f), usingSimDn ? "DOWNLINK (Wire Batch RX) & EOS" : "DOWNLINK & EOS WIRE", _diagHeaderStyle);
            y += 18f;

            _sb.Clear();
            _sb.Append("Final Size : <b>").Append(dn.LastSizeBytes).Append(" B</b>  avg ")
               .Append(dn.AvgSizeBytes.ToString("0.0", CultureInfo.InvariantCulture)).Append(" | ")
               .Append(dn.MinSizeBytes).Append('-').Append(dn.MaxSizeBytes).Append(" B");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            float dnOverheadAvg = Mathf.Max(0f, dn.AvgSizeBytes - payDn.AvgSizeBytes);
            _sb.Clear();
            _sb.Append("Orig Data  : <b>").Append(payDn.LastSizeBytes).Append(" B</b>  avg ")
               .Append(payDn.AvgSizeBytes.ToString("0.0", CultureInfo.InvariantCulture)).Append(" | ")
               .Append(payDn.MinSizeBytes).Append('-').Append(payDn.MaxSizeBytes)
               .Append(" B  <color=#99A6B5>(hdr +").Append(dnOverheadAvg.ToString("0.0", CultureInfo.InvariantCulture)).Append(" B)</color>");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            _sb.Clear();
            _sb.Append("Freq (RX)  : <b>").Append(dn.PacketsPerSec.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" Hz</b> | tot ").Append(dn.TotalPackets)
               .Append(" | drop ").Append(simDn.DroppedPackets)
               .Append(" | q ").Append(simDn.QueuedPackets);
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            _sb.Clear();
            _sb.Append("Interval   : avg ").Append(dn.AvgIntervalMs.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" ms | jit ±").Append(dn.IntervalJitterMs.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" | p95 ").Append(dn.P95IntervalMs)
               .Append(" | max ").Append(dn.MaxIntervalMs).Append(" ms");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            _sb.Clear();
            _sb.Append("Downlink BW: <b>").Append(dn.CurrentKBps.ToString("0.00", CultureInfo.InvariantCulture))
               .Append(" KB/s</b> (").Append(dn.CurrentKbps.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" kbps) | avg ").Append(dn.AvgKBps.ToString("0.00", CultureInfo.InvariantCulture))
               .Append(" | tot ").Append(dn.TotalKB.ToString("0.0", CultureInfo.InvariantCulture)).Append(" KB");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            _sb.Clear();
            _sb.Append("Wire RX    : ").Append(wireRx.PacketsPerSec.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" pkts/s | avg ").Append(wireRx.AvgSizeBytes.ToString("0", CultureInfo.InvariantCulture))
               .Append(" B | <b>").Append(wireRx.CurrentKBps.ToString("0.00", CultureInfo.InvariantCulture))
               .Append(" KB/s</b> | tot ").Append(wireRx.TotalKB.ToString("0.0", CultureInfo.InvariantCulture)).Append(" KB");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            int sendRate = NetworkServer.active
                ? NetworkServer.sendRate
                : (NetworkManager.singleton != null ? NetworkManager.singleton.sendRate : 0);
            _sb.Clear();
            _sb.Append("EOS Wire   : Q ").Append(_eosIncomingQueued)
               .Append(" in / ").Append(_eosOutgoingQueued)
               .Append(" out | NAT <b>").Append(_cachedNatType)
               .Append("</b> | Rate ").Append(sendRate).Append(" Hz");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight + 6f;

            // --- Block 3: Latency, Snapshot Buffer & Integrity (100% Native Mirror + Simulator) ---
            GUI.Label(new Rect(0f, y, width, 18f), "LATENCY, BUFFER & INTEGRITY", _diagHeaderStyle);
            y += 18f;

            bool isHost = NetworkServer.active;
            float rttMs = isHost
                ? _avgRemoteClientRttMs
                : (NetworkClient.isConnected ? Mathf.Max(0f, (float)(NetworkTime.rtt * 1000.0)) : 0f);
            float rttJitterMs = NetworkClient.isConnected ? Mathf.Max(0f, (float)(NetworkTime.rttVariance * 1000.0)) : 0f;
            float offsetMs = NetworkClient.isConnected ? (float)(NetworkTime.offset * 1000.0) : 0f;
            float bufferMs = (float)(NetworkClient.bufferTime * 1000.0);

            int totalDropped = simUp.DroppedPackets + simDn.DroppedPackets;
            int totalSimAttempted = simUp.TotalPackets + simDn.TotalPackets + totalDropped;
            float simLossPct = totalSimAttempted > 0 ? (totalDropped * 100f) / totalSimAttempted : 0f;

            string rttColor = GetMsColorHex(rttMs, 60f, 120f);
            string lossColor = simLossPct == 0f
                ? "#5CE67A"
                : (simLossPct < 2f ? "#FFD147" : "#FF6B6B");

            _sb.Clear();
            _sb.Append("Raw RTT    : <color=").Append(rttColor).Append("><b>")
               .Append(rttMs.ToString("0.0", CultureInfo.InvariantCulture)).Append(" ms</b></color>")
               .Append(" | Jit ±").Append(rttJitterMs.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" ms | Loss <color=").Append(lossColor).Append("><b>")
               .Append(simLossPct.ToString("0.0", CultureInfo.InvariantCulture)).Append("%</b></color>");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            _sb.Clear();
            _sb.Append("Buffer/Off : buf <b>").Append(bufferMs.ToString("0", CultureInfo.InvariantCulture))
               .Append(" ms</b> | Offset ").Append(offsetMs.ToString("0.0", CultureInfo.InvariantCulture))
               .Append(" ms | 1-Way ~").Append((rttMs * 0.5f).ToString("0.0", CultureInfo.InvariantCulture)).Append(" ms");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight;

            int totalStalls = up.StallCount + dn.StallCount;
            _sb.Clear();
            _sb.Append("Integrity  : stalls(>120ms) <b>").Append(totalStalls).Append("</b> | upBH ")
               .Append(simUp.IsBlackholed ? "<color=#FF6B6B><b>ON</b></color>" : "OFF")
               .Append(" | dnBH ").Append(simDn.IsBlackholed ? "<color=#FF6B6B><b>ON</b></color>" : "OFF");
            GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
            y += DiagLineHeight + 6f;

            // --- Block 4: Per-Player Pings (Native Mirror — No EOS.Test.Analytics Dependency) ---
            GUI.Label(new Rect(0f, y, width, 18f), isHost ? "PLAYER PINGS  (Per Remote Client)" : "CONNECTION PING", _diagHeaderStyle);
            y += 18f;

            if (_remotePings.Count == 0)
            {
                string emptyMsg = isHost
                    ? "Client RTT : Waiting for remote client to join..."
                    : "Client RTT : Offline (not connected)";
                GUI.Label(new Rect(0f, y, width, DiagLineHeight), emptyMsg, _mutedStyle);
                y += DiagLineHeight;
            }
            else
            {
                for (int i = 0; i < _remotePings.Count; i++)
                {
                    RemotePingEntry p = _remotePings[i];
                    string pColor = GetMsColorHex(p.PingMs, 60f, 120f);
                    _sb.Clear();
                    if (p.ConnectionId >= 0)
                    {
                        _sb.Append("• ").Append(p.DisplayName).Append(" (#").Append(p.ConnectionId).Append(") : <color=")
                           .Append(pColor).Append("><b>").Append(p.PingMs).Append(" ms</b></color>");
                    }
                    else
                    {
                        _sb.Append("• ").Append(p.DisplayName).Append(" : <color=")
                           .Append(pColor).Append("><b>").Append(p.PingMs).Append(" ms</b></color>")
                           .Append("  (1-Way ~").Append((p.PingMs * 0.5f).ToString("0.0", CultureInfo.InvariantCulture)).Append(" ms)");
                    }
                    GUI.Label(new Rect(0f, y, width, DiagLineHeight), _sb.ToString(), _labelStyle);
                    y += DiagLineHeight;
                }
            }
        }

        // ==================== Mirror & Transport Event Hooks ====================
        private void HookNetworkEvents()
        {
            NetworkDiagnostics.OutMessageEvent -= OnMirrorMessageOut;
            NetworkDiagnostics.InMessageEvent -= OnMirrorMessageIn;
            NetworkDiagnostics.OutMessageEvent += OnMirrorMessageOut;
            NetworkDiagnostics.InMessageEvent += OnMirrorMessageIn;
            HookTransport();
        }

        private void UnhookNetworkEvents()
        {
            NetworkDiagnostics.OutMessageEvent -= OnMirrorMessageOut;
            NetworkDiagnostics.InMessageEvent -= OnMirrorMessageIn;

            if (_hookedTransport != null)
            {
                _hookedTransport.OnClientDataReceived -= OnTransportClientDataReceived;
                _hookedTransport.OnServerDataReceived -= OnTransportServerDataReceived;
                _hookedTransport.OnClientDataSent -= OnTransportClientDataSent;
                _hookedTransport.OnServerDataSent -= OnTransportServerDataSent;
                _hookedTransport = null;
            }
        }

        private void HookTransport(bool forceRebind = false)
        {
            Transport active = Transport.active;
            if (!forceRebind && active == _hookedTransport)
            {
                return;
            }

            if (_hookedTransport != null)
            {
                _hookedTransport.OnClientDataReceived -= OnTransportClientDataReceived;
                _hookedTransport.OnServerDataReceived -= OnTransportServerDataReceived;
                _hookedTransport.OnClientDataSent -= OnTransportClientDataSent;
                _hookedTransport.OnServerDataSent -= OnTransportServerDataSent;
            }

            _hookedTransport = active;
            if (_hookedTransport != null)
            {
                _hookedTransport.OnClientDataReceived += OnTransportClientDataReceived;
                _hookedTransport.OnServerDataReceived += OnTransportServerDataReceived;
                _hookedTransport.OnClientDataSent += OnTransportClientDataSent;
                _hookedTransport.OnServerDataSent += OnTransportServerDataSent;
            }
        }

        private void OnMirrorMessageOut(NetworkDiagnostics.MessageInfo info)
        {
            double now = Time.unscaledTimeAsDouble;
            int wireBytes = info.bytes * (info.count > 0 ? info.count : 1);
            _mirrorTelemetry.RecordPacketBytes(TrafficDirection.Uplink, wireBytes, 0, now);

            int rawPayloadBytes = ExtractRawPayloadBytes(in info, includesMsgId: true);
            _payloadTelemetry.RecordPacketBytes(TrafficDirection.Uplink, rawPayloadBytes, 0, now);
        }

        private void OnMirrorMessageIn(NetworkDiagnostics.MessageInfo info)
        {
            double now = Time.unscaledTimeAsDouble;
            int fullBytes = info.bytes + NetworkMessages.IdSize;
            _mirrorTelemetry.RecordPacketBytes(TrafficDirection.Downlink, fullBytes, 0, now);

            int rawPayloadBytes = ExtractRawPayloadBytes(in info, includesMsgId: false);
            _payloadTelemetry.RecordPacketBytes(TrafficDirection.Downlink, rawPayloadBytes, 0, now);
        }

        private static int ExtractRawPayloadBytes(in NetworkDiagnostics.MessageInfo info, bool includesMsgId) =>
            info.message switch
            {
                RpcMessage rpc => rpc.payload.Count,
                CommandMessage cmd => cmd.payload.Count,
                EntityStateMessage state => state.payload.Count,
                SpawnMessage spawn => spawn.payload.Count,
                _ => includesMsgId ? Math.Max(0, info.bytes - NetworkMessages.IdSize) : info.bytes
            };

        private void OnTransportClientDataReceived(ArraySegment<byte> data, int channelId)
        {
            if (NetworkServer.active) return;
            _wireTelemetry.RecordPacketBytes(TrafficDirection.Downlink, data.Count, 0, Time.unscaledTimeAsDouble);
        }

        private void OnTransportServerDataReceived(int connectionId, ArraySegment<byte> data, int channelId)
        {
            if (!NetworkServer.active) return;
            _wireTelemetry.RecordPacketBytes(TrafficDirection.Downlink, data.Count, 0, Time.unscaledTimeAsDouble);
        }

        private void OnTransportClientDataSent(ArraySegment<byte> data, int channelId)
        {
            if (NetworkServer.active) return;
            _wireTelemetry.RecordPacketBytes(TrafficDirection.Uplink, data.Count, 0, Time.unscaledTimeAsDouble);
        }

        private void OnTransportServerDataSent(int connectionId, ArraySegment<byte> data, int channelId)
        {
            if (!NetworkServer.active) return;
            _wireTelemetry.RecordPacketBytes(TrafficDirection.Uplink, data.Count, 0, Time.unscaledTimeAsDouble);
        }

        // ==================== Self-Contained Mirror & EOS Polling ====================
        private void RefreshRemotePings()
        {
            _remotePings.Clear();
            _avgRemoteClientRttMs = 0f;

            if (NetworkServer.active)
            {
                float rttSum = 0f;
                EOSNetworkManager eosManager = EOSNetworkManager.Instance;

                foreach (NetworkConnectionToClient conn in NetworkServer.connections.Values)
                {
                    if (conn == null || conn is LocalConnectionToClient || conn.connectionId == 0)
                    {
                        continue;
                    }

                    float rttMs = Mathf.Max(0f, (float)(conn.rtt * 1000.0));
                    rttSum += rttMs;
                    int pingMs = Mathf.RoundToInt(rttMs);

                    string displayName = eosManager != null
                        ? eosManager.GetPlayerDisplayName(conn)
                        : (conn.identity != null ? conn.identity.gameObject.name : "Player");

                    InsertSortedPing(new RemotePingEntry(conn.connectionId, pingMs, displayName));
                }

                if (_remotePings.Count > 0)
                {
                    _avgRemoteClientRttMs = rttSum / _remotePings.Count;
                }
            }
            else if (NetworkClient.isConnected)
            {
                int pingMs = Mathf.Max(0, Mathf.RoundToInt((float)(NetworkTime.rtt * 1000.0)));
                _remotePings.Add(new RemotePingEntry(-1, pingMs, "Local -> Host"));
            }
        }

        private void InsertSortedPing(in RemotePingEntry entry)
        {
            int insertIdx = _remotePings.Count;
            for (int i = 0; i < _remotePings.Count; i++)
            {
                if (entry.ConnectionId < _remotePings[i].ConnectionId)
                {
                    insertIdx = i;
                    break;
                }
            }

            _remotePings.Insert(insertIdx, entry);
        }

        private void QueryEosRouteStatus()
        {
            try
            {
                P2PInterface p2p = EOSSDKManager.PlatformInterface?.GetP2PInterface();
                if (p2p == null)
                {
                    return;
                }

                GetNATTypeOptions natOptions = new GetNATTypeOptions();
                if (p2p.GetNATType(ref natOptions, out NATType nat) == Result.Success)
                {
                    _cachedNatType = FormatNatType(nat);
                }

                GetPacketQueueInfoOptions queueOptions = new GetPacketQueueInfoOptions();
                if (p2p.GetPacketQueueInfo(ref queueOptions, out PacketQueueInfo queueInfo) == Result.Success)
                {
                    _eosIncomingQueued = queueInfo.IncomingPacketQueueCurrentPacketCount;
                    _eosOutgoingQueued = queueInfo.OutgoingPacketQueueCurrentPacketCount;
                }
            }
            catch (Exception)
            {
                _cachedNatType = "Unknown";
            }
        }

        private static string FormatNatType(NATType nat) => nat switch
        {
            NATType.Open => "Open",
            NATType.Moderate => "Moderate",
            NATType.Strict => "Strict",
            _ => "Unknown"
        };

        private static string FormatScenarioType(NetworkScenarioType type) => type switch
        {
            NetworkScenarioType.ConnectionsCycle => "Connections Cycle",
            NetworkScenarioType.RandomConnectionsSwap => "Random Swap",
            NetworkScenarioType.UnstableConnection => "Unstable Connection",
            NetworkScenarioType.CurveDriven => "Curve-Driven",
            NetworkScenarioType.AutomatedLagSpike => "Automated Lag Spike",
            _ => "None"
        };

        // ==================== IMGUI Row Helpers (Matches PlayerDebugMenu) ====================
        private bool DrawFoldoutHeader(ref float y, float width, string title, bool isOpen)
        {
            string prefix = isOpen ? "▼ " : "▶ ";
            bool clicked = GUI.Button(new Rect(0f, y, width, SectionHeaderHeight), prefix + title, _sectionButtonStyle);
            y += SectionHeaderHeight + RowSpacing;
            return clicked;
        }

        private bool DrawToggleRow(ref float y, float width, string label, ref bool value, bool dangerWhenOn)
        {
            const float labelW = 136f;
            GUI.Label(new Rect(4f, y, labelW - 4f, RowHeight), label, _fieldLabelStyle);
            GUIStyle onStyle = dangerWhenOn ? _dangerButtonStyle : _onButtonStyle;
            bool clicked = GUI.Button(
                new Rect(labelW, y, width - labelW, RowHeight),
                value ? "ON" : "OFF",
                value ? onStyle : _buttonStyle);
            y += RowHeight + RowSpacing;

            if (clicked)
            {
                value = !value;
                return true;
            }

            return false;
        }

        private bool DrawIntRow(ref float y, float width, string fieldKey, string label, ref int value, int min, int max, int step)
        {
            float asFloat = value;
            if (DrawFloatRow(ref y, width, fieldKey, label, ref asFloat, min, max, step))
            {
                value = Mathf.Clamp(Mathf.RoundToInt(asFloat), min, max);
                return true;
            }

            return false;
        }

        private bool DrawFloatRow(ref float y, float width, string fieldKey, string label, ref float value, float min, float max, float step)
        {
            const float labelW = 136f;
            const float stepBtnW = 22f;
            const float gap = 3f;
            float fieldW = width - labelW - stepBtnW * 2f - gap * 2f;

            GUI.Label(new Rect(4f, y, labelW - 4f, RowHeight), label, _fieldLabelStyle);

            bool changed = false;
            string controlName = "NSM_" + fieldKey;
            bool isFocused = GUI.GetNameOfFocusedControl() == controlName;

            if (isFocused && Event.current.type == EventType.KeyDown &&
                (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter))
            {
                GUI.FocusControl(null);
                _fieldBuffers[fieldKey] = value.ToString("0.###", CultureInfo.InvariantCulture);
                Event.current.Use();
                isFocused = false;
            }

            if (!isFocused || !_fieldBuffers.TryGetValue(fieldKey, out string text))
            {
                text = value.ToString("0.###", CultureInfo.InvariantCulture);
                _fieldBuffers[fieldKey] = text;
            }

            GUI.SetNextControlName(controlName);
            string edited = GUI.TextField(new Rect(labelW, y, fieldW, RowHeight), text, _textFieldStyle);

            if (edited != text)
            {
                _fieldBuffers[fieldKey] = edited;
                if (float.TryParse(edited, NumberStyles.Float, CultureInfo.InvariantCulture, out float parsed) &&
                    !float.IsNaN(parsed) && !float.IsInfinity(parsed))
                {
                    float clamped = Mathf.Clamp(parsed, min, max);
                    if (!Mathf.Approximately(clamped, value))
                    {
                        value = clamped;
                        changed = true;
                    }
                }
            }

            float minusX = labelW + fieldW + gap;
            float plusX = minusX + stepBtnW + gap;

            if (GUI.Button(new Rect(minusX, y, stepBtnW, RowHeight), "-", _buttonStyle))
            {
                GUI.FocusControl(null);
                value = Mathf.Clamp(value - step, min, max);
                _fieldBuffers[fieldKey] = value.ToString("0.###", CultureInfo.InvariantCulture);
                changed = true;
            }

            if (GUI.Button(new Rect(plusX, y, stepBtnW, RowHeight), "+", _buttonStyle))
            {
                GUI.FocusControl(null);
                value = Mathf.Clamp(value + step, min, max);
                _fieldBuffers[fieldKey] = value.ToString("0.###", CultureInfo.InvariantCulture);
                changed = true;
            }

            y += RowHeight + RowSpacing;
            return changed;
        }

        private void ShowToast(string message)
        {
            _statusToast = message;
            _statusToastUntil = Time.unscaledTimeAsDouble + 2.5;
        }

        private static string GetMsColorHex(float ms, float goodThreshold, float warnThreshold) =>
            ms < goodThreshold ? "#5CE67A" : (ms < warnThreshold ? "#FFD147" : "#FF6B6B");

        private void EnsureStyles()
        {
            if (_panelBoxStyle != null)
            {
                return;
            }

            _panelBgTex = MakeSolidTexture(new Color(0.06f, 0.08f, 0.11f, 0.88f));
            _headerBgTex = MakeSolidTexture(new Color(0.11f, 0.14f, 0.19f, 0.96f));
            _sectionBgTex = MakeSolidTexture(new Color(0.13f, 0.18f, 0.25f, 0.90f));
            _activeBtnTex = MakeSolidTexture(new Color(0.16f, 0.45f, 0.72f, 0.95f));
            _onBtnTex = MakeSolidTexture(new Color(0.15f, 0.50f, 0.26f, 0.95f));
            _dangerBtnTex = MakeSolidTexture(new Color(0.46f, 0.22f, 0.18f, 0.92f));

            _panelBoxStyle = new GUIStyle(GUI.skin.box)
            {
                padding = new RectOffset(8, 8, 6, 6)
            };
            _panelBoxStyle.normal.background = _panelBgTex;

            _headerStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft
            };
            _headerStyle.normal.textColor = new Color(0.95f, 0.97f, 1f, 1f);

            _badgeStyle = new GUIStyle(_headerStyle);
            _badgeStyle.normal.textColor = new Color(0.45f, 0.85f, 1f, 1f);

            _diagHeaderStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft
            };
            _diagHeaderStyle.normal.textColor = new Color(0.45f, 0.72f, 0.96f, 1f);

            _sectionButtonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(6, 6, 1, 1)
            };
            _sectionButtonStyle.normal.background = _sectionBgTex;
            _sectionButtonStyle.hover.background = _sectionBgTex;
            _sectionButtonStyle.active.background = _sectionBgTex;
            _sectionButtonStyle.normal.textColor = new Color(0.62f, 0.83f, 1f, 1f);
            _sectionButtonStyle.hover.textColor = Color.white;
            _sectionButtonStyle.active.textColor = Color.white;

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Normal,
                alignment = TextAnchor.MiddleLeft,
                richText = true
            };
            _labelStyle.normal.textColor = new Color(0.92f, 0.94f, 0.96f, 1f);

            _fieldLabelStyle = new GUIStyle(_labelStyle)
            {
                fontSize = 10
            };

            _mutedStyle = new GUIStyle(_labelStyle)
            {
                fontSize = 10
            };
            _mutedStyle.normal.textColor = new Color(0.65f, 0.70f, 0.76f, 1f);

            _buttonStyle = new GUIStyle(GUI.skin.button)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                padding = new RectOffset(4, 4, 1, 1)
            };

            _activeButtonStyle = new GUIStyle(_buttonStyle);
            _activeButtonStyle.normal.background = _activeBtnTex;
            _activeButtonStyle.hover.background = _activeBtnTex;
            _activeButtonStyle.active.background = _activeBtnTex;
            _activeButtonStyle.normal.textColor = Color.white;
            _activeButtonStyle.hover.textColor = Color.white;

            _onButtonStyle = new GUIStyle(_buttonStyle);
            _onButtonStyle.normal.background = _onBtnTex;
            _onButtonStyle.hover.background = _onBtnTex;
            _onButtonStyle.active.background = _onBtnTex;
            _onButtonStyle.normal.textColor = Color.white;
            _onButtonStyle.hover.textColor = Color.white;

            _dangerButtonStyle = new GUIStyle(_buttonStyle);
            _dangerButtonStyle.normal.background = _dangerBtnTex;
            _dangerButtonStyle.hover.background = _dangerBtnTex;
            _dangerButtonStyle.active.background = _dangerBtnTex;
            _dangerButtonStyle.normal.textColor = new Color(1f, 0.90f, 0.88f, 1f);
            _dangerButtonStyle.hover.textColor = Color.white;

            _textFieldStyle = new GUIStyle(GUI.skin.textField)
            {
                fontSize = 10,
                alignment = TextAnchor.MiddleRight,
                padding = new RectOffset(4, 4, 1, 1)
            };

            _toastStyle = new GUIStyle(_labelStyle)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold
            };
            _toastStyle.normal.textColor = new Color(0.4f, 0.95f, 0.5f, 1f);
        }

        private static Texture2D MakeSolidTexture(Color color)
        {
            Texture2D tex = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            tex.SetPixel(0, 0, color);
            tex.Apply();
            return tex;
        }

        private static void DestroyTexture(ref Texture2D tex)
        {
            if (tex != null)
            {
                Destroy(tex);
                tex = null;
            }
        }
    }
}
