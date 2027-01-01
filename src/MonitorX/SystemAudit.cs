using System.IO;
using System.Management;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using Microsoft.Win32;

namespace MonitorX;
public static class SystemAudit
{
    private const string UninstallKey=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    public static List<ServiceReading> Services(List<EventReading> events,List<string> warnings)
    {
        var list=new List<ServiceReading>();
        try {
            using var q=new ManagementObjectSearcher(@"root\cimv2","SELECT Name,DisplayName,State,StartMode,PathName,StartName,ProcessId FROM Win32_Service");
            q.Options.Timeout=TimeSpan.FromSeconds(8);
            using var result=q.Get();
            foreach(ManagementObject r in result) using(r) {
                string Get(string field)=>r[field]?.ToString() ?? "N/D";
                var name=Get("Name"); var display=Get("DisplayName"); var path=Get("PathName");
                var matched=events.Count(e=>e.Source=="Service Control Manager" && (e.Message.Contains(display,StringComparison.OrdinalIgnoreCase) || (name.Length>4 && e.Message.Contains("("+name+")",StringComparison.OrdinalIgnoreCase))));
                string note=name.Equals("gupdate",StringComparison.OrdinalIgnoreCase)||name.Equals("gupdatem",StringComparison.OrdinalIgnoreCase)?"Google Update legacy: verificare": "";
                if(matched>0) note=(note.Length>0?note+" · ":"")+"Eventi SCM associati per testo";
                list.Add(new(name,display,Get("State"),Get("StartMode"),path,Get("StartName"),uint.TryParse(Get("ProcessId"),out var pid)?pid:null,note,matched));
            }
        } catch(Exception ex) { warnings.Add("Servizi: "+ex.Message); }
        return list.OrderBy(x=>x.DisplayName).ToList();
    }
    public static List<ProgramReading> Programs(List<string> warnings)
    {
        var list=new List<ProgramReading>();
        foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
            foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}) try {
                using var root=RegistryKey.OpenBaseKey(hive,view);
                using var key=root.OpenSubKey(UninstallKey);
                if(key==null) continue;
                foreach(var sub in key.GetSubKeyNames()) {
                    using var app=key.OpenSubKey(sub);
                    if(app?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                    string? msi=app.GetValue("WindowsInstaller") is int flag && flag==1 && Guid.TryParseExact(sub,"B",out var guid) && app.GetValue("SystemComponent") is not 1 ? guid.ToString("B") : null;
                    string note=app.GetValue("SystemComponent") is 1 ? "Componente nascosto: non rimuovere automaticamente" : msi!=null?"MSI · disinstallazione interattiva":"Impostazioni Windows";
                    list.Add(new(name,app.GetValue("Publisher")?.ToString()??"N/D",app.GetValue("DisplayVersion")?.ToString()??"N/D",app.GetValue("InstallLocation")?.ToString()??"N/D",hive.ToString(),view.ToString(),sub,msi,note));
                }
            } catch(Exception ex) { warnings.Add("Inventario programmi: "+ex.Message); }
        var unique=list.GroupBy(p=>(p.Name,p.Publisher,p.Version,p.Key,p.RegistryHive)).Select(g=>g.First()).ToList();
        var duplicates=unique.GroupBy(p=>(p.Name.ToUpperInvariant(),p.Publisher.ToUpperInvariant())).Where(g=>g.Select(p=>p.Version).Distinct().Count()>1).Select(g=>g.Key).ToHashSet();
        return unique.Select(p=>duplicates.Contains((p.Name.ToUpperInvariant(),p.Publisher.ToUpperInvariant()))?p with {Note=p.Note+" · Versioni multiple da verificare"}:p).OrderBy(p=>p.Name).ToList();
    }
    public static bool VerifyMsi(ProgramReading p)
    {
        if(p.MsiProductCode==null || !Guid.TryParseExact(p.MsiProductCode,"B",out var guid) || !Guid.TryParseExact(p.Key,"B",out var keyGuid) || guid!=keyGuid) return false;
        if(!Enum.TryParse<RegistryHive>(p.RegistryHive,out var hive)||!Enum.TryParse<RegistryView>(p.RegistryView,out var view)) return false;
        using var root=RegistryKey.OpenBaseKey(hive,view); using var key=root.OpenSubKey(UninstallKey+"\\"+p.Key);
        return key?.GetValue("DisplayName") is string name && name==p.Name && key.GetValue("WindowsInstaller") is 1 && key.GetValue("SystemComponent") is not 1;
    }
    public static List<EventReading> BootDetails(List<string> warnings)
    {
        var rows=new List<EventReading>();
        const string log="Microsoft-Windows-Diagnostics-Performance/Operational";
        try {
            var q=new EventLogQuery(log,PathType.LogName,"*[System[(EventID>=101 and EventID<=110)]]"){ReverseDirection=true};
            using var reader=new EventLogReader(q);
            for(int i=0;i<40;i++) {
                using var ev=reader.ReadEvent(); if(ev==null) break;
                string msg; try {msg=ev.FormatDescription()??"Descrizione N/D";} catch {msg="Descrizione N/D";}
                rows.Add(new(ev.TimeCreated??DateTime.MinValue,log,ev.ProviderName??"",ev.Id,msg+"\n"+ev.ToXml()));
            }
        } catch(Exception ex) {warnings.Add("Dettagli avvio: "+ex.Message);}
        return rows;
    }
    public static string TrimStatus()
    {
        using var p=Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"fsutil.exe"),"behavior query DisableDeleteNotify"){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true});
        if(p==null) return "N/D";
        var output=p.StandardOutput.ReadToEndAsync(); var error=p.StandardError.ReadToEndAsync();
        if(!p.WaitForExit(5000)) {try{p.Kill();}catch{} return "N/D (timeout)";}
        return p.ExitCode==0?output.GetAwaiter().GetResult().Trim():"N/D: "+error.GetAwaiter().GetResult().Trim();
    }
}