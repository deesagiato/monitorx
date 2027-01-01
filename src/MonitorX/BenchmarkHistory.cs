using System.IO;
using System.Text.Json;
using System.Management;
namespace MonitorX;
public static class BenchmarkHistory
{
    private static readonly string PathName=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MonitorX","benchmark-history.json");
    public static List<CpuBenchmark> Read(){
        if(!File.Exists(PathName))return new();
        if(new FileInfo(PathName).Length>12*1024*1024)throw new InvalidDataException("Storico benchmark oltre limite.");
        return JsonSerializer.Deserialize<List<CpuBenchmark>>(File.ReadAllText(PathName))??new();
    }
    public static List<CpuBenchmark> Add(CpuBenchmark value){
        var rows=Read();rows.Insert(0,value);rows=rows.Take(100).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);string tmp=PathName+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(tmp,JsonSerializer.Serialize(rows));File.Move(tmp,PathName,true);}finally{try{File.Delete(tmp);}catch{}}
        return rows;
    }
    public static string Plan(){
        try{
            using var q=new ManagementObjectSearcher(@"root\cimv2\power","SELECT ElementName FROM Win32_PowerPlan WHERE IsActive=True");
            q.Options.Timeout=TimeSpan.FromSeconds(3);using var result=q.Get();
            foreach(ManagementObject item in result)using(item){return Convert.ToString(item["ElementName"])??"N/D";}
        }catch{}
        return "N/D";
    }
}
