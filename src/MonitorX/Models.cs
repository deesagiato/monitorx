namespace MonitorX;

public record SensorReading(string Device, string Category, string Type, string Name, double Value);
public record ProcessReading(string Name, int Pid, double? Cpu, double RamMb);
public record Snapshot(DateTimeOffset Time, double? Cpu, double? Ram, double? Gpu, double? Disk,
    double? CpuTemp, double? GpuTemp, double? Vram, double SampleMs,
    List<ProcessReading> Processes, List<SensorReading> Sensors, string? SensorWarning,
    List<DiskReading> Disks, string DiskSource, double? CpuClockMhz, DateTimeOffset? ProcessesTime = null, string SamplingMode = "Detailed");
public record Incident(DateTimeOffset Time, Snapshot? Previous, Snapshot? Latest);
public record VolumeReading(string Drive, double FreeGb, double TotalGb, double UsedPercent);
public record EventReading(DateTime Time, string Log, string Source, long Id, string Message);
public record StartupReading(string Name, string Location, string Status = "N/D");
public record DiagnosticResult(List<VolumeReading> Volumes, List<EventReading> Events, List<StartupReading> Startup, List<string> Warnings, List<DetailReading> Hardware, List<DetailReading> Storage, List<BootReading> Boot, List<DetailReading> Programs);

public record DiskReading(string Name, double? ActivePercent, double? ReadMbps, double? WriteMbps, double? LatencyMs, uint QueueLength);

public record DetailReading(string Group, string Name, string Value);
public record BootReading(DateTime Time, long? TotalMs, long? MainMs, long? PostMs);
public record FolderScan(string Root, List<string> Empty, int Visited, int Skipped, bool Limited);
public record CpuBenchmark(DateTimeOffset Time, int Threads, double SingleMiBs, double MultiMiBs);
