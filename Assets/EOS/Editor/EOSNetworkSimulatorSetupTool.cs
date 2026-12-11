using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace EOS.Editor
{
    // AI implementation: Package-safe Editor tool under EOS/ that generates all Network Simulator
    // preset ScriptableObjects, the ProfilesPresetLibrary, and a default NetworkScenarioConfiguration
    // directly inside the host project's writable Assets/ folder (works both locally and as a UPM package).
    public static class EOSNetworkSimulatorSetupTool
    {
        public const string OutputRootFolder = "Assets/EOS Network Simulator";
        public const string PresetsFolder = OutputRootFolder + "/Presets";
        public const string LibraryAssetPath = OutputRootFolder + "/ProfilesPresetLibrary.asset";
        public const string DefaultScenarioAssetPath = OutputRootFolder + "/DefaultNetworkScenario.asset";

        private readonly struct PresetSpec
        {
            public readonly string FileName;
            public readonly string PresetName;
            public readonly string Description;
            public readonly int DelayMs;
            public readonly int JitterMs;
            public readonly float LossPercent;
            public readonly bool GeEnabled;
            public readonly float GoodToBadProb;
            public readonly float BadToGoodProb;
            public readonly float GoodStateLoss;
            public readonly float BadStateLoss;

            public PresetSpec(
                string fileName,
                string presetName,
                string description,
                int delayMs,
                int jitterMs,
                float lossPercent,
                bool geEnabled = false,
                float goodToBadProb = 0f,
                float badToGoodProb = 0f,
                float goodStateLoss = 0f,
                float badStateLoss = 0f)
            {
                FileName = fileName;
                PresetName = presetName;
                Description = description;
                DelayMs = delayMs;
                JitterMs = jitterMs;
                LossPercent = lossPercent;
                GeEnabled = geEnabled;
                GoodToBadProb = goodToBadProb;
                BadToGoodProb = badToGoodProb;
                GoodStateLoss = goodStateLoss;
                BadStateLoss = badStateLoss;
            }
        }

        private static readonly PresetSpec[] DefaultPresets =
        {
            new PresetSpec("Preset_None", "None", "Baseline with no simulated network impairment.", 0, 0, 0f),
            new PresetSpec("Preset_HomeFiber", "Home Fiber", "Best-case wired fiber connection", 10, 1, 0f),
            new PresetSpec("Preset_HomeCable", "Home Cable", "Optimal residential cable internet", 25, 5, 0f),
            new PresetSpec("Preset_HomeDSL", "Home DSL", "Average ADSL/VDSL connection", 30, 10, 0f),
            new PresetSpec("Preset_HomeBroadband", "Home Broadband", "Typical Wi-Fi, console, or PC broadband", 32, 12, 2f),
            new PresetSpec("Preset_HomeBroadbandCongested", "Home Broadband (Congested)", "Saturated local network with severe jitter & burst drops", 50, 50, 1f, true, 0.01f, 0.25f, 0.005f, 0.40f),
            new PresetSpec("Preset_Mobile2_5G_GPRS", "Mobile 2.5G (GPRS)", "High-latency, lossy legacy cellular link with heavy bursts", 480, 40, 7f, true, 0.03f, 0.15f, 0.02f, 0.85f),
            new PresetSpec("Preset_Mobile2_75G_EDGE", "Mobile 2.75G (EDGE)", "Sub-optimal cellular edge coverage with burst dropouts", 440, 40, 7f, true, 0.025f, 0.18f, 0.02f, 0.80f),
            new PresetSpec("Preset_Mobile3_5G_HSDPA", "Mobile 3.5G (HSDPA)", "Minimum baseline for synchronous mobile play", 160, 30, 6f, true, 0.02f, 0.20f, 0.01f, 0.70f),
            new PresetSpec("Preset_Mobile3_75G_HSPAPlus", "Mobile 3.75G (HSPA+)", "Moderate cellular latency and burst packet drop", 130, 30, 6f, true, 0.015f, 0.25f, 0.01f, 0.60f),
            new PresetSpec("Preset_Mobile4G_4_5G", "Mobile 4G / 4.5G", "Standard modern LTE mobile profile", 90, 20, 4f),
            new PresetSpec("Preset_Mobile5G", "Mobile 5G", "Low-latency 5G with moderate wireless loss", 30, 20, 4f)
        };

        public static bool HasLibraryAsset => AssetDatabase.LoadMainAssetAtPath(LibraryAssetPath) != null;

        [MenuItem("EOS/Network Simulator/Create Default Presets, Library & Scenario", false, 30)]
        public static void CreateDefaultSimulatorAssets()
        {
            Type presetType = FindScriptableObjectType("NetworkProfilePresetSO");
            Type libraryType = FindScriptableObjectType("ProfilesPresetLibrarySO");
            Type scenarioType = FindScriptableObjectType("NetworkScenarioConfigurationSO");

            if (presetType == null || libraryType == null || scenarioType == null)
            {
                EditorUtility.DisplayDialog(
                    "Network Simulator Not Available",
                    "Could not locate Network Simulator ScriptableObject types. Ensure Mirror is installed so EOS.NetworkSimulator compiles.",
                    "OK");
                return;
            }

            EnsureFolder("Assets", "EOS Network Simulator");
            EnsureFolder(OutputRootFolder, "Presets");

            List<ScriptableObject> createdPresets = new List<ScriptableObject>(DefaultPresets.Length);
            for (int i = 0; i < DefaultPresets.Length; i++)
            {
                PresetSpec spec = DefaultPresets[i];
                string assetPath = PresetsFolder + "/" + spec.FileName + ".asset";
                ScriptableObject presetAsset = LoadOrCreateAsset(presetType, assetPath);

                SerializedObject so = new SerializedObject(presetAsset);
                so.FindProperty("presetName").stringValue = spec.PresetName;
                so.FindProperty("description").stringValue = spec.Description;
                so.FindProperty("asymmetric").boolValue = false;

                ApplyDirectionalProfile(so.FindProperty("uplink"), in spec);
                ApplyDirectionalProfile(so.FindProperty("downlink"), in spec);

                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(presetAsset);
                createdPresets.Add(presetAsset);
            }

            // Create / update ProfilesPresetLibrarySO
            ScriptableObject libraryAsset = LoadOrCreateAsset(libraryType, LibraryAssetPath);
            SerializedObject libSo = new SerializedObject(libraryAsset);
            libSo.FindProperty("defaultPreset").objectReferenceValue = createdPresets[0];
            SerializedProperty presetsListProp = libSo.FindProperty("presets");
            presetsListProp.arraySize = createdPresets.Count;
            for (int i = 0; i < createdPresets.Count; i++)
            {
                presetsListProp.GetArrayElementAtIndex(i).objectReferenceValue = createdPresets[i];
            }
            libSo.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(libraryAsset);

            // Create / update default NetworkScenarioConfigurationSO (ConnectionsCycle across representative presets)
            ScriptableObject scenarioAsset = LoadOrCreateAsset(scenarioType, DefaultScenarioAssetPath);
            SerializedObject scenSo = new SerializedObject(scenarioAsset);
            scenSo.FindProperty("scenarioType").enumValueIndex = 1; // ConnectionsCycle
            scenSo.FindProperty("changeIntervalMs").intValue = 5000;

            int[] defaultCycleIndices = { 1, 4, 5, 10, 8 }; // Fiber -> Broadband -> Congested -> 4G/4.5G -> 3.5G
            SerializedProperty scenPresetsProp = scenSo.FindProperty("presets");
            scenPresetsProp.arraySize = defaultCycleIndices.Length;
            for (int i = 0; i < defaultCycleIndices.Length; i++)
            {
                scenPresetsProp.GetArrayElementAtIndex(i).objectReferenceValue = createdPresets[defaultCycleIndices[i]];
            }
            scenSo.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(scenarioAsset);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            Selection.activeObject = libraryAsset;
            EditorGUIUtility.PingObject(libraryAsset);
            Debug.Log("[EOS NetworkSimulator] Created " + createdPresets.Count + " presets, ProfilesPresetLibrary, and DefaultNetworkScenario in " + OutputRootFolder);
        }

        public static void SelectLibraryAsset()
        {
            UnityEngine.Object asset = AssetDatabase.LoadMainAssetAtPath(LibraryAssetPath);
            if (asset != null)
            {
                Selection.activeObject = asset;
                EditorGUIUtility.PingObject(asset);
            }
        }

        private static void ApplyDirectionalProfile(SerializedProperty profileProp, in PresetSpec spec)
        {
            profileProp.FindPropertyRelative("PacketDelayMs").intValue = spec.DelayMs;
            profileProp.FindPropertyRelative("PacketJitterMs").intValue = spec.JitterMs;
            profileProp.FindPropertyRelative("PacketLossPercent").floatValue = spec.LossPercent;
            profileProp.FindPropertyRelative("PacketLossInterval").intValue = 0;
            profileProp.FindPropertyRelative("GilbertElliottEnabled").boolValue = spec.GeEnabled;
            profileProp.FindPropertyRelative("GoodToBadProb").floatValue = spec.GoodToBadProb;
            profileProp.FindPropertyRelative("BadToGoodProb").floatValue = spec.BadToGoodProb;
            profileProp.FindPropertyRelative("GoodStateLoss").floatValue = spec.GoodStateLoss;
            profileProp.FindPropertyRelative("BadStateLoss").floatValue = spec.BadStateLoss;
            profileProp.FindPropertyRelative("PacketInflationBytes").intValue = 0;
            profileProp.FindPropertyRelative("BitrateCapKbps").intValue = 0;
            profileProp.FindPropertyRelative("BlackholeEnabled").boolValue = false;
        }

        private static ScriptableObject LoadOrCreateAsset(Type type, string assetPath)
        {
            ScriptableObject existing = AssetDatabase.LoadAssetAtPath(assetPath, type) as ScriptableObject;
            if (existing != null)
            {
                return existing;
            }

            ScriptableObject created = ScriptableObject.CreateInstance(type);
            AssetDatabase.CreateAsset(created, assetPath);
            return created;
        }

        private static Type FindScriptableObjectType(string typeName)
        {
            TypeCache.TypeCollection types = TypeCache.GetTypesDerivedFrom<ScriptableObject>();
            for (int i = 0; i < types.Count; i++)
            {
                if (types[i].Name == typeName)
                {
                    return types[i];
                }
            }
            return null;
        }

        private static void EnsureFolder(string parent, string child)
        {
            string full = parent + "/" + child;
            if (!AssetDatabase.IsValidFolder(full))
            {
                AssetDatabase.CreateFolder(parent, child);
            }
        }
    }
}
