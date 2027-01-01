namespace MonitorX;

public record SensorReading(string Device, string Category, string Type, string Name, double Value,string? Id=null);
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
public record CpuBenchmark(DateTimeOffset Time, int Threads, double SingleMiBs, double MultiMiBs,int SingleSeconds=3,int MultiSeconds=3,string PowerPlan="N/D",string TestVersion="sha256-1",double? PeakCpuTemp=null,double? PeakCpuClock=null,List<BenchmarkPoint>? Timeline=null);
public record BenchmarkPoint(double Seconds,double MiBs,string Phase);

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

public record ResidueReading(string Kind,string Name,string Path,string Risk,string Reason,long? Bytes=null,int? Count=null,DateTime? Modified=null,bool? SizePartial=null){public double? MiB=>Bytes/1048576d;}
public record ResidueResult(DateTimeOffset Time,List<ResidueReading> Candidates,List<string> Warnings,int Visited,bool Limited);
public record SensorSummary(string Device,string Category,string Type,string Name,string Unit,double Current,double Min,double Average,double Max,int Samples,string Id);
public record DuplicateResult(string Root,List<DuplicateEntry> Files,int Visited,long HashedBytes,bool Limited,int Skipped);
public record DuplicateEntry(string Group,string Path,long Bytes){public double MiB=>Bytes/1048576d;}

public record TaskActionReading(string Path,string Arguments,bool? Missing);
public record ScheduledTaskReading(string Path,string Author,bool Enabled,string State,DateTime? LastRun,DateTime? NextRun,string Result,string Triggers,List<TaskActionReading> Actions,string Note,bool CanDisable,bool CanRestore,string Fingerprint);
public record ScheduledTaskAudit(DateTimeOffset Time,List<ScheduledTaskReading> Tasks,List<string> Warnings,bool Limited);
public record TaskChange(string Path,string Fingerprint,DateTimeOffset Time,string Action,string Status);
