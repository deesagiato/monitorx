using System.Diagnostics;
using System.Runtime.InteropServices;
using LibreHardwareMonitor.Hardware;

namespace MonitorX;

public sealed class Sampler : IDisposable
{
    private Computer? hardware;
    private readonly Process self=Process.GetCurrentProcess();
    private double? previousSelfCpu;
    private double previousSelfTime;
    private int sampleNumber;
    private readonly DiskCounters disks = new();
    private Task<List<DiskReading>>? diskTask;
    private List<DiskReading> cachedDisks = new();
    private DateTimeOffset diskTime;
    private string? diskWarning;
    private string? hardwareError;
    private Dictionary<(int Pid, long Start), double> previous = new();
    private double lastProcessTime;
    private List<ProcessReading> cachedProcesses = new();
    private DateTimeOffset? processesTime;
    private double lastProcessRefresh = double.NegativeInfinity;
    private readonly Stopwatch clock = Stopwatch.StartNew();
    private (ulong idle, ulong kernel, ulong user)? previousCpu;

    public Sampler()
    {
        try {
            hardware = new Computer { IsCpuEnabled = true, IsGpuEnabled = true, IsMemoryEnabled = true, IsStorageEnabled = true };
            hardware.Open();
        } catch (Exception ex) { hardwareError = ex.Message; try { hardware?.Close(); } catch { } hardware = null; }
    }

