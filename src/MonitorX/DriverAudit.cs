using System.IO;
using System.Management;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text;
using System.Globalization;

namespace MonitorX;
public static class DriverAudit
{
    private record Baseline(List<DriverReading> Drivers,List<DriverChange> Changes);
    private static readonly string HistoryPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MonitorX","driver-history.json");
    public static DriverAuditResult Read()
    {
        var warnings=new List<string>(); var rows=new List<DriverReading>();
        var entities=new Dictionary<string,(uint? Code,bool? Present,List<string> Ids)>(StringComparer.OrdinalIgnoreCase);
        try {
            using var search=new ManagementObjectSearcher(@"root\cimv2","SELECT DeviceID,HardwareID,CompatibleID,ConfigManagerErrorCode,Present FROM Win32_PnPEntity");
            search.Options.Timeout=TimeSpan.FromSeconds(10);
            using var result=search.Get();
            foreach(ManagementObject row in result) using(row) {
                var id=Value(row,"DeviceID"); if(id=="N/D")continue;
                var ids=new List<string>();
                foreach(string field in new[]{"HardwareID","CompatibleID"}) try {
                    if(row[field] is string[] values) ids.AddRange(values.Where(v=>!string.IsNullOrWhiteSpace(v)));
                } catch {}
                entities[id]=(uint.TryParse(Value(row,"ConfigManagerErrorCode"),out var code)?code:null,TryBool(row,"Present"),ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
            }
        } catch(Exception ex){warnings.Add("Dispositivi PnP: "+ex.Message);}
        bool complete=true;
        try {
            using var search=new ManagementObjectSearcher(@"root\cimv2","SELECT DeviceID,DeviceName,DeviceClass,DriverProviderName,DriverVersion,DriverDate,InfName,IsSigned FROM Win32_PnPSignedDriver");
            search.Options.Timeout=TimeSpan.FromSeconds(15);
            using var result=search.Get();
            foreach(ManagementObject row in result) using(row) {
                var id=Value(row,"DeviceID"); if(id=="N/D")continue;
                var extra=entities.GetValueOrDefault(id);
                string date=Value(row,"DriverDate");
                try{date=ManagementDateTimeConverter.ToDateTime(date).ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}catch{}
                rows.Add(new(id,Value(row,"DeviceName"),Value(row,"DeviceClass"),Value(row,"DriverProviderName"),Value(row,"DriverVersion"),date,Value(row,"InfName"),TryBool(row,"IsSigned"),extra.Code,extra.Present,extra.Ids??new List<string>()));
            }
        }catch(Exception ex){complete=false;warnings.Add("Driver: "+ex.Message);}
        rows=rows.GroupBy(x=>(x.DeviceId.ToUpperInvariant(),x.Inf,x.Version)).Select(g=>g.First()).OrderBy(x=>x.Class).ThenBy(x=>x.Name).ToList();
        var now=DateTimeOffset.Now; var changes=new List<DriverChange>();
        try {
            Baseline? old=null;
            if(File.Exists(HistoryPath)) {
                if(new FileInfo(HistoryPath).Length>8*1024*1024) throw new InvalidDataException("Storico driver oltre limite.");
                old=JsonSerializer.Deserialize<Baseline>(File.ReadAllText(HistoryPath));
            }
            if(old!=null) {
                changes.AddRange(old.Changes);
                if(complete && rows.Count>0) {
                    var previous=old.Drivers.GroupBy(d=>d.DeviceId,StringComparer.OrdinalIgnoreCase).ToDictionary(g=>g.Key,g=>g.First(),StringComparer.OrdinalIgnoreCase);
                    foreach(var d in rows.GroupBy(x=>x.DeviceId,StringComparer.OrdinalIgnoreCase).Select(g=>g.First())) {
                        if(previous.TryGetValue(d.DeviceId,out var p) && p.Version!="N/D" && d.Version!="N/D" && (p.Version!=d.Version || p.Inf!=d.Inf))
                            changes.Add(new(now,d.DeviceId,d.Name,p.Version,d.Version,p.Inf,d.Inf));
                    }
                }
            }
            changes=changes.OrderByDescending(c=>c.Detected).Take(500).ToList();
            if(complete && rows.Count>0) {
                Directory.CreateDirectory(Path.GetDirectoryName(HistoryPath)!);
                var temp=HistoryPath+"."+Guid.NewGuid().ToString("N")+".tmp";
                try{File.WriteAllText(temp,JsonSerializer.Serialize(new Baseline(rows,changes)));File.Move(temp,HistoryPath,true);}
                finally{try{File.Delete(temp);}catch{}}
            }
        }catch(Exception ex){warnings.Add("Storico driver: "+ex.Message);}
        var events=new List<EventReading>();
        try {
            var start=DateTime.UtcNow.AddDays(-14).ToString("yyyy-MM-ddTHH:mm:ss.fffZ",CultureInfo.InvariantCulture);
            var filter="*[System[(Level=1 or Level=2 or Level=3) and TimeCreated[@SystemTime >= '"+start+"'] and (Provider[@Name='Display'] or Provider[@Name='nvlddmkm'] or Provider[@Name='amdkmdag'] or Provider[@Name='Microsoft-Windows-Kernel-PnP'] or Provider[@Name='Microsoft-Windows-WHEA-Logger'] or Provider[@Name='disk'] or Provider[@Name='stornvme'] or Provider[@Name='storahci'])]]";
            var query=new EventLogQuery("System",PathType.LogName,filter){ReverseDirection=true};
            using var reader=new EventLogReader(query);
            for(int i=0;i<60;i++) {
                using var ev=reader.ReadEvent();if(ev==null)break;
                string msg;try{msg=ev.FormatDescription()??"N/D";}catch{msg="N/D";}
                events.Add(new(ev.TimeCreated??DateTime.MinValue,"System",ev.ProviderName??"",ev.Id,msg));
            }
        } catch(Exception ex){warnings.Add("Eventi driver/hardware: "+ex.Message);}
        return new(now,rows,changes,warnings,events);
    }
    private static string Value(ManagementObject row,string field) {try{return row[field]?.ToString()??"N/D";}catch{return "N/D";}}
    private static bool? TryBool(ManagementObject row,string field) {try{return row[field] is bool b?b:null;}catch{return null;}}
    private static void Release(object? obj) {try{if(obj!=null&&Marshal.IsComObject(obj)) Marshal.FinalReleaseComObject(obj);}catch{}}
    public static DriverUpdateResult SearchUpdates()
    {
        var candidates=new List<DriverCandidate>(); object? session=null,searcher=null,result=null,collection=null;
        try {
            var type=Type.GetTypeFromProgID("Microsoft.Update.Session")??throw new InvalidOperationException("Windows Update Agent non disponibile.");
            session=Activator.CreateInstance(type)??throw new InvalidOperationException("Sessione Windows Update non disponibile.");
            dynamic s=session; s.ClientApplicationID="MonitorX - driver scan";
            searcher=s.CreateUpdateSearcher(); dynamic q=searcher!;
            q.Online=true;
            result=q.Search("IsInstalled=0 and Type='Driver' and IsHidden=0");
            dynamic r=result!; int code=(int)r.ResultCode;
            collection=r.Updates; dynamic updates=collection!;
            int count=(int)updates.Count;
            for(int i=0;i<Math.Min(count,500);i++) {
                object? update=null,identity=null;
                try {
                    update=updates.Item(i); dynamic u=update!;
                    string Get(Func<object?> value) {try{return value()?.ToString()??"N/D";}catch{return "N/D";}}
                    string title=Get(()=>u.Title),provider=Get(()=>u.DriverProvider),model=Get(()=>u.DriverModel),id=Get(()=>u.DriverHardwareID);
                    string date="N/D";try{if(u.DriverVerDate is DateTime dt)date=dt.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);}catch{}
                    string updateId="N/D"; try{identity=u.Identity;dynamic ident=identity!;updateId=Get(()=>ident.UpdateID);}catch{}
                    int? revision=null; bool? downloaded=null;
                    try{dynamic ident=identity!;revision=(int)ident.RevisionNumber;}catch{}
                    try{downloaded=(bool)u.IsDownloaded;}catch{}
                    candidates.Add(new(title,provider,model,id,date,updateId,revision,downloaded));
                } finally {Release(identity);Release(update);}
            }
            string status=code==2?"Ricerca riuscita":$"Risultato Windows Update {code} (potenzialmente parziale)";
            if(count>500)status+=" · limite 500 risultati";
            return new(DateTimeOffset.Now,candidates,status+" · "+candidates.Count+" candidati");
        } catch(Exception ex) {return new(DateTimeOffset.Now,candidates,"Ricerca non completata: "+ex.Message);}
        finally {Release(collection);Release(result);Release(searcher);Release(session);}
    }
    // Only the exact driver revision offered by Windows Update may be acted on.
    public static DriverTransfer Transfer(DriverCandidate candidate,bool install,Func<string,bool> consent,Action<string> progress)
    {
        if(!Guid.TryParse(candidate.UpdateId,out var id)||candidate.Revision is not int revision||revision<0)
            throw new InvalidOperationException("Identità/revisione non disponibile. Ripeti la ricerca.");
        using(var user=System.Security.Principal.WindowsIdentity.GetCurrent())
            if(!new System.Security.Principal.WindowsPrincipal(user).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator))
                throw new InvalidOperationException("Avvia MonitorX come amministratore.");
        object? session=null,searcher=null,result=null,collection=null,update=null,identity=null,selected=null,worker=null,outcome=null,itemOutcome=null,behavior=null;
        string action=install?"Installazione":"Download";
        DriverTransfer Report(string status,int? code=null,int? hr=null,bool? cached=null,bool reboot=false) =>
            new(DateTimeOffset.Now,id.ToString(),revision,candidate.Title,action,status,code,hr,cached,reboot);
        try {
            object Create(string progId)=>Activator.CreateInstance(Type.GetTypeFromProgID(progId)??throw new InvalidOperationException("Windows Update non disponibile."))!;
            progress("Verifica aggiornamento e revisione con Windows Update…");
            session=Create("Microsoft.Update.Session");dynamic s=session;s.ClientApplicationID="MonitorX - driver";
            searcher=s.CreateUpdateSearcher();dynamic q=searcher!;q.Online=true;
            result=q.Search($"IsInstalled=0 and Type='Driver' and IsHidden=0 and UpdateID='{id:D}' and RevisionNumber={revision}");
            dynamic r=result!;
            if((int)r.ResultCode!=2)return Report("Verifica Windows Update non riuscita.",(int)r.ResultCode);
            collection=r.Updates;dynamic rows=collection!;
            if((int)rows.Count!=1)return Report("Aggiornamento non più disponibile o già installato. Ripeti la ricerca.");
            update=rows.Item(0);dynamic u=update!;identity=u.Identity;dynamic ident=identity!;
            if(!Guid.TryParse((string)ident.UpdateID,out var actual)||actual!=id||(int)ident.RevisionNumber!=revision
                ||(int)u.Type!=2||!string.Equals((string)u.Title,candidate.Title,StringComparison.Ordinal)
                ||!string.Equals((string)u.DriverHardwareID,candidate.HardwareId,StringComparison.OrdinalIgnoreCase))
                return Report("Il candidato è cambiato: ripeti la ricerca.");
            bool cached=(bool)u.IsDownloaded;
            if(install&&!cached)return Report("Pacchetto non più in cache: scaricalo di nuovo.",cached:false);
            if(!install&&cached)return Report("Già scaricato nella cache Windows Update.",2,0,true);
            if(!(bool)u.EulaAccepted) {
                string license=(string)u.EulaText;
                if(string.IsNullOrWhiteSpace(license)||!consent(license))return Report("Licenza non accettata: nessuna operazione eseguita.",cached:cached);
                u.AcceptEula();
            }
            selected=Create("Microsoft.Update.UpdateColl");dynamic list=selected;list.Add(update);
            if(install) {
                behavior=u.InstallationBehavior;dynamic b=behavior!;
                if((bool)b.CanRequestUserInput)return Report("Il driver può richiedere interazione: usa Windows Update.",cached:true);
                worker=s.CreateUpdateInstaller();dynamic i=worker!;
                i.Updates=selected;i.AllowSourcePrompts=false;
                if((bool)i.RebootRequiredBeforeInstallation)return Report("Windows richiede un riavvio prima di installare.",cached:true,reboot:true);
                if((bool)i.IsBusy)return Report("Windows Update è già occupato.",cached:true);
                progress("Installazione del driver in corso. Non spegnere il PC…");
                outcome=i.Install();dynamic o=outcome!;
                itemOutcome=o.GetUpdateResult(0);dynamic item=itemOutcome!;
                int code=(int)o.ResultCode, itemCode=(int)item.ResultCode, hr=(int)item.HResult;
                bool reboot=(bool)o.RebootRequired;
                return Report(code==2&&itemCode==2&&hr==0?"Installazione riuscita.":"Installazione non confermata o parziale.",itemCode,hr,null,reboot);
            } else {
                worker=s.CreateUpdateDownloader();dynamic d=worker!;
                d.Updates=selected;
                progress("Download del driver nella cache Windows Update…");
                outcome=d.Download();dynamic o=outcome!;
                itemOutcome=o.GetUpdateResult(0);dynamic item=itemOutcome!;
                int code=(int)o.ResultCode,itemCode=(int)item.ResultCode,hr=(int)item.HResult;
                cached=(bool)u.IsDownloaded;
                return Report(code==2&&itemCode==2&&hr==0&&cached?"Download completato.":"Download non confermato o parziale.",itemCode,hr,cached);
            }
        } catch(Exception ex){return Report(action+" non riuscito: "+ex.Message,hr:ex.HResult);}
        finally{Release(itemOutcome);Release(outcome);Release(worker);Release(selected);Release(behavior);Release(identity);Release(update);Release(collection);Release(result);Release(searcher);Release(session);}
    }
    public static async Task<DriverLocalPackages> LocalPackages(DriverReading driver,CancellationToken cancel)
    {
        if(string.IsNullOrWhiteSpace(driver.DeviceId)||driver.DeviceId.Length>1024) throw new InvalidOperationException("ID dispositivo non valido.");
        var psi=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"pnputil.exe")){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true};
        try{Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);psi.StandardOutputEncoding=Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage);psi.StandardErrorEncoding=psi.StandardOutputEncoding;}catch{}
        foreach(var arg in new[]{"/enum-devices","/instanceid",driver.DeviceId,"/drivers"})psi.ArgumentList.Add(arg);
        using var p=Process.Start(psi)??throw new InvalidOperationException("PnPUtil non avviato.");
        var output=p.StandardOutput.ReadToEndAsync();var error=p.StandardError.ReadToEndAsync();
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(cancel);timeout.CancelAfter(TimeSpan.FromSeconds(30));
        try{await p.WaitForExitAsync(timeout.Token);}
        catch(OperationCanceledException){try{p.Kill();}catch{} if(cancel.IsCancellationRequested)throw;return new(DateTimeOffset.Now,driver.DeviceId,driver.Name,"Timeout PnPUtil",null);}
        var text=(await output)+"\n"+(await error);
        return new(DateTimeOffset.Now,driver.DeviceId,driver.Name,text.Length>100000?text[..100000]+"\n[Output limitato]":text,p.ExitCode);
    }
}