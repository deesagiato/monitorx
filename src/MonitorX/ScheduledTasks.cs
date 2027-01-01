using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using System.Runtime.InteropServices;
namespace MonitorX;

// Local Task Scheduler API. No task execution, creation, deletion or credential changes.
public static class ScheduledTasks
{
    private record Saved(string Path,string Fingerprint,DateTimeOffset Time);
    private static readonly string Journal=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MonitorX","tasks-disabled.json");
    private static List<Saved> Load(){
        if(!File.Exists(Journal))return new();
        if(new FileInfo(Journal).Length>2*1024*1024)throw new InvalidDataException("Registro ripristino troppo grande.");
        return JsonSerializer.Deserialize<List<Saved>>(File.ReadAllText(Journal))??new();
    }
    private static void Save(List<Saved> rows){
        if(rows.Count>500)throw new InvalidOperationException("Registro ripristino pieno.");
        Directory.CreateDirectory(Path.GetDirectoryName(Journal)!);var temp=Journal+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,JsonSerializer.Serialize(rows));File.Move(temp,Journal,true);}finally{try{File.Delete(temp);}catch{}}
    }
    private static void Release(object? obj){try{if(obj!=null&&Marshal.IsComObject(obj))Marshal.FinalReleaseComObject(obj);}catch{}}
    private static string Fingerprint(string xml){
        var doc=XDocument.Parse(xml);var root=doc.Root??throw new InvalidDataException("Definizione assente.");
        foreach(var e in root.Elements().Where(x=>x.Name.LocalName=="Settings").Elements().Where(x=>x.Name.LocalName=="Enabled").ToList())e.Remove();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(doc.ToString(SaveOptions.DisableFormatting))));
    }
    private static bool Protected(string path,string author,List<TaskActionReading> actions){
        if(path.StartsWith(@"\Microsoft\",StringComparison.OrdinalIgnoreCase)||path.StartsWith(@"\ASUS\",StringComparison.OrdinalIgnoreCase))return true;
        string combined=path+" "+author+" "+string.Join(" ",actions.Select(a=>a.Path));
        return new[]{"Microsoft","Windows","Defender","Firewall","Avast","AVG","Norton","Symantec","Security","ASUS","FanControl","BitLocker","CrowdStrike","SentinelOne","ESET","McAfee","Kaspersky","Malwarebytes","Sophos","Trend Micro","Bitdefender","Panda","Webroot"}.Any(s=>combined.Contains(s,StringComparison.OrdinalIgnoreCase));
    }
    private static bool KnownMissingProgram(string path,string author,List<TaskActionReading> actions){
        if(actions.Count==0||actions.Any(a=>a.Missing!=true))return false;
        // Limit write operations to reviewed, unused software families. Other tasks can be inspected in Windows.
        string[] families={"east-tec","cfos","iobit","teamviewer","supremo","skype","opera","origin","overwolf","blender","razer","ds4windows","inputmapper","ccleaner"};
        return families.Any(f=>actions.All(a=>a.Path.Contains(f,StringComparison.OrdinalIgnoreCase))||
           (path.Contains(f,StringComparison.OrdinalIgnoreCase)&&actions.All(a=>a.Path.Contains(f,StringComparison.OrdinalIgnoreCase))));
    }
    private static DateTime? ReadDate(Func<object?> value){
        try{var d=Convert.ToDateTime(value());return d.Year>=2000?d:null;}catch{return null;}
    }
    private static ScheduledTaskReading Read(object task,List<Saved> saved){
        dynamic t=task;object? definition=null,registration=null,actions=null,triggers=null;
        try{
            string path=(string)t.Path;bool enabled=(bool)t.Enabled;int state=(int)t.State;
            string stateName=state switch{1=>"Disattivato",2=>"In coda",3=>"Pronto",4=>"In esecuzione",_=>"N/D"};
            string result;try{result=$"0x{unchecked((uint)(int)t.LastTaskResult):X8}";}catch{result="N/D";}
            string xml=(string)t.Xml;string fingerprint=Fingerprint(xml);
            definition=t.Definition;dynamic d=definition!;
            registration=d.RegistrationInfo;dynamic ri=registration!;string author=(string?)ri.Author??"";
            actions=d.Actions;dynamic a=actions!;var list=new List<TaskActionReading>();
            int actionCount=(int)a.Count;
            for(int j=1;j<=Math.Min(40,actionCount);j++){
                object? action=null;
                try{action=a.Item(j);dynamic ac=action!;
                    if((int)ac.Type==0){
                        string cmd=(string?)ac.Path??"";string? p=ResidueAudit.LocalPath(cmd);
                        bool? missing=p==null?null:ResidueAudit.Missing(p)?true:File.Exists(p)?false:null;
                        list.Add(new(cmd,(string?)ac.Arguments??"",missing));
                    }else list.Add(new("Azione non eseguibile (tipo "+(int)ac.Type+")","",null));
                }finally{Release(action);}
            }
            if(actionCount>40)list.Add(new("Altre azioni non analizzate","",null));
            triggers=d.Triggers;dynamic tr=triggers!;var ts=new List<string>();
            for(int i=1;i<=Math.Min(20,(int)tr.Count);i++){
                object? trigger=null,repetition=null;try{trigger=tr.Item(i);dynamic g=trigger!;
                    int type=(int)g.Type;string label=type switch{0=>"Evento",1=>"Una volta",2=>"Giornaliera",3=>"Settimanale",4=>"Mensile",5=>"Mensile",6=>"Inattività",7=>"Registrazione/modifica",8=>"Avvio",9=>"Accesso",11=>"Sessione",_=>"Tipo "+type};
                    try{repetition=g.Repetition;dynamic rr=repetition!;string interval=(string?)rr.Interval??"";if(interval.Length>0)label+=" · ripete "+interval;}catch{}
                    if(type is 2 or 3)try{label+=type==2?$" ogni {(int)g.DaysInterval} g":$" ogni {(int)g.WeeksInterval} sett";}catch{}
                    ts.Add(label);
                }finally{Release(repetition);Release(trigger);}
            }
            bool protect=Protected(path,author,list);bool missingAny=list.Any(x=>x.Missing==true);
            bool canDisable=enabled&&state is not 4 and not 2&&!protect&&KnownMissingProgram(path,author,list);
            bool canRestore=!enabled&&!protect&&saved.Any(x=>x.Path.Equals(path,StringComparison.OrdinalIgnoreCase)&&x.Fingerprint==fingerprint);
            string note=protect?"Protetta: nessuna modifica dall'app":!enabled?"Già disattivata":missingAny?"Eseguibile locale mancante":result=="0x80070002"?"Ultimo risultato: file non trovato (azione o dipendenza da verificare)":"";
            if(missingAny&&!canDisable&&enabled&&!protect)note+=" · solo verifica manuale";
            return new(path,author,enabled,stateName,ReadDate(()=>t.LastRunTime),ReadDate(()=>t.NextRunTime),result,string.Join(" / ",ts),list,note,canDisable,canRestore,fingerprint);
        }finally{Release(triggers);Release(actions);Release(registration);Release(definition);}
    }
    public static ScheduledTaskAudit Scan(CancellationToken cancel){
        var rows=new List<ScheduledTaskReading>();var warnings=new List<string>();bool limited=false;var watch=Stopwatch.StartNew();
        object? service=null,root=null;List<Saved> saved;
        try{saved=Load();}catch(Exception ex){saved=new();warnings.Add("Registro ripristino: "+ex.Message);}
        bool More(){cancel.ThrowIfCancellationRequested();if(rows.Count>=2500||watch.Elapsed.TotalSeconds>=40){limited=true;return false;}return true;}
        void Walk(object folder,int depth){
            if(depth>20){limited=true;return;}if(!More())return;
            object? tasks=null,folders=null;
            try{
                dynamic f=folder;tasks=f.GetTasks(1);dynamic ts=tasks!;
                for(int i=1;i<=(int)ts.Count&&!limited;i++){if(!More())break;object? task=null;try{task=ts.Item(i);rows.Add(Read(task!,saved));}catch(Exception ex)when(ex is not OperationCanceledException){if(warnings.Count<50)warnings.Add("Attività: "+ex.Message);}finally{Release(task);}}
                folders=f.GetFolders(0);dynamic fs=folders!;
                for(int i=1;i<=(int)fs.Count&&!limited;i++){object? child=null;try{child=fs.Item(i);Walk(child!,depth+1);}catch(Exception ex)when(ex is not OperationCanceledException){if(warnings.Count<50)warnings.Add("Cartella attività: "+ex.Message);}finally{Release(child);}}
            }finally{Release(folders);Release(tasks);}
        }
        try{service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!);dynamic s=service!;s.Connect();root=s.GetFolder("\\");Walk(root!,0);}
        catch(Exception ex)when(ex is not OperationCanceledException){warnings.Add(ex.Message);}
        finally{Release(root);Release(service);}
        return new(DateTimeOffset.Now,rows.OrderByDescending(x=>x.CanDisable).ThenByDescending(x=>x.Enabled).ThenBy(x=>x.Path).ToList(),warnings,limited);
    }
    public static TaskChange Change(ScheduledTaskReading row,bool enable){
        using var identity=WindowsIdentity.GetCurrent();
        if(!new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator))throw new InvalidOperationException("Avvia come amministratore.");
        var saved=Load();object? service=null,folder=null,task=null;
        try{
            service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!);dynamic s=service!;s.Connect();
            int split=row.Path.LastIndexOf('\\');if(split<0||split==row.Path.Length-1)throw new InvalidDataException("Percorso attività non valido.");
            folder=s.GetFolder(split==0?"\\":row.Path[..split]);dynamic f=folder!;task=f.GetTask(row.Path[(split+1)..]);dynamic t=task!;
            var current=Read(task!,saved);
            if(!current.Path.Equals(row.Path,StringComparison.OrdinalIgnoreCase)||current.Fingerprint!=row.Fingerprint||current.Enabled!=row.Enabled)throw new InvalidOperationException("Attività cambiata. Ripeti la scansione.");
            if(enable){
                if(!current.CanRestore)throw new InvalidOperationException("Ripristino consentito solo per attività disabilitate da MonitorX e non modificate.");
                t.Enabled=true;if(!(bool)t.Enabled)throw new InvalidOperationException("Riattivazione non confermata.");
                saved.RemoveAll(x=>x.Path.Equals(row.Path,StringComparison.OrdinalIgnoreCase));Save(saved);
            }else{
                if(!current.CanDisable)throw new InvalidOperationException("Attività non idonea alla disattivazione integrata; verifica manuale.");
                // Persist rollback intent before changing any setting.
                saved.RemoveAll(x=>x.Path.Equals(row.Path,StringComparison.OrdinalIgnoreCase));saved.Add(new(row.Path,row.Fingerprint,DateTimeOffset.Now));Save(saved);
                t.Enabled=false;if((bool)t.Enabled)throw new InvalidOperationException("Disattivazione non confermata.");
            }
            return new(row.Path,row.Fingerprint,DateTimeOffset.Now,enable?"Riattivazione":"Disattivazione","Confermata");
        }finally{Release(task);Release(folder);Release(service);}
    }
}
