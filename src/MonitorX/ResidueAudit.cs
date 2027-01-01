using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace MonitorX;

// Evidence only. No deletion, registry changes, task changes or service changes.
public static class ResidueAudit
{
    private static string Clean(string s)=>new string(s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());
    private static bool Within(string a,string b)=>a.Equals(b,StringComparison.OrdinalIgnoreCase)||a.StartsWith(b.TrimEnd('\\')+"\\",StringComparison.OrdinalIgnoreCase);
    internal static string? LocalPath(string? s){
        if(string.IsNullOrWhiteSpace(s)||s=="N/D")return null;
        try{
            s=Environment.ExpandEnvironmentVariables(s.Trim().Trim('"'));
            if(s.Length<3||!char.IsLetter(s[0])||s[1]!=':'||s[2]!='\\'||s.Contains('%'))return null;
            var p=Path.GetFullPath(s);
            return new DriveInfo(Path.GetPathRoot(p)!).DriveType==DriveType.Fixed?p:null;
        }catch{return null;}
    }
    internal static bool Missing(string? path){
        if(path==null)return false;
        // Only local, fixed volumes; access denied is not absence. Do not follow reparse ancestors.
        try{
            var parent=Path.GetDirectoryName(path);
            while(parent!=null){
                try{if((File.GetAttributes(parent)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)return false;}
                catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
                parent=Path.GetDirectoryName(parent);
            }
            File.GetAttributes(path);return false;
        }catch(FileNotFoundException){return true;}catch(DirectoryNotFoundException){return true;}catch{return false;}
    }
    private static string? Exe(string command){
        if(string.IsNullOrWhiteSpace(command))return null;
        command=Environment.ExpandEnvironmentVariables(command.Trim());
        if(command.StartsWith('"')){int end=command.IndexOf('"',1);return end>1?LocalPath(command[1..end]):null;}
        // Unquoted path containing spaces is ambiguous: skip it rather than guess.
        var first=command.Split(' ',StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first!=null&&first.EndsWith(".exe",StringComparison.OrdinalIgnoreCase)?LocalPath(first):null;
    }
    private static void Release(object? obj){try{if(obj!=null&&Marshal.IsComObject(obj))Marshal.FinalReleaseComObject(obj);}catch{}}
    public static ResidueResult Scan(CancellationToken cancel)
    {
        var warnings=new List<string>();var rows=new List<ResidueReading>();
        var timer=Stopwatch.StartNew();int visited=0;bool limited=false;
        bool More(){cancel.ThrowIfCancellationRequested();if(visited++>=15000||rows.Count>=1500||timer.Elapsed.TotalSeconds>=45){limited=true;return false;}return true;}
        var before=warnings.Count;var programs=SystemAudit.Programs(warnings);
        var inventoryOk=programs.Count>0&&warnings.Count==before;
        var known=programs.Select(p=>LocalPath(p.Location)).Where(p=>p!=null).Cast<string>().ToList();
        var names=programs.SelectMany(p=>new[]{Clean(p.Name),Clean(p.Publisher)}).Where(n=>n.Length>=4&&n!="nd").Distinct().ToList();
        var protectedNames=new HashSet<string>(new[]{"microsoft","windows","packages","packagecache","commonfiles","windowsapps","modifiablewindowsapps","programdata","applicationdata","temp","cache","google","adobe","nvidia","amd","intel","monitorx","systemvolumeinformation","recyclebin","fonts","drivers","microsoftshared","programs","dotnet","referenceassemblies","vstplugins","msbuild","internetexplorer","nuget","usoprivate","usoshared","softwaredistribution","virtualstore","wtablet","isolatedstorage","backup","iloklicensemanager","spitfireaudio","steinberg","vmix","vmixndihelper","syncrosoft","elicenser","digidesign","avid","redgiant","nativeaccess2updater","windowsdefender","windowsmail","windowsmediaplayer","windowsnt","windowsphotoviewer","windowspowershell"},StringComparer.OrdinalIgnoreCase);
        var roots=new[]{Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)};
        if(inventoryOk)foreach(var root in roots.Where(r=>!string.IsNullOrEmpty(r)).Distinct(StringComparer.OrdinalIgnoreCase)){
            if(limited)break;
            try{
                if((File.GetAttributes(root)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)continue;
                foreach(var path in Directory.EnumerateDirectories(root)){
                    if(!More())break;
                    try{
                        var name=Path.GetFileName(path);var key=Clean(name);
                        if(key.Length<4||key.StartsWith("windows",StringComparison.Ordinal)||protectedNames.Contains(key)||name.StartsWith('.')||(File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.System|FileAttributes.Hidden))!=0)continue;
                        if(known.Any(p=>Within(path,p)||Within(p,path))||names.Any(n=>n.Contains(key,StringComparison.Ordinal)||key.Contains(n,StringComparison.Ordinal)))continue;
                        rows.Add(new("Cartella non associata",name,path,"Da verificare","Nessuna corrispondenza evidente nel registro programmi. Può appartenere a software portatile, plugin, app Store, dati o programmi ancora installati.",Modified:Directory.GetLastWriteTime(path)));
                    }catch(IOException){}catch(UnauthorizedAccessException){}
                }
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){warnings.Add(root+": "+ex.Message);}
        }
        else warnings.Add("Inventario programmi incompleto: identificazione cartelle non associate saltata.");
        // Known temp/cache locations only, count logical bytes without opening file contents.
        var local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var caches=new[]{(Path.GetTempPath(),"File temporanei utente"),(Path.Combine(local,"Adobe","Common","Media Cache Files"),"Cache media Adobe"),(Path.Combine(roaming,"Adobe","Common","Media Cache Files"),"Cache media Adobe"),(Path.Combine(local,"D3DSCache"),"Cache shader Direct3D"),(Path.Combine(local,"NVIDIA","DXCache"),"Cache shader NVIDIA")};
        foreach(var (path,name) in caches.DistinctBy(x=>x.Item1,StringComparer.OrdinalIgnoreCase)){
            if(limited)break;
            if(LocalPath(path)==null||!Directory.Exists(path))continue;
            long bytes=0;int files=0,skipped=0;
            var pending=new Stack<(string,int)>();pending.Push((path,0));
            while(pending.Count>0&&!limited){
                var (dir,depth)=pending.Pop();
                try{
                    if((File.GetAttributes(dir)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0){skipped++;continue;}
                    foreach(var entry in Directory.EnumerateFileSystemEntries(dir)){
                        if(!More())break;
                        try{
                            var attr=File.GetAttributes(entry);if((attr&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0){skipped++;continue;}
                            if((attr&FileAttributes.Directory)!=0){if(depth<24&&pending.Count<10000)pending.Push((entry,depth+1));else skipped++;}
                            else{bytes+=new FileInfo(entry).Length;files++;}
                        }catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
                    }
                }catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
            }
            rows.Add(new("Temp/cache",name,path,"Verificare prima di pulire","Percorso cache noto; chiudere l'app e usare la sua pulizia integrata. File in uso, progetti e cache personalizzate non identificabili. "+((limited||skipped>0)?"Dimensione parziale.":""),bytes,files));
        }
        if(!limited)foreach(var svc in SystemAudit.Services(new(),warnings)){
            if(!More())break;
            var path=Exe(svc.Path);
            if(Missing(path))rows.Add(new("Servizio",svc.DisplayName,path!,"Non rimuovere automaticamente","Eseguibile del servizio non trovato. Stato: "+svc.State+"; avvio: "+svc.StartMode+". Verificare con il produttore."));
        }
        if(!limited)foreach(var hive in new[]{RegistryHive.LocalMachine,RegistryHive.CurrentUser})
            foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
                foreach(var suffix in new[]{"Run","RunOnce"}){
                    try{
                        using var root=RegistryKey.OpenBaseKey(hive,view);using var key=root.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\"+suffix);
                        if(key==null)continue;
                        foreach(var name in key.GetValueNames()){
                            if(!More())break;
                            var path=Exe(key.GetValue(name)?.ToString()??"");
                            if(Missing(path))rows.Add(new("Avvio",name,path!,"Da verificare","Riferimento "+hive+" / "+view+" / "+suffix+" con eseguibile locale non trovato. Stato abilitato non verificato."));
                        }
                    }catch(Exception ex)when(ex is not OperationCanceledException){warnings.Add("Avvio: "+ex.Message);}
                }
        if(!limited){
            object? service=null,root=null;
            void Walk(object folder,int depth){
                if(depth>12){limited=true;return;}if(!More())return;object? tasks=null,folders=null;
                try{
                    dynamic f=folder;tasks=f.GetTasks(1);dynamic ts=tasks!;
                    for(int i=1;i<=(int)ts.Count&&!limited;i++){
                        if(!More())break;object? task=null,definition=null,actions=null;
                        try{
                            task=ts.Item(i);dynamic t=task!;definition=t.Definition;dynamic d=definition!;actions=d.Actions;dynamic a=actions!;
                            for(int j=1;j<=(int)a.Count&&j<=20;j++){object? action=null;try{action=a.Item(j);dynamic ac=action!;
                                if((int)ac.Type==0){string? path=LocalPath((string)ac.Path);if(Missing(path))rows.Add(new("Attività pianificata",(string)t.Path,path!,"Non rimuovere automaticamente","Azione eseguibile locale non trovata. Verificare il programma e le dipendenze."));}
                            }finally{Release(action);}}
                        }catch(Exception ex)when(ex is not OperationCanceledException){if(warnings.Count<50)warnings.Add("Attività: "+ex.Message);}
                        finally{Release(actions);Release(definition);Release(task);}
                    }
                    folders=f.GetFolders(0);dynamic fs=folders!;
                    for(int i=1;i<=(int)fs.Count&&!limited;i++){object? child=null;try{child=fs.Item(i);Walk(child!,depth+1);}finally{Release(child);}}
                }finally{Release(tasks);Release(folders);}
            }
            try{
                service=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service")!);dynamic s=service!;s.Connect();root=s.GetFolder("\\");Walk(root!,0);
            }catch(Exception ex)when(ex is not OperationCanceledException){warnings.Add("Utilità di pianificazione: "+ex.Message);}
            finally{Release(root);Release(service);}
        }
        return new(DateTimeOffset.Now,rows.DistinctBy(x=>(x.Kind,x.Name,x.Path)).OrderBy(x=>x.Kind).ThenByDescending(x=>x.Bytes).ThenBy(x=>x.Name).ToList(),warnings.Distinct().Take(50).ToList(),visited,limited);
    }
    public static DuplicateResult Duplicates(string root,CancellationToken cancel){
        var candidates=new List<(string Path,long Bytes)>();
        var pending=new Stack<string>();pending.Push(root);int visited=0,skipped=0;bool limited=false;long hashed=0;
        var timer=Stopwatch.StartNew();
        while(pending.Count>0&&!limited){
            var dir=pending.Pop();
            try{
                if((File.GetAttributes(dir)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0){skipped++;continue;}
                foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
                    cancel.ThrowIfCancellationRequested();if(++visited>10000||timer.Elapsed.TotalSeconds>=30){limited=true;break;}
                    try{
                        var a=File.GetAttributes(path);if((a&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0){skipped++;continue;}
                        if((a&FileAttributes.Directory)!=0)pending.Push(path);
                        else{long size=new FileInfo(path).Length;if(size>0&&size<=64L*1024*1024)candidates.Add((path,size));else skipped++;}
                    }catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
                }
            }catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
        }
        var groups=new Dictionary<string,List<DuplicateEntry>>();
        foreach(var group in candidates.GroupBy(x=>x.Bytes).Where(g=>g.Count()>1)){
            foreach(var item in group){
                cancel.ThrowIfCancellationRequested();
                if(timer.Elapsed.TotalSeconds>=45||hashed+item.Bytes>512L*1024*1024){limited=true;break;}
                try{
                    if((File.GetAttributes(item.Path)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0){skipped++;continue;}
                    using var stream=File.Open(item.Path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(stream.Length!=item.Bytes){skipped++;continue;}
                    var hash=Convert.ToHexString(SHA256.HashData(stream));hashed+=item.Bytes;
                    var id=item.Bytes+":"+hash;
                    if(!groups.TryGetValue(id,out var list))groups[id]=list=new();
                    list.Add(new(hash[..12],item.Path,item.Bytes));
                }catch(IOException){skipped++;}catch(UnauthorizedAccessException){skipped++;}
            }
            if(timer.Elapsed.TotalSeconds>=45||hashed>=512L*1024*1024)break;
        }
        return new(root,groups.Values.Where(g=>g.Count>1).OrderByDescending(g=>g[0].Bytes).SelectMany(g=>g).ToList(),visited,hashed,limited,skipped);
    }
}
