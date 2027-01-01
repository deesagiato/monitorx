namespace MonitorX;

public record SensorReading(string Device, string Category, string Type, string Name, double Value);
public record ProcessReading(string Name, int Pid, double? Cpu, double RamMb);
public record Snapshot(DateTimeOffset Time, double? Cpu, double? Ram, double? Gpu, double? Disk,
    double? CpuTemp, double? GpuTemp, double? Vram, double SampleMs,
    List<ProcessReading> Processes, List<SensorReading> Sensors, string? SensorWarning,
    List<DiskReading> Disks, string DiskSource, double? CpuClockMhz);
public record Incident(DateTimeOffset Time, Snapshot? Previous, Snapshot? Latest);
public record VolumeReading(string Drive, double FreeGb, double TotalGb, double UsedPercent);
public record EventReading(DateTime Time, string Log, string Source, long Id, string Message);
public record StartupReading(string Name, string Location);
public record DiagnosticResult(List<VolumeReading> Volumes, List<EventReading> Events, List<StartupReading> Startup, List<string> Warnings);

public record DiskReading(string Name, double? ActivePercent, double? ReadMbps, double? WriteMbps, double? LatencyMs, uint QueueLength);
