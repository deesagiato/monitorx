using System.Diagnostics.Eventing.Reader;
using System.IO;
using Microsoft.Win32;

namespace MonitorX;
public static class Diagnostics
{
    public static DiagnosticResult Run()
    {
        var volumes = new List<VolumeReading>();
        var events = new List<EventReading>();
        var startup = new List<StartupReading>();
        var warnings = new List<string>();
        foreach (var d in DriveInfo.GetDrives())
            try {
                if (!d.IsReady) continue;
                var total = d.TotalSize / 1073741824d;
                var free = d.AvailableFreeSpace / 1073741824d;
                if (total > 0) volumes.Add(new(d.Name, Math.Round(free, 2), Math.Round(total, 2), Math.Round(100 * (1 - free / total), 1)));
            } catch (Exception ex) { warnings.Add(d.Name + ": " + ex.Message); }
        var startUtc = DateTime.Today.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        foreach (var log in new[] { "System", "Application" })
            try {
                var query = new EventLogQuery(log, PathType.LogName, $"*[System[(Level=1 or Level=2) and TimeCreated[@SystemTime >= '{startUtc}']]]") { ReverseDirection = true };
                using var reader = new EventLogReader(query);
                for (int i = 0; i < 20; i++) {
                    using var ev = reader.ReadEvent();
                    if (ev == null) break;
                    string msg;
                    try { msg = ev.FormatDescription() ?? "Descrizione non disponibile"; }
                    catch { msg = "Descrizione non disponibile"; }
                    events.Add(new(ev.TimeCreated ?? DateTime.MinValue, log, ev.ProviderName ?? "", ev.Id, msg));
                }
            } catch (Exception ex) { warnings.Add(log + ": " + ex.Message); }
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
            foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                try {
                    using var root = RegistryKey.OpenBaseKey(hive, view);
                    using var key = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run");
                    if (key == null) continue;
                    foreach (var name in key.GetValueNames()) {
                        using var approved = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + (view == RegistryView.Registry32 && hive == RegistryHive.LocalMachine ? "Run32" : "Run"));
                        var status = approved?.GetValue(name) is byte[] data && data.Length > 0 ? data[0] switch { 2 => "Abilitato", 3 => "Disabilitato", _ => "N/D" } : "N/D";
                        startup.Add(new(name, $"{hive} / {view} / Run", status));
                    }
                } catch (Exception ex) { warnings.Add("Avvio: " + ex.Message); }
        foreach (var folder in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup }) {
            try {
                string path = Environment.GetFolderPath(folder);
                if (Directory.Exists(path)) foreach (var file in Directory.GetFiles(path))
                    if (!Path.GetFileName(file).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) startup.Add(new(Path.GetFileName(file), folder.ToString()));
            } catch (Exception ex) { warnings.Add("Cartella avvio: " + ex.Message); }
        }
        var (hardware, storage, boot, programs) = AdvancedDiagnostics.Run(warnings);
        var services=SystemAudit.Services(events,warnings);
        var installed=SystemAudit.Programs(warnings);
        var bootDetails=SystemAudit.BootDetails(warnings);
        try { storage.Add(new("TRIM","Impostazione Windows DisableDeleteNotify",SystemAudit.TrimStatus())); } catch(Exception ex) {warnings.Add("TRIM: "+ex.Message);}
        return new(volumes, events.OrderByDescending(x => x.Time).ToList(), startup.Distinct().OrderBy(x => x.Name).ToList(), warnings, hardware, storage, boot, programs, services, installed, bootDetails);
    }
}
