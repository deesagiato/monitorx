using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Diagnostics;
using System.Security.Principal;

namespace MonitorX;
public record ReleaseInfo(Version Version, Uri Archive, Uri Checksum);
public static class Updater
{
    public static readonly Version Current = new(0,1,8);
    private const string Repo="deesagiato/monitorx";
    private static readonly HttpClient Http=new(){Timeout=TimeSpan.FromMinutes(5)};
    static Updater() { Http.DefaultRequestHeaders.UserAgent.ParseAdd("MonitorX/"+Current); }
    public static async Task<ReleaseInfo?> Check(CancellationToken token)
    {
        using var response=await Http.GetAsync("https://api.github.com/repos/"+Repo+"/releases/latest",token);
        if(response.StatusCode==HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        using var doc=JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        var tag=doc.RootElement.GetProperty("tag_name").GetString() ?? "";
        if(!tag.StartsWith("v") || !Version.TryParse(tag[1..],out var version) || version<=Current || tag!="v"+version) return null;
        Uri? Get(string name) {
            foreach(var asset in doc.RootElement.GetProperty("assets").EnumerateArray()) {
                if(asset.GetProperty("name").GetString()!=name) continue;
                var url=asset.GetProperty("browser_download_url").GetString();
                if(url=="https://github.com/"+Repo+"/releases/download/"+tag+"/"+name) return new Uri(url);
            }
            return null;
        }
        var zip=Get("MonitorX-win-x64.zip"); var hash=Get("MonitorX-win-x64.zip.sha256");
        return zip!=null && hash!=null ? new(version,zip,hash) : throw new InvalidDataException("Release senza archivio o checksum verificabile.");
    }
    public static async Task<string> Install(ReleaseInfo release,CancellationToken token,IProgress<(double? Percent,string Status)>? progress=null)
    {
        using(var user=WindowsIdentity.GetCurrent())
            if(new WindowsPrincipal(user).IsInRole(WindowsBuiltInRole.Administrator)) throw new InvalidOperationException("Riavvia MonitorX senza privilegi amministrativi prima dell'aggiornamento.");
        var root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MonitorX","versions");
        Directory.CreateDirectory(root);
        var stage=Path.Combine(root,"stage-"+Guid.NewGuid().ToString("N"));
        var dest=Path.Combine(root,release.Version.ToString());
        Directory.CreateDirectory(stage);
        var archive=Path.Combine(stage,"package.zip"); var payload=Path.Combine(stage,"app");
        try {
            progress?.Report((null,"Verifica del checksum atteso…"));
            var checksum=(await Http.GetStringAsync(release.Checksum,token)).Trim();
            if(checksum.Length!=64 || !checksum.All(Uri.IsHexDigit)) throw new InvalidDataException("Checksum non valido.");
            using(var response=await Http.GetAsync(release.Archive,HttpCompletionOption.ResponseHeadersRead,token)) {
                response.EnsureSuccessStatusCode();
                if(response.Content.Headers.ContentLength>512*1024*1024) throw new InvalidDataException("Archivio troppo grande.");
                using var input=await response.Content.ReadAsStreamAsync(token);
                using var output=File.Create(archive);
                byte[] buffer=new byte[65536]; long n=0; int read; long? length=response.Content.Headers.ContentLength; var ticker=Stopwatch.StartNew();
                while((read=await input.ReadAsync(buffer,token))>0) { n+=read; if(n>512L*1024*1024) throw new InvalidDataException("Archivio troppo grande."); await output.WriteAsync(buffer.AsMemory(0,read),token); if(ticker.ElapsedMilliseconds>=200){ticker.Restart();double? percent=length>0?Math.Min(100,100d*n/length.Value):null;progress?.Report((percent,$"Download: {n/1048576d:0.0} MiB"+(length>0?$" / {length.Value/1048576d:0.0} MiB":"")));} }
            }
            progress?.Report((null,"Verifica SHA-256 del pacchetto…"));
            using(var file=File.OpenRead(archive)) {
                var computed=Convert.ToHexString(await SHA256.HashDataAsync(file,token));
                if(!computed.Equals(checksum,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Checksum non corrispondente.");
            }
            progress?.Report((null,"Estrazione e installazione di MonitorX…"));
            await Task.Run(()=>{
                Directory.CreateDirectory(payload);
                using var zip=ZipFile.OpenRead(archive);
                long total=0; int count=0;
                foreach(var entry in zip.Entries) {
                    token.ThrowIfCancellationRequested();
                    total+=entry.Length;
                    if(++count>10000 || total>1024L*1024*1024) throw new InvalidDataException("Limite estrazione superato.");
                    var path=Path.GetFullPath(Path.Combine(payload,entry.FullName));
                    if(!path.StartsWith(payload+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                       || entry.FullName.Contains(':') || ((entry.ExternalAttributes>>16)&0xF000)==0xA000) throw new InvalidDataException("Percorso archivio non valido.");
                    if(string.IsNullOrEmpty(entry.Name)) Directory.CreateDirectory(path);
                    else { Directory.CreateDirectory(Path.GetDirectoryName(path)!); entry.ExtractToFile(path,false); }
                }
            },token);
            var exe=Path.Combine(payload,"MonitorX.exe");
            if(!File.Exists(exe)) throw new InvalidDataException("Eseguibile mancante.");
            if(Directory.Exists(dest)) dest += "-"+Guid.NewGuid().ToString("N")[..8];
            Directory.Move(payload,dest);
            var installed=Path.Combine(dest,"MonitorX.exe");
            try {
                var shellType=Type.GetTypeFromProgID("WScript.Shell");
                if(shellType!=null) {
                    dynamic shell=Activator.CreateInstance(shellType)!;
                    dynamic shortcut=shell.CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs),"MonitorX.lnk"));
                    shortcut.TargetPath=installed; shortcut.WorkingDirectory=dest; shortcut.Save();
                }
            } catch { /* installation remains usable via its own executable */ }
            return installed;
        } finally { try { Directory.Delete(stage,true); } catch { } }
    }
}