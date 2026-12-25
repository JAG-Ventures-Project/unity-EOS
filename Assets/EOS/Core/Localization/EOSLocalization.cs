using System;

namespace EOS.Core
{
    /// <summary>
    /// Service locator for EOS package localization.
    /// Automatically uses Unity Localization when com.unity.localization is installed;
    /// otherwise falls back to DefaultEnglishLocalizationService.
    /// </summary>
    public static class EOSLocalization
    {
        private static IEOSLocalizationService _current = new DefaultEnglishLocalizationService();

        public static event Action OnLanguageChanged;

        public static IEOSLocalizationService Current
        {
            get => _current ??= new DefaultEnglishLocalizationService();
            set
            {
                if (_current != null)
                {
                    _current.OnLanguageChanged -= HandleLanguageChanged;
                }

                _current = value ?? new DefaultEnglishLocalizationService();
                _current.OnLanguageChanged += HandleLanguageChanged;
                OnLanguageChanged?.Invoke();
            }
        }

        public static string Get(string key) => Current.Get(key);

        public static string Format(string key, params object[] args) => Current.Format(key, args);

        private static void HandleLanguageChanged()
        {
            OnLanguageChanged?.Invoke();
        }
    }
}
