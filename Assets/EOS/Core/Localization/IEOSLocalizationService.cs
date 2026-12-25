using System;

namespace EOS.Core
{
    /// <summary>
    /// Abstraction layer for localized UI and notification strings.
    /// Defaults to English when no localization package (such as Unity Localization) is installed.
    /// </summary>
    public interface IEOSLocalizationService
    {
        /// <summary>
        /// Raised when the active locale/language changes at runtime.
        /// </summary>
        event Action OnLanguageChanged;

        /// <summary>
        /// Returns the localized string for the given key, or the key/English fallback if not found.
        /// </summary>
        string Get(string key);

        /// <summary>
        /// Returns the localized string formatted with the given arguments.
        /// </summary>
        string Format(string key, params object[] args);
    }
}
