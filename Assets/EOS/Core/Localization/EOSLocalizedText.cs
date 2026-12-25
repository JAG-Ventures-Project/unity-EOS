using TMPro;
using UnityEngine;

namespace EOS.Core
{
    /// <summary>
    /// Attach to any static TMP_Text label in EOS UI prefabs (e.g., Friends Overlay tab headers,
    /// button labels, placeholders) to localize it via EOSLocalization and auto-refresh on locale change.
    /// Falls back to the text already authored in the prefab if the key is empty or missing.
    /// </summary>
    [RequireComponent(typeof(TMP_Text))]
    public sealed class EOSLocalizedText : MonoBehaviour
    {
        [SerializeField] private string localizationKey;

        private TMP_Text _text;
        private string _authoredFallback;

        private void Awake()
        {
            _text = GetComponent<TMP_Text>();
            _authoredFallback = _text != null ? _text.text : string.Empty;
        }

        private void OnEnable()
        {
            EOSLocalization.OnLanguageChanged += Refresh;
            Refresh();
        }

        private void OnDisable()
        {
            EOSLocalization.OnLanguageChanged -= Refresh;
        }

        public void SetKey(string key)
        {
            localizationKey = key;
            Refresh();
        }

        public void Refresh()
        {
            if (_text == null || string.IsNullOrEmpty(localizationKey)) return;

            string localized = EOSLocalization.Get(localizationKey);
            _text.text = string.Equals(localized, localizationKey, System.StringComparison.Ordinal) && !string.IsNullOrEmpty(_authoredFallback)
                ? _authoredFallback
                : localized;
        }
    }
}
