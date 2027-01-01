using MonitorX;
static void Equal(double? actual, double expected, string label)
{
    if (!actual.HasValue || Math.Abs(actual.Value - expected) > 0.00001) throw new Exception($"{label}: atteso {expected}, ricevuto {actual}");
}
var first = new DiskCounters.Raw(100, 1000, 1000, 1000, 1000, 100, 1000, 100, 100, 0);
var second = new DiskCounters.Raw(900, 2000, 2000, 2000, 1000, 2_000_100, 1_001_000, 120, 110, 2);
var value = DiskCounters.Calculate("0 C:", first, second);
Equal(value.ActivePercent, 20, "Active");
Equal(value.ReadMbps, 2, "Read MB/s");
Equal(value.WriteMbps, 1, "Write MB/s");
Equal(value.LatencyMs, 2, "Latency ms");
var idle = second with { Transfers = 100 };
if (DiskCounters.Calculate("0 C:", first, idle).LatencyMs.HasValue) throw new Exception("No completed operations must return N/D");
var reset = first with { Idle = 0, Read = 0, Write = 0, TransferTime = 0, Transfers = 0 };
if (DiskCounters.Calculate("0 C:", second, reset).ReadMbps.HasValue) throw new Exception("Reset must return N/D");
Console.WriteLine("Disk counter calculation checks passed.");
