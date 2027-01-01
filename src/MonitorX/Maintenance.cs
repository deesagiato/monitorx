using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;

namespace MonitorX;
public static class Maintenance
{
    public static FolderScan Scan(string root,CancellationToken cancel)
    {
        var empty=new List<string>(); var pending=new Stack<(string Path,int Depth)>(); pending.Push((root,0));
        int visited=0,skipped=0; bool limited=false;
        while(pending.Count>0) {
            cancel.ThrowIfCancellationRequested();
            if(visited>=50000 || empty.Count>=5000) { limited=true; break; }
            var (path,depth)=pending.Pop(); visited++;
            try {
                var attr=File.GetAttributes(path);
                if((attr & FileAttributes.ReparsePoint)!=0) { skipped++; continue; }
                bool hasEntries=false;
                foreach(var entry in Directory.EnumerateFileSystemEntries(path)) {
                    cancel.ThrowIfCancellationRequested();
                    hasEntries=true;
                    var a=File.GetAttributes(entry);
                    if((a & FileAttributes.Directory)!=0) {
                        if((a & FileAttributes.ReparsePoint)!=0 || depth>=64 || pending.Count>=50000) { skipped++; limited=true; }
                        else pending.Push((entry,depth+1));
                    }
                }
                if(!hasEntries && depth>0) empty.Add(path);
            } catch(IOException) { skipped++; } catch(UnauthorizedAccessException) { skipped++; }
        }
        return new(root,empty,visited,skipped,limited);
    }
    public static CpuBenchmark Benchmark(CancellationToken cancel)
    {
        double Measure(int workers) {
            var watch=Stopwatch.StartNew(); long total=0;
            Parallel.For(0,workers,new ParallelOptions{MaxDegreeOfParallelism=workers,CancellationToken=cancel}, i=>{
                var input=new byte[65536]; var output=new byte[32]; input[0]=(byte)i; long bytes=0;
                while(watch.Elapsed.TotalSeconds<3) { cancel.ThrowIfCancellationRequested(); SHA256.HashData(input,output); input[0]=output[0]; bytes+=input.Length; }
                Interlocked.Add(ref total,bytes);
            });
            return Math.Round(total/1048576d/watch.Elapsed.TotalSeconds,1);
        }
        var threads=Environment.ProcessorCount;
        return new(DateTimeOffset.Now,threads,Measure(1),Measure(threads));
    }
}