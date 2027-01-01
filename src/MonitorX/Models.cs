namespace MonitorX;

public record SensorReading(string Device, string Category, string Type, string Name, double Value);
public record ProcessReading(string Name, int Pid, double? Cpu, double RamMb);
public record Snapshot(DateTimeOffset Time, double? Cpu, double? Ram, double? Gpu, double? Disk,
    double? CpuTemp, double? GpuTemp, double? Vram, double SampleMs,
    List<ProcessReading> Processes, List<SensorReading> Sensors, string? SensorWarning,
    List<DiskReading> Disks, string DiskSource, double? CpuClockMhz, DateTimeOffset? ProcessesTime = null, string SamplingMode = "Detailed", double? MonitorCpuPercent = null, double? MonitorRamMb = null);
public record Incident(DateTimeOffset Time, Snapshot? Previous, Snapshot? Latest);
public record VolumeReading(string Drive, double FreeGb, double TotalGb, double UsedPercent);
public record EventReading(DateTime Time, string Log, string Source, long Id, string Message);
public record StartupReading(string Name, string Location, string Status = "N/D");
public record DiagnosticResult(List<VolumeReading> Volumes, List<EventReading> Events, List<StartupReading> Startup, List<string> Warnings, List<DetailReading> Hardware, List<DetailReading> Storage, List<BootReading> Boot, List<DetailReading> Programs, List<ServiceReading> Services, List<ProgramReading> InstalledPrograms, List<EventReading> BootDetails);

public record DiskReading(string Name, double? ActivePercent, double? ReadMbps, double? WriteMbps, double? LatencyMs, uint QueueLength);

public record DetailReading(string Group, string Name, string Value);
public record BootReading(DateTime Time, long? TotalMs, long? MainMs, long? PostMs);
public record FolderScan(string Root, List<string> Empty, int Visited, int Skipped, bool Limited);
public record CpuBenchmark(DateTimeOffset Time, int Threads, double SingleMiBs, double MultiMiBs);

public record ServiceReading(string Name,string DisplayName,string State,string StartMode,string Path,string Account,uint? Pid,string Note,int RelatedErrors);
public record ProgramReading(string Name,string Publisher,string Version,string Location,string RegistryHive,string RegistryView,string Key,string? MsiProductCode,string Note);
public record SizeReading(string Path,long Bytes,long Files) { public double GiB => Math.Round(Bytes/1073741824d,3); }
public record SpaceScan(string Root,List<SizeReading> Folders,List<SizeReading> LargestFiles,long Files,long Bytes,int Skipped,bool Limited);

public record DriverReading(string DeviceId,string Name,string Class,string Provider,string Version,string DriverDate,string Inf,bool? Signed,uint? ProblemCode,bool? Present,List<string> HardwareIds);
public record DriverCandidate(string Title,string Provider,string Model,string HardwareId,string VersionDate,string UpdateId,int? Revision=null,bool? Downloaded=null);
public record DriverTransfer(DateTimeOffset Time,string UpdateId,int Revision,string Title,string Action,string Status,int? ResultCode,int? HResult,bool? Downloaded,bool RebootRequired);
public record DriverChange(DateTimeOffset Detected,string DeviceId,string Name,string PreviousVersion,string CurrentVersion,string PreviousInf,string CurrentInf);
public record DriverAuditResult(DateTimeOffset Captured,List<DriverReading> Drivers,List<DriverChange> Changes,List<string> Warnings,List<EventReading> Events);
public record DriverUpdateResult(DateTimeOffset Checked,List<DriverCandidate> Candidates,string Status);
public record DriverLocalPackages(DateTimeOffset Checked,string DeviceId,string Name,string Output,int? ExitCode);