    public Snapshot Read(bool lightweight = true, bool minimized = false)
    {
        var watch = Stopwatch.StartNew();
        sampleNumber++;
        var sensors = new List<SensorReading>();
        string? warning = hardwareError;
        if (hardware != null)
            foreach (var device in hardware.Hardware)
                try { Collect(device, sensors); } catch (Exception ex) { warning = device.Name + ": " + ex.Message; }

        var cpu = CpuLoad();
        var ram = MemoryLoad();
        var gpuDevice = sensors.Where(s => s.Category.StartsWith("Gpu")).GroupBy(s => (s.Device, s.Category))
            .OrderByDescending(g => g.Key.Category == "GpuNvidia").ThenByDescending(g => g.Count()).FirstOrDefault();
        var gpuSensors = gpuDevice?.ToList() ?? new List<SensorReading>();
        var gpu = Max(gpuSensors, s => s.Type == "Load" && (s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase) || s.Name.Equals("GPU 3D", StringComparison.OrdinalIgnoreCase)));
        if (diskTask is { IsCompletedSuccessfully: true }) {
            cachedDisks = diskTask.Result; diskTime = DateTimeOffset.Now; diskWarning = disks.Warning; diskTask = null;
        } else if (diskTask is { IsFaulted: true }) { diskWarning = "Contatori disco non disponibili."; diskTask = null; }
        diskTask ??= Task.Run(disks.Read);
        var diskRows = DateTimeOffset.Now - diskTime < TimeSpan.FromSeconds(lightweight && minimized ? 6 : 3) ? cachedDisks : new List<DiskReading>();
        var windowsDisk = diskRows.Select(x => x.ActivePercent).DefaultIfEmpty().Max();
        var hardwareDisk = sampleNumber == 1 ? null : Max(sensors, s => s.Category == "Storage" && s.Type == "Load" && s.Name.Contains("Activity", StringComparison.OrdinalIgnoreCase));
        var disk = windowsDisk ?? hardwareDisk;
        var diskSource = windowsDisk.HasValue ? "Contatori Windows" : hardwareDisk.HasValue ? "Sensori hardware" : "Non disponibile";
        if (diskWarning != null) warning = string.Join(" · ", new[] { warning, diskWarning }.Where(s => !string.IsNullOrWhiteSpace(s)));
        var vram = Max(gpuSensors, s => s.Type == "Load" && s.Name.Equals("GPU Memory", StringComparison.OrdinalIgnoreCase));
        if (vram == null)
        {
            var used = Max(gpuSensors, s => s.Name.Equals("GPU Memory Used", StringComparison.OrdinalIgnoreCase));
            var total = Max(gpuSensors, s => s.Name.Equals("GPU Memory Total", StringComparison.OrdinalIgnoreCase));
            var free = Max(gpuSensors, s => s.Name.Equals("GPU Memory Free", StringComparison.OrdinalIgnoreCase));
            total ??= used + free;
            if (used != null && total > 0) vram = Math.Clamp(100 * used.Value / total.Value, 0, 100);
        }
        var cpuTemp = Max(sensors, s => s.Category == "Cpu" && s.Type == "Temperature" && s.Value > 0 && s.Value < 150 && (s.Name.Contains("Package", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Tctl", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Tdie", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("CCD", StringComparison.OrdinalIgnoreCase)));
        var gpuTemp = Max(gpuSensors, s => s.Type == "Temperature" && s.Value > 0 && s.Value < 150 && s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase));
        var clockMhz = Max(sensors, s => s.Category == "Cpu" && s.Type == "Clock" && s.Value > 0 && s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase));
        if (clockMhz == null && cpuTemp == null) {
            sensors.RemoveAll(s => s.Category == "Cpu" && (s.Type == "Voltage" || s.Type == "Power"));
            warning = string.Join(" · ", new[] { warning, "Tensione e potenza CPU non verificabili; escluse." }.Where(s => !string.IsNullOrWhiteSpace(s)));
        }
        var interval = lightweight ? (minimized ? 12 : 6) : 1;
        if(clock.Elapsed.TotalSeconds - lastProcessRefresh >= interval) {
            cachedProcesses = Processes(); processesTime = DateTimeOffset.Now; lastProcessRefresh = clock.Elapsed.TotalSeconds;
        }
        var processes = cachedProcesses;
        double? ownCpu=null,ownRam=null;
        try {
            self.Refresh(); double now=clock.Elapsed.TotalSeconds, cpuSeconds=self.TotalProcessorTime.TotalSeconds;
            if(previousSelfCpu is double prior && now>previousSelfTime && cpuSeconds>=prior) ownCpu=Math.Round(Math.Clamp((cpuSeconds-prior)/(now-previousSelfTime)/Environment.ProcessorCount*100,0,100),2);
            previousSelfCpu=cpuSeconds; previousSelfTime=now; ownRam=Math.Round(self.WorkingSet64/1048576d,1);
        } catch { }
        return new Snapshot(DateTimeOffset.Now, cpu, ram, gpu, disk, cpuTemp, gpuTemp, vram, watch.Elapsed.TotalMilliseconds, processes, sensors, warning, diskRows, diskSource, clockMhz, processesTime, lightweight ? (minimized ? "LightBackground" : "Light") : "Detailed", ownCpu, ownRam);
    }

    private static double? Max(IEnumerable<SensorReading> readings, Func<SensorReading, bool> predicate) =>
        readings.Where(predicate).Select(s => (double?)s.Value).DefaultIfEmpty().Max();

    private static void Collect(IHardware device, List<SensorReading> readings)
    {
        device.Update();
        foreach (var sensor in device.Sensors)
            if (sensor.Value is float value && float.IsFinite(value) && (sensor.SensorType != SensorType.Temperature || (value > 0 && value < 150)) && (sensor.SensorType != SensorType.Clock || value > 0))
                readings.Add(new(device.Name, device.HardwareType.ToString(), sensor.SensorType.ToString(), sensor.Name, value,sensor.Identifier.ToString()));
        foreach (var child in device.SubHardware) Collect(child, readings);
    }

    private List<ProcessReading> Processes()
    {
        double now = clock.Elapsed.TotalSeconds;
        double elapsed = now - lastProcessTime;
        var current = new Dictionary<(int, long), double>();
        var rows = new List<ProcessReading>();
        foreach (var p in Process.GetProcesses())
        {
            using (p) {
                try {
                    var key = (p.Id, p.StartTime.Ticks);
                    double seconds = p.TotalProcessorTime.TotalSeconds;
                    current[key] = seconds;
                    double? usage = null;
                    if (elapsed > 0 && previous.TryGetValue(key, out var before))
                        usage = Math.Round(Math.Clamp((seconds - before) / elapsed / Environment.ProcessorCount * 100, 0, 100), 1);
                    rows.Add(new(p.ProcessName, p.Id, usage, Math.Round(p.WorkingSet64 / 1048576d, 1)));
                } catch { /* process exited or access denied */ }
            }
        }
        previous = current;
        lastProcessTime = now;
        return rows.OrderByDescending(x => x.Cpu ?? -1).ThenByDescending(x => x.RamMb).Take(15).ToList();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetSystemTimes(out ulong idle, out ulong kernel, out ulong user);
    private double? CpuLoad()
    {
        if (!GetSystemTimes(out var idle, out var kernel, out var user)) return null;
        var prior = previousCpu;
        previousCpu = (idle, kernel, user);
        if (prior is not { } old || idle < old.idle || kernel < old.kernel || user < old.user) return null;
        double total = (kernel - old.kernel) + (user - old.user);
        return total > 0 ? Math.Clamp(100 * (1 - (idle - old.idle) / total), 0, 100) : null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus { public uint Length, Load; public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual; }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    private static double? MemoryLoad()
    {
        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        return GlobalMemoryStatusEx(ref m) && m.TotalPhys > 0 ? 100d * (m.TotalPhys - m.AvailPhys) / m.TotalPhys : null;
    }
    public void Dispose() { try { hardware?.Close(); } catch { } self.Dispose(); }
}
