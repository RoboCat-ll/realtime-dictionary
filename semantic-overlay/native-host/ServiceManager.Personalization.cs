using System;
using System.IO;

namespace SemanticOverlay.NativeHost
{
    internal sealed partial class ServiceManager
    {
        internal TermPersonalizer TermPreferences { get; private set; }
        internal static string TermPreferencePathOverrideForDiagnostics;
        private void InitializeTermPreferences()
        {
            var store = new TermPreferenceStore(DisableFamiliarityPersistenceForDiagnostics ? null :
                TermPreferencePathOverrideForDiagnostics ?? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RealtimeDictionary", "term-preferences-v1.json"));
            TermPreferences = new TermPersonalizer(store);
            string value;
            if (preferences.TryGetValue("term_personalization_mode", out value) && value == "local")
                TermPreferences.SetMode(TermPreferenceMode.Local);
            store.StorageChanged += delegate { Log("Term preference persistence unavailable; session-only mode"); };
        }
        internal void SetTermPreferenceMode(TermPreferenceMode mode)
        {
            try { preferences.SetAndSave("term_personalization_mode", mode == TermPreferenceMode.Local ? "local" : "off"); }
            catch {
                preferences.SetForSession("term_personalization_mode", "off");
                TermPreferences.SetMode(mode == TermPreferenceMode.Off ? mode : TermPreferenceMode.Session);
                if (PreferenceSaveFailed != null) PreferenceSaveFailed();
                return;
            }
            TermPreferences.SetMode(mode);
        }
    }
}
