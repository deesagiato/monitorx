using System.Management;

namespace MonitorX;

// Raw WMI counters use invariant property names on localized Windows.
// Rates and averages are computed from two consecutive readings.
public sealed class DiskCounters
{
    internal record Raw(ulong Idle, ulong IdleBase, ulong Stamp100ns, ulong StampPerf, ulong Frequency,
        ulong Read, ulong Write, ulong TransferTime, ulong Transfers, uint Queue);
    private Dictionary<string, Raw> previous = new();
    public string? Warning { get; private set; }

    public List<DiskReading> Read()
    {
        var current = new Dictionary<string, Raw>();
        var result = new List<DiskReading>();
        try
        {
            using var search = new ManagementObjectSearcher("root\\CIMV2",
                "SELECT Name, PercentIdleTime, PercentIdleTime_Base, Timestamp_Sys100NS, Timestamp_PerfTime, Frequency_PerfTime, DiskReadBytesPerSec, DiskWriteBytesPerSec, AvgDiskSecPerTransfer, AvgDiskSecPerTransfer_Base, CurrentDiskQueueLength FROM Win32_PerfRawData_PerfDisk_PhysicalDisk");
            search.Options.Timeout = TimeSpan.FromSeconds(2);
            using var objects = search.Get();
            foreach (ManagementObject item in objects)
            {
                using (item)
                {
                    var name = Convert.ToString(item["Name"]);
                    if (string.IsNullOrWhiteSpace(name) || name.Equals("_Total", StringComparison.OrdinalIgnoreCase)) continue;
                    try
                    {
                        ulong V(string key) => item[key] is object value ? Convert.ToUInt64(value) : throw new InvalidOperationException("Contatore assente: " + key);
                        var raw = new Raw(V("PercentIdleTime"), V("PercentIdleTime_Base"), V("Timestamp_Sys100NS"),
                            V("Timestamp_PerfTime"), V("Frequency_PerfTime"), V("DiskReadBytesPerSec"), V("DiskWriteBytesPerSec"),
                            V("AvgDiskSecPerTransfer"), V("AvgDiskSecPerTransfer_Base"), (uint)V("CurrentDiskQueueLength"));
                        current[name] = raw;
                        if (previous.TryGetValue(name, out var before)) result.Add(Calculate(name, before, raw));
                        else result.Add(new(name, null, null, null, null, raw.Queue));
                    }
                    catch { /* a disk may disappear or expose incomplete counters */ }
                }
            }
            previous = current;
            Warning = current.Count == 0 ? "Contatori disco Windows non disponibili." : null;
        }
        catch (Exception ex) { previous.Clear(); Warning = "Contatori disco Windows: " + ex.Message; }
        return result;
    }

    private static double? Delta(ulong now, ulong before) => now >= before ? (double)(now - before) : null;

    internal static DiskReading Calculate(string name, Raw a, Raw b)
    {
        var idle = Delta(b.Idle, a.Idle);
        var idleBase = Delta(b.IdleBase, a.IdleBase);
        if (idleBase is not > 0) idleBase = Delta(b.Stamp100ns, a.Stamp100ns);
        var elapsed = b.Frequency > 0 && b.Frequency == a.Frequency
            ? Delta(b.StampPerf, a.StampPerf) / b.Frequency : null;
        double? active = idle.HasValue && idleBase is > 0 ? Math.Clamp(100 * (1 - idle.Value / idleBase.Value), 0, 100) : null;
        double? read = elapsed is > 0 ? Delta(b.Read, a.Read) / elapsed / 1_000_000d : null;
        double? write = elapsed is > 0 ? Delta(b.Write, a.Write) / elapsed / 1_000_000d : null;
        var operations = Delta(b.Transfers, a.Transfers);
        // PERF_AVERAGE_TIMER: elapsed counter ticks / frequency / completed operations.
        double? latency = operations is > 0 && b.Frequency > 0 && b.Frequency == a.Frequency
            ? Delta(b.TransferTime, a.TransferTime) * 1000d / b.Frequency / operations : null;
        return new(name, active, read, write, latency, b.Queue);
    }
}
