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

    public static SpaceScan AnalyzeSpace(string root,CancellationToken cancel)
    {
        var top=new Dictionary<string,(long Bytes,long Files)>(StringComparer.OrdinalIgnoreCase);
        var largest=new PriorityQueue<SizeReading,long>();
        var pending=new Stack<(string Path,string Group,int Depth)>(); pending.Push((root,root,0));
        long files=0,bytes=0; int skipped=0,visited=0;
        var watch=Stopwatch.StartNew(); bool limited=false;
        while(pending.Count>0 && !limited) {
            cancel.ThrowIfCancellationRequested();
            var(dir,group,depth)=pending.Pop();
            try {
                if((File.GetAttributes(dir)&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0) {skipped++;continue;}
                foreach(var path in Directory.EnumerateFileSystemEntries(dir)) {
                    cancel.ThrowIfCancellationRequested();
                    if(++visited>200000 || watch.Elapsed.TotalSeconds>45) {limited=true;break;}
                    try {
                        var attr=File.GetAttributes(path);
                        if((attr&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0) {skipped++;continue;}
                        if((attr&FileAttributes.Directory)!=0) {
                            if(depth>=64 || pending.Count>=50000) {skipped++;continue;}
                            pending.Push((path,depth==0?path:group,depth+1));
                        } else {
                            long n=new FileInfo(path).Length;
                            files++; bytes+=n;
                            var k=depth==0?root:group;
                            top.TryGetValue(k,out var old); top[k]=(old.Bytes+n,old.Files+1);
                            largest.Enqueue(new(path,n,1),n);
                            if(largest.Count>100) largest.Dequeue();
                        }
                    } catch(IOException) {skipped++;} catch(UnauthorizedAccessException) {skipped++;}
                }
            } catch(IOException) {skipped++;} catch(UnauthorizedAccessException) {skipped++;}
        }
        var rows=top.Select(x=>new SizeReading(x.Key,x.Value.Bytes,x.Value.Files)).OrderByDescending(x=>x.Bytes).Take(100).ToList();
        return new(root,rows,largest.UnorderedItems.Select(x=>x.Element).OrderByDescending(x=>x.Bytes).ToList(),files,bytes,skipped,limited);
    }
}