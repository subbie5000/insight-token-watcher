using InsightTokenWatcher.Core;

namespace InsightTokenWatcher;

/// <summary>Self-test for a reported bug: switching an account off in the settings must reach
/// config.json. Runs the real settings window (select → toggle → save) without showing it.
/// Exit 0 = persisted, 2 = bug reproduced, 3 = no such account. Writes a proof file.</summary>
internal static class UiSaveRepro
{
    internal sealed class Host : ISettingsHost
    {
        public ConfigStore Store { get; } = new();
        public void ReloadAccounts() { }
        public void ApplyGlass() { }
    }

    public static int Run(string accountName, string? appDirOverride = null)
    {
        if (appDirOverride is not null) ConfigStore.AppDirOverride = appDirOverride;
        var report = new List<string>();
        var rc = 0;
        try
        {
            Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
            Application.EnableVisualStyles();
            var host = new Host();
            var acc = host.Store.Accounts.FirstOrDefault(a => a.Name.Equals(accountName, StringComparison.OrdinalIgnoreCase));
            if (acc is null)
            {
                report.Add("Konto nicht gefunden: " + accountName);
                rc = 3;
            }
            else
            {
                using var form = new SettingsForm(host);
                bool Stored() => new ConfigStore().Accounts.First(a => a.Id == acc.Id).Enabled; // what the next start reads
                bool Set(bool on)
                {
                    form.Select(acc.Id);
                    form.ActiveToggle.Checked = on;
                    return form.Save() && Stored() == on;
                }
                var before = acc.Enabled;
                var ok = Set(!before);
                report.Add($"vorher Enabled={before}, nach dem Speichern Enabled={Stored()}");
                report.Add(ok ? "ERGEBNIS: korrekt gespeichert" : "ERGEBNIS: BUG, Wert zurückgesprungen");
                rc = ok ? 0 : 2;
                Set(before);
                report.Add($"zurückgesetzt: Enabled={Stored()}");
            }
        }
        catch (Exception ex)
        {
            report.Add("EXCEPTION: " + ex);
            rc = 1;
        }
        File.WriteAllText(Path.Combine(ConfigStore.AppDir, "test-toggle.result.txt"), string.Join("\n", report));
        foreach (var line in report) Console.Out.WriteLine(line);
        return rc;
    }
}
