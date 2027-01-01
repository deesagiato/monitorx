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
        try {
            using var search=new ManagementObjectSearcher(st,"SELECT * FROM MSFT_PhysicalDisk");
            search.Options.Timeout=TimeSpan.FromSeconds(5);
            using var disks=search.Get();
            foreach(ManagementObject disk in disks) using(disk) {
                string group="Affidabilità · "+(Value(disk,"FriendlyName")??"N/D")+" (DeviceId "+(Value(disk,"DeviceId")??"N/D")+")";
                try {
                    using var counters=disk.GetRelated("MSFT_StorageReliabilityCounter","MSFT_PhysicalDiskToStorageReliabilityCounter",null,null,null,null,false,new System.Management.EnumerationOptions{Timeout=TimeSpan.FromSeconds(5)});
                    int n=0;
                    foreach(ManagementObject counter in counters) using(counter) {
                        n++;
                        foreach(var field in new[]{"Temperature","Wear","PowerOnHours","ReadErrorsTotal","WriteErrorsTotal","ReadErrorsUncorrected","WriteErrorsUncorrected"})
                            storage.Add(new(group,field,Value(counter,field)??"N/D"));
                    }
                    if(n==0) storage.Add(new(group,"Contatori","N/D (non esposti dal driver)"));
                } catch(Exception ex) { warnings.Add(group+": "+ex.Message); }
            }
        } catch(Exception ex) {warnings.Add("Contatori associati ai dischi: "+ex.Message);}
        Query(hw,cim,"Win32_PageFileUsage","Paging","Name","AllocatedBaseSize","CurrentUsage","PeakUsage");
        Query(hw,@"root\cimv2\power","Win32_PowerPlan","Piano energia","ElementName","ElementName","IsActive");
        Query(storage,st,"MSFT_Partition","Partizione","DiskNumber","DiskNumber","PartitionNumber","DriveLetter","Size","IsBoot","IsSystem");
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