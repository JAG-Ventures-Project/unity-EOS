#if UNITY_LOCALIZATION
using System;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace EOS.Core
{
    /// <summary>
    /// Unity Localization adapter for IEOSLocalizationService.
    /// Active automatically when com.unity.localization is installed.
    /// Falls back to DefaultEnglishLocalizationService if the configured String Table
    /// or a specific key is missing.
    /// </summary>
    public class UnityLocalizationService : IEOSLocalizationService
    {
        public const string DefaultTableName = "EOS";

        private readonly DefaultEnglishLocalizationService _englishFallback = new();
        private string _tableName;

        public string TableName
        {
            get => _tableName;
            set => _tableName = string.IsNullOrWhiteSpace(value) ? DefaultTableName : value;
        }

        public event Action OnLanguageChanged;

        public UnityLocalizationService(string tableName = DefaultTableName)
        {
            _tableName = string.IsNullOrWhiteSpace(tableName) ? DefaultTableName : tableName;
            LocalizationSettings.SelectedLocaleChanged += HandleSelectedLocaleChanged;
        }

        public string Get(string key)
        {
            if (string.IsNullOrEmpty(key)) return string.Empty;

            try
            {
                if (LocalizationSettings.Instance != null && LocalizationSettings.StringDatabase != null)
                {
                    string localized = LocalizationSettings.StringDatabase.GetLocalizedString(_tableName, key);
                    if (!string.IsNullOrEmpty(localized) &&
                        !localized.StartsWith("No translation found for", StringComparison.Ordinal))
                    {
                        return localized;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[UnityLocalizationService] Lookup failed for key '{key}': {ex.Message}");
            }

            return _englishFallback.Get(key);
        }

        public string Format(string key, params object[] args)
        {
            string template = Get(key);
            if (args == null || args.Length == 0) return template;

            try
            {
                return string.Format(template, args);
            }
            catch (FormatException)
            {
                return _englishFallback.Format(key, args);
            }
        }

        private void HandleSelectedLocaleChanged(Locale _)
        {
            OnLanguageChanged?.Invoke();
        }
    }

    internal static class UnityLocalizationServiceRegistration
    {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void RegisterRuntime()
        {
            EOSLocalization.Current = new UnityLocalizationService();
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        private static void RegisterEditor()
        {
            EOSLocalization.Current = new UnityLocalizationService();
        }
#endif
    }
}
#endif
