using System.Diagnostics.Eventing.Reader;
using System.Management;
using System.Xml.Linq;
using System.Globalization;
using Microsoft.Win32;

namespace MonitorX;
public static class AdvancedDiagnostics
{
    public static (List<DetailReading>, List<DetailReading>, List<BootReading>, List<DetailReading>) Run(List<string> warnings)
    {
        var hw = new List<DetailReading>(); var storage = new List<DetailReading>();
        var boot = new List<BootReading>(); var programs = new List<DetailReading>();
        void Query(List<DetailReading> target, string ns, string cls, string label, string id, params string[] fields)
        {
            try {
                using var searcher = new ManagementObjectSearcher(new ManagementScope(ns), new ObjectQuery("SELECT * FROM " + cls), new System.Management.EnumerationOptions { Timeout = TimeSpan.FromSeconds(4), ReturnImmediately = true });
                using var result = searcher.Get(); int count = 0;
                foreach (ManagementObject row in result) using (row) {
                    count++;
                    string group = label + " · " + (Value(row,id) ?? count.ToString());
                    foreach (var field in fields) target.Add(new(group, field, Value(row,field) ?? "N/D"));
                }
                if (count == 0) warnings.Add(label + ": nessun dato esposto.");
            } catch (Exception ex) { warnings.Add(label + ": " + ex.Message); }
        }
        const string cim = @"root\cimv2", st = @"root\Microsoft\Windows\Storage";
        Query(hw,cim,"Win32_Processor","CPU","Name","Name","NumberOfCores","NumberOfLogicalProcessors","MaxClockSpeed");
        Query(hw,cim,"Win32_BaseBoard","Scheda madre","Product","Manufacturer","Product","Version");
        Query(hw,cim,"Win32_BIOS","BIOS","Manufacturer","SMBIOSBIOSVersion","ReleaseDate");
        Query(hw,cim,"Win32_OperatingSystem","Windows","Caption","Caption","Version","BuildNumber","LastBootUpTime");
        Query(hw,cim,"Win32_PhysicalMemory","RAM","DeviceLocator","Manufacturer","PartNumber","Capacity","Speed","ConfiguredClockSpeed");
        Query(hw,cim,"Win32_VideoController","GPU","Name","Name","DriverVersion");
        Query(storage,cim,"Win32_DiskDrive","Disco Windows","Index","Model","InterfaceType","Size","Status");
        Query(storage,st,"MSFT_PhysicalDisk","Disco fisico (Storage)","DeviceId","FriendlyName","MediaType","BusType","Size","HealthStatus","OperationalStatus");
        Query(storage,st,"MSFT_StorageReliabilityCounter","Affidabilità (DeviceId)","DeviceId","Temperature","Wear","PowerOnHours","ReadErrorsTotal","WriteErrorsTotal","ReadErrorsUncorrected","WriteErrorsUncorrected");
        try {
            using var k = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Power");
            var raw = k?.GetValue("FwPOSTTime");
            hw.Add(new("Avvio firmware","FwPOSTTime (ms, indicativo)",raw?.ToString() ?? "N/D"));
        } catch (Exception ex) { warnings.Add("Avvio firmware: " + ex.Message); }
        try {
            var q = new EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational",PathType.LogName,"*[System[EventID=100]]") { ReverseDirection=true };
            using var r = new EventLogReader(q);
            for (int i=0;i<15;i++) {
                using var e=r.ReadEvent(); if(e == null) break;
                var data=XDocument.Parse(e.ToXml()).Descendants().Where(x=>x.Name.LocalName=="Data").ToList();
                long? Get(string name) => long.TryParse(data.FirstOrDefault(x=>(string?)x.Attribute("Name")==name)?.Value,NumberStyles.Integer,CultureInfo.InvariantCulture,out var n) && n>=0 ? n : null;
                boot.Add(new(e.TimeCreated ?? DateTime.MinValue,Get("BootTime"),Get("MainPathBootTime"),Get("BootPostBootTime")));
            }
            if(boot.Count==0) warnings.Add("Registro avvio: nessun evento 100.");
        } catch(Exception ex) { warnings.Add("Registro avvio: "+ex.Message); }
        foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
            foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32}) try {
                using var root=RegistryKey.OpenBaseKey(hive,view);
                using var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall");
                if(key==null) continue;
                foreach(var sub in key.GetSubKeyNames()) {
                    using var app=key.OpenSubKey(sub);
                    if(app?.GetValue("DisplayName") is string name && !string.IsNullOrWhiteSpace(name))
                        programs.Add(new(app.GetValue("Publisher")?.ToString() ?? "N/D",name,app.GetValue("DisplayVersion")?.ToString() ?? "N/D"));
                }
            } catch(Exception ex) { warnings.Add("Programmi: "+ex.Message); }
        return (hw,storage,boot,programs.Distinct().OrderBy(x=>x.Name).ToList());
    }
    private static string? Value(ManagementObject row,string field)
    {
        try {
            var v=row[field]; if(v is Array a) return string.Join(", ", a.Cast<object>());
            return Convert.ToString(v,CultureInfo.InvariantCulture) is {Length:>0} s ? s : null;
        } catch { return null; }
    }
}