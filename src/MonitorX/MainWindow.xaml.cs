using System.IO;
using Path=System.IO.Path;
using System.Security.Principal;
using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;

namespace MonitorX;

public partial class MainWindow : Window
{
    private readonly CancellationTokenSource stop = new();
    private readonly Queue<Snapshot> history = new();
    private readonly List<Incident> incidents = new();
    private DiagnosticResult? diagnostics;
    private volatile bool paused;
    private volatile bool lightweight = true;
    private volatile bool minimized;
    private bool elevated;
    private bool relaunching;
    private bool closed;
    private int count;
    private DateTimeOffset sessionStart = DateTimeOffset.Now;
    public MainWindow() { InitializeComponent(); Closing += (_,e)=>{if(driverTransferBusy||taskBusy&&taskCancel==null){e.Cancel=true;MessageBox.Show(this,"Attendi il completamento dell'operazione prima di chiudere MonitorX.");}}; }
    private async void OnLoaded(object sender, RoutedEventArgs e) {
        using var identity = WindowsIdentity.GetCurrent();
        elevated = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        PrivilegeText.Text = elevated ? "Amministratore · riapri normalmente per installare aggiornamenti" : "Modalità standard";
        AdminButton.IsEnabled = !elevated;
        if(elevated) AdminButton.Content = "Privilegi amministrativi attivi";
        try{if(File.Exists(ResidueExclusionFile)&&new FileInfo(ResidueExclusionFile).Length<2*1024*1024)foreach(var p in JsonSerializer.Deserialize<List<string>>(File.ReadAllText(ResidueExclusionFile))??new())if(residueExclusions.Count<2000)residueExclusions.Add(p);}catch(Exception ex){ResidueStatus.Text="Esclusioni: "+ex.Message;}
        try{benchmarkHistory=BenchmarkHistory.Read();BenchmarkGrid.ItemsSource=benchmarkHistory;}catch(Exception ex){BenchmarkStatus.Text="Storico: "+ex.Message;}
        _ = Task.Run(MonitorLoop); await CheckUpdateCore();
    }
    private void WindowStateChanged(object? sender, EventArgs e) => minimized = WindowState == WindowState.Minimized;
    private void ToggleMode(object sender,RoutedEventArgs e) {
        lightweight = !lightweight;
        ModeButton.Content = lightweight ? "Leggero · 2 s" : "Dettagliato · 1 s";
    }
    private void Elevate(object sender,RoutedEventArgs e) {
        if(elevated || relaunching || driverTransferBusy || benchmarkCancel!=null || taskBusy) return;
        if(MessageBox.Show(this,"MonitorX si riavvierà con privilegi amministrativi. Esporta prima il report se vuoi conservare questa sessione. Procedere?","Avvio amministratore",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
        try {
            relaunching=true;
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Eseguibile non disponibile.");
            using var next = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute=true, Verb="runas", WorkingDirectory=AppContext.BaseDirectory });
            if(next==null) throw new InvalidOperationException("Avvio non riuscito.");
            Application.Current.Shutdown();
        } catch(Win32Exception ex) when(ex.NativeErrorCode==1223) { relaunching=false; }
        catch(Exception ex) { relaunching=false; MessageBox.Show(this,ex.Message,"Avvio non riuscito"); }
    }
    private void OnClosed(object? sender, EventArgs e) { closed = true; stop.Cancel(); }

    private async Task MonitorLoop()
    {
        try {
            using var sampler = new Sampler();
            while (!stop.IsCancellationRequested)
            {
                if (paused) { await Task.Delay(200, stop.Token); continue; }
                var start = System.Diagnostics.Stopwatch.StartNew();
                bool light = lightweight, hidden = minimized;
                Snapshot sample = sampler.Read(light,hidden);
                if (stop.IsCancellationRequested) break;
                await Dispatcher.InvokeAsync(() => { if (!closed && !paused) Present(sample); });
                var interval = light ? (hidden ? 5000 : 2000) : 1000;
                var delay = Math.Max(0, interval - (int)start.ElapsedMilliseconds);
                await Task.Delay(delay, stop.Token);
            }
        } catch (OperationCanceledException) { }
        catch (Exception ex) { if (!stop.IsCancellationRequested) await Dispatcher.InvokeAsync(() => StatusText.Text = "Monitoraggio interrotto: " + ex.Message); }
    }

    private static string Percent(double? value) => value.HasValue ? $"{value:0.0}%" : "N/D";
    private static string Temp(double? value) => value.HasValue ? $"{value:0.0} °C" : "N/D";
    private void Present(Snapshot s)
    {
        history.Enqueue(s);
        while (history.Count > 3600 || (history.Count > 1 && s.Time - history.Peek().Time > TimeSpan.FromHours(1))) history.Dequeue();
        count++;
        AccumulateSensors(s);
        if(benchmarkCancel!=null){if(s.CpuTemp is double temp){benchmarkPeakTemp=Math.Max(benchmarkPeakTemp??temp,temp);if(temp>=90){benchmarkThermalStop=true;benchmarkCancel.Cancel();}}if(s.CpuClockMhz is double peakMhz)benchmarkPeakClock=Math.Max(benchmarkPeakClock??peakMhz,peakMhz);}
        if (minimized) return;
        CpuText.Text = Percent(s.Cpu); CpuBar.Value = s.Cpu ?? 0;
        RamText.Text = Percent(s.Ram); RamBar.Value = s.Ram ?? 0;
        GpuText.Text = Percent(s.Gpu); GpuBar.Value = s.Gpu ?? 0;
        DiskText.Text = Percent(s.Disk); DiskBar.Value = s.Disk ?? 0;
        CpuTemp.Text = "Temperatura " + Temp(s.CpuTemp);
        CpuClock.Text = s.CpuClockMhz is double mhz ? $"Core max {mhz/1000:0.00} GHz" : "Frequenza N/D";
        DiskSourceText.Text = s.DiskSource;
        if (DiskGrid.IsVisible && !ReferenceEquals(DiskGrid.ItemsSource,s.Disks)) DiskGrid.ItemsSource = s.Disks;
        DiskStatus.Text = s.Disks.Count > 0 ? $"{s.Disks.Count} dischi · latenza media delle operazioni concluse (N/D se nessuna)" : "Contatori Windows non disponibili o non ancora inizializzati.";
        GpuTemp.Text = "Temperatura " + Temp(s.GpuTemp);
        VramText.Text = "VRAM " + Percent(s.Vram);
        if (ProcessGrid.IsVisible && !ReferenceEquals(ProcessGrid.ItemsSource,s.Processes)) ProcessGrid.ItemsSource = s.Processes;
        if (ProcessGrid.IsVisible) ProcessTimeText.Text = s.ProcessesTime is DateTimeOffset t ? $"Aggiornamento processi {t:HH:mm:ss}" : "N/D";
        if (SensorGrid.IsVisible) ShowSensors();
        StatusText.Text = $"Ultimo campione {s.Time:HH:mm:ss} · {count} campioni · acquisizione {s.SampleMs:0} ms";
        Footer.Text = $"Monitoraggio locale • v0.1.8 • {incidents.Count} scatti registrati • {history.Count} campioni conservati • MonitorX {Percent(s.MonitorCpuPercent)} CPU / {s.MonitorRamMb:0} MB RAM";
        var notices = new List<string>();
        foreach (var (name, value) in new[] { ("CPU", s.Cpu), ("RAM", s.Ram), ("GPU", s.Gpu), ("Disco", s.Disk) })
            if (value >= 90) notices.Add($"{name} ≥ 90%: possibile saturazione, da interpretare rispetto al carico di lavoro.");
        if (s.CpuTemp >= 90) notices.Add("CPU calda: verificare limiti specifici del modello e frequenze.");
        if (s.GpuTemp >= 85) notices.Add("GPU calda: confrontare con i limiti del modello.");
        if (s.Gpu == null || s.Disk == null) notices.Add("Alcuni sensori non sono disponibili; N/D non equivale a zero.");
        if (s.CpuTemp == null) notices.Add("Temperatura CPU non esposta o non valida. Se desideri, prova un avvio come amministratore; non tutti i driver espongono questo dato.");
        foreach (var d in s.Disks.Where(d => d.ActivePercent >= 85 && d.LatencyMs >= 20)) notices.Add($"Disco {d.Name}: attività alta e latenza {d.LatencyMs:0.0} ms; verificare se coincide con uno scatto.");
        if (s.SampleMs > 1000) notices.Add("L'acquisizione supera un secondo: intervallo effettivo maggiore.");
        if (!string.IsNullOrEmpty(s.SensorWarning)) notices.Add("Sensori: " + s.SensorWarning);
        InsightText.Text = notices.Count == 0 ? "Nessuna soglia indicativa superata nel campione corrente. Un rallentamento breve può comunque sfuggire." : string.Join("\n", notices);
        DrawChart();
    }
    private void ChartSizeChanged(object sender, SizeChangedEventArgs e) => DrawChart();
    private void DrawChart()
    {
        if (Chart == null || !Chart.IsVisible || minimized) return;
        Chart.Children.Clear();
        double w = Chart.ActualWidth, h = Chart.ActualHeight;
        if (w < 20 || h < 20) return;
        const double left = 39;
        for (int i = 0; i <= 4; i++) {
            double y = 8 + (h - 16) * i / 4;
            Chart.Children.Add(new Line { X1 = left, X2 = w, Y1 = y, Y2 = y, Stroke = new SolidColorBrush(Color.FromRgb(50,60,78)), StrokeThickness = 1 });
            var label = new TextBlock { Text = $"{100-i*25}%", FontSize = 10, Foreground = Brushes.SlateGray };
            Canvas.SetTop(label, y-7); Chart.Children.Add(label);
        }
        var data = history.TakeLast(60).ToList();
        Plot(x => x.Cpu, "#56BECA"); Plot(x => x.Ram, "#B894ED"); Plot(x => x.Gpu, "#63D7A6"); Plot(x => x.Disk, "#F6B96F");
        void Plot(Func<Snapshot,double?> selector, string color)
        {
            Polyline? line = null;
            for (int i=0; i<data.Count; i++) {
                var value = selector(data[i]);
                if (!value.HasValue) { line = null; continue; }
                if (line == null) {
                    line = new Polyline { Stroke = (Brush)new BrushConverter().ConvertFromString(color)!, StrokeThickness = 2 };
                    Chart.Children.Add(line);
                }
                line.Points.Add(new Point(left + (w-left) * (60-data.Count+i)/59, 8+(h-16)*(1-Math.Clamp(value.Value,0,100)/100)));
            }
        }
    }
    private void TogglePause(object sender, RoutedEventArgs e)
    {
        if(benchmarkCancel!=null){BenchmarkStatus.Text="Interrompi prima il benchmark per mettere in pausa i sensori.";return;}
        paused = !paused;
        PauseButton.Content = paused ? "Riprendi" : "Pausa";
        if (paused) StatusText.Text = "Monitoraggio in pausa";
    }
    private void MarkIncident(object sender, RoutedEventArgs e)
    {
        incidents.Add(new(DateTimeOffset.Now, history.Reverse().Skip(1).FirstOrDefault(), history.LastOrDefault()));
        if (incidents.Count > 500) incidents.RemoveAt(0);
        Footer.Text = $"Scatto registrato alle {DateTime.Now:HH:mm:ss} • {incidents.Count} scatti";
    }
    private async void Scan(object sender, RoutedEventArgs e)
    {
        ScanButton.IsEnabled = false; DriverScanButton.IsEnabled=false; ScanStatus.Text = "Analisi in corso…";
        try {
            diagnostics = await Task.Run(Diagnostics.Run);
            driverAudit = await Task.Run(DriverAudit.Read); PresentDrivers();
            VolumeGrid.ItemsSource = diagnostics.Volumes;
            EventGrid.ItemsSource = diagnostics.Events;
            StartupGrid.ItemsSource = diagnostics.Startup;
            HardwareGrid.ItemsSource = diagnostics.Hardware; StorageGrid.ItemsSource = diagnostics.Storage; BootGrid.ItemsSource = diagnostics.Boot; RefreshPrograms(); RefreshServices(); BootEventsGrid.ItemsSource = diagnostics.BootDetails;
            ScanStatus.Text = $"Analisi completata · {diagnostics.Events.Count} eventi · {diagnostics.Warnings.Count} limitazioni" +
                (diagnostics.Warnings.Count > 0 ? "\n" + string.Join("\n", diagnostics.Warnings) : "");
        } catch (Exception ex) { ScanStatus.Text = "Analisi non riuscita: " + ex.Message; }
        finally { ScanButton.IsEnabled = true; DriverScanButton.IsEnabled=true; }
    }
    private void EventSelected(object sender, SelectionChangedEventArgs e)
    {
        if (EventDetail != null && EventGrid.SelectedItem is EventReading ev) EventDetail.Text = ev.Message;
    }
    private object BuildReport(){
        var samples = history.ToArray();
        var summary = new (string, Func<Snapshot,double?>)[] { ("CPU", s=>s.Cpu), ("RAM", s=>s.Ram), ("GPU", s=>s.Gpu), ("Disco", s=>s.Disk) }
            .Select(m => {
                var data = samples.Select(s => m.Item2(s)).Where(v=>v.HasValue).Select(v=>v!.Value).ToArray();
                return new { Metric=m.Item1, Average=data.Length>0?(double?)data.Average():null, Maximum=data.Length>0?(double?)data.Max():null, Above90=data.Count(v=>v>=90), AvailableSamples=data.Length };
            }).ToArray();
        return new { Version="0.1.8", SessionStart=sessionStart, Exported=DateTimeOffset.Now, TotalSamples=count, RetainedSamples=samples.Length, Summary=summary, Incidents=incidents.ToArray(), Diagnostics=diagnostics, FolderScan=folderScan, SpaceScan=spaceScan, Residues=residues, Duplicates=duplicates, SensorStatistics=SensorRows(), Drivers=driverAudit, DriverUpdates=driverUpdates, DriverTransfers=driverTransfers.ToArray(), LocalDriverPackages=localDriverPackages, Benchmark=benchmark, BenchmarkHistory=benchmarkHistory, Tasks=taskAudit, TaskChanges=taskChanges.ToArray(), ResidueExclusions=residueExclusions.ToArray(), Samples=samples };
    }
    private object BuildSummary(){
        var samples=history.ToArray();
        var summary=new (string,Func<Snapshot,double?>)[]{("CPU",s=>s.Cpu),("RAM",s=>s.Ram),("GPU",s=>s.Gpu),("Disco",s=>s.Disk)}.Select(m=>{
            var values=samples.Select(m.Item2).OfType<double>().ToArray();
            return new{Metric=m.Item1,Average=values.Length>0?(double?)values.Average():null,Maximum=values.Length>0?(double?)values.Max():null,Above90=values.Count(v=>v>=90)};
        }).ToArray();
        return new{Version="0.1.8",SessionStart=sessionStart,Exported=DateTimeOffset.Now,TotalSamples=count,Summary=summary,CpuTemperature=latest?.CpuTemp,GpuTemperature=latest?.GpuTemp,Incidents=incidents.Count,Volumes=diagnostics?.Volumes,Boot=diagnostics?.Boot.Take(3),ResidueCount=residues?.Candidates.Count,TaskCount=taskAudit?.Tasks.Count,TaskCandidates=taskAudit?.Tasks.Count(x=>x.CanDisable),DriverCandidates=driverUpdates?.Candidates.Count,Benchmark=benchmark==null?null:benchmark with{Timeline=null}};
    }
    private object CurrentTabReport(){
        var tab=(MainTabs.SelectedItem as TabItem)?.Header?.ToString()??"Panoramica";
        object? data=tab switch{
            "Pulizia"=>new{Residues=residues,Duplicates=duplicates,FolderScan=folderScan,SpaceScan=spaceScan,Exclusions=residueExclusions.ToArray()},
            "Attività"=>new{AuditTime=taskAudit?.Time,Limited=taskAudit?.Limited,Warnings=taskAudit?.Warnings,Filter=(TaskFilterMode.SelectedItem as ComboBoxItem)?.Content?.ToString(),Tasks=TaskGrid.ItemsSource?.OfType<ScheduledTaskReading>().ToList(),Changes=taskChanges.ToArray()},
            "Driver"=>new{Drivers=driverAudit,DriverUpdates=driverUpdates,DriverTransfers=driverTransfers.ToArray(),LocalDriverPackages=localDriverPackages},
            "Sensori"=>SensorRows(),"Benchmark"=>new{Latest=benchmark,History=benchmarkHistory},
            "Programmi"=>diagnostics?.InstalledPrograms,"Servizi"=>diagnostics?.Services,"Hardware"=>diagnostics?.Hardware,"Avvio"=>new{Boot=diagnostics?.Boot,Details=diagnostics?.BootDetails,Startup=diagnostics?.Startup},
            "Dischi"=>new{Storage=diagnostics?.Storage,Volumes=diagnostics?.Volumes,Disks=latest?.Disks},
            "Diagnostica"=>diagnostics,_=>BuildSummary()
        };
        return new{Version="0.1.8",Tab=tab,Exported=DateTimeOffset.Now,Data=data};
    }
    private async Task CopyPayload(object payload,string label){
        if(copyBusy)return;copyBusy=true;CopyStatus.Text="Preparazione report…";
        try{
            string json=await Task.Run(()=>JsonSerializer.Serialize(payload,new JsonSerializerOptions{WriteIndented=true}));
            if(json.Length>16000000){CopyStatus.Text="Report troppo grande per la copia integrata. Esporta il file oppure usa Copia scheda.";return;}
            for(int i=0;;i++){try{Clipboard.SetText(json);break;}catch(System.Runtime.InteropServices.COMException)when(i<3){await Task.Delay(150);}}
            CopyStatus.Text=label+" copiato negli appunti · "+json.Length.ToString("N0")+" caratteri. Incolla con Ctrl+V.";
        }catch(Exception ex){CopyStatus.Text="Copia non riuscita: "+ex.Message;}
        finally{copyBusy=false;}
    }
    private bool copyBusy;
    private async void CopyReport(object sender,RoutedEventArgs e){
        if(copyBusy)return;
        if(MessageBox.Show(this,"Il report può contenere nomi, percorsi, processi, attività e registri privati. Copiarlo negli appunti? Per condividere meno dati usa Copia riepilogo.","Copia report",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        await CopyPayload(BuildReport(),"Report completo");
    }
    private async void CopySummary(object sender,RoutedEventArgs e)=>await CopyPayload(BuildSummary(),"Riepilogo");
    private async void CopyCurrentTab(object sender,RoutedEventArgs e){
        if(copyBusy)return;
        if(MessageBox.Show(this,"La scheda può contenere percorsi e informazioni private. Copiare i dati negli appunti?","Copia scheda",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        await CopyPayload(CurrentTabReport(),"Dati scheda");
    }
    private async void Export(object sender, RoutedEventArgs e){
        var dialog=new SaveFileDialog{Filter="Report MonitorX (*.json)|*.json",FileName=$"monitorx-{DateTime.Now:yyyyMMdd-HHmmss}.json"};
        if(dialog.ShowDialog()!=true)return;var report=BuildReport();
        try{await Task.Run(()=>File.WriteAllText(dialog.FileName,JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true})));CopyStatus.Text="Report salvato localmente.";}catch(Exception ex){MessageBox.Show(this,ex.Message,"Esportazione non riuscita");}
    }

    private CancellationTokenSource? folderCancel;
    private FolderScan? folderScan;
    private CpuBenchmark? benchmark;
    private ReleaseInfo? release;
    private async void ScanFolders(object sender, RoutedEventArgs e) {
        var dialog=new OpenFolderDialog { Title="Seleziona cartella da analizzare" };
        if(dialog.ShowDialog()!=true) return;
        FolderButton.IsEnabled=false; CancelFolderButton.IsEnabled=true; FolderStatus.Text="Analisi in corso…";
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(stop.Token); folderCancel=cts;
        try {
            folderScan=await Task.Run(()=>Maintenance.Scan(dialog.FolderName,cts.Token),cts.Token);
            FolderGrid.ItemsSource=folderScan.Empty;
            FolderStatus.Text=$"{folderScan.Empty.Count} cartelle vuote · {folderScan.Visited} esaminate · {folderScan.Skipped} saltate" + (folderScan.Limited?" · scansione limitata":"");
        } catch(OperationCanceledException) { FolderStatus.Text="Scansione interrotta."; }
        catch(Exception ex) { FolderStatus.Text=ex.Message; }
        finally { folderCancel=null; FolderButton.IsEnabled=true; CancelFolderButton.IsEnabled=false; }
    }
    private void CancelFolders(object sender,RoutedEventArgs e)=>folderCancel?.Cancel();
    private CancellationTokenSource? benchmarkCancel;
    private double? benchmarkPeakTemp,benchmarkPeakClock;
    private bool benchmarkThermalStop;
    private List<CpuBenchmark> benchmarkHistory=new();
    private async void RunBenchmark(object sender,RoutedEventArgs e) {
        if(benchmarkCancel!=null)return;
        int.TryParse((BenchmarkDuration.SelectedItem as ComboBoxItem)?.Tag?.ToString(),out int seconds);
        if(seconds is not (3 or 57 or 297 or 897))return;
        if(paused){BenchmarkStatus.Text="Riprendi il monitoraggio prima del test.";return;}
        if(seconds>3&&latest?.CpuTemp==null&&MessageBox.Show(this,"Temperatura CPU non disponibile. Continua solo se Ryzen Master o altro monitor termico è aperto e puoi interrompere il test a 90°C. Confermi?","Controllo temperatura esterno",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        string warn="Test CPU per "+(seconds+3)+" secondi. Salva il lavoro. Interrompi a 90°C o in caso di anomalie. MonitorX interrompe a 90°C solo se il sensore è disponibile; altrimenti controlla Ryzen Master manualmente. Il test non certifica la stabilità.";
        if(MessageBox.Show(this,warn,"Benchmark",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);benchmarkCancel=cts;
        benchmarkPeakTemp=null;benchmarkPeakClock=null;benchmarkThermalStop=false;
        BenchmarkButton.IsEnabled=false;CancelBenchmarkButton.IsEnabled=true;BenchmarkDuration.IsEnabled=false;BenchmarkProgress.Visibility=Visibility.Visible;BenchmarkStatus.Text="Test in corso…";
        try {
            var plan=await Task.Run(BenchmarkHistory.Plan,cts.Token);
            var result=await Task.Run(()=>Maintenance.Benchmark(cts.Token,seconds,plan),cts.Token);
            benchmark=result with{PeakCpuTemp=benchmarkPeakTemp,PeakCpuClock=benchmarkPeakClock};
            benchmarkHistory=BenchmarkHistory.Add(benchmark);BenchmarkGrid.ItemsSource=benchmarkHistory;BenchmarkTimeline.ItemsSource=benchmark.Timeline;
            var prior=benchmarkHistory.Skip(1).FirstOrDefault(b=>b.TestVersion==benchmark.TestVersion&&b.MultiSeconds==benchmark.MultiSeconds&&b.Threads==benchmark.Threads&&b.MultiMiBs>0&&b.SingleMiBs>0);
            BenchmarkStatus.Text=$"Un thread: {benchmark.SingleMiBs:N1} MiB/s · {benchmark.Threads} thread: {benchmark.MultiMiBs:N1} MiB/s · {plan}"+(prior==null?"":$" · vs test precedente ({prior.PowerPlan}): single {(100*(benchmark.SingleMiBs/prior.SingleMiBs-1)):+0.00;-0.00;0.00}% · multi {(100*(benchmark.MultiMiBs/prior.MultiMiBs-1)):+0.00;-0.00;0.00}%");
        }catch(OperationCanceledException){BenchmarkStatus.Text=benchmarkThermalStop?"Interrotto: temperatura CPU ≥ 90°C.":"Test interrotto.";}
        catch(Exception ex){BenchmarkStatus.Text="Benchmark/storico: "+ex.Message;}
        finally {benchmarkCancel=null;BenchmarkButton.IsEnabled=true;CancelBenchmarkButton.IsEnabled=false;BenchmarkDuration.IsEnabled=true;BenchmarkProgress.Visibility=Visibility.Collapsed;}
    }
    private void CancelBenchmark(object sender,RoutedEventArgs e)=>benchmarkCancel?.Cancel();
    private sealed class SensorAccum {
        public SensorReading Last;public double Min,Max,Sum;public int N;
        public SensorAccum(SensorReading s){Last=s;Min=Max=Sum=s.Value;N=1;}
        public void Add(SensorReading s){Last=s;Min=Math.Min(Min,s.Value);Max=Math.Max(Max,s.Value);Sum+=s.Value;N++;}
    }
    private readonly Dictionary<string,SensorAccum> sensorStats=new();
    private HashSet<string> currentSensors=new();
    private Snapshot? latest;
    private void AccumulateSensors(Snapshot snapshot){
        latest=snapshot;currentSensors=new();
        foreach(var s in snapshot.Sensors){
            var id=s.Id??s.Device+"|"+s.Category+"|"+s.Type+"|"+s.Name;
            if(!currentSensors.Add(id))continue;
            if(sensorStats.TryGetValue(id,out var a))a.Add(s);else if(sensorStats.Count<1500)sensorStats[id]=new(s);
        }
    }
    private static string SensorUnit(string type)=>type switch{"Temperature"=>"°C","Clock"=>"MHz","Power"=>"W","Voltage"=>"V","Fan"=>"RPM","Load" or "Level" or "Control"=>"%","Data"=>"GB","SmallData"=>"MB","Throughput"=>"B/s",_=>type};
    private List<SensorSummary> SensorRows()=>sensorStats.Where(x=>currentSensors.Contains(x.Key)).Select(x=>{var a=x.Value;return new SensorSummary(a.Last.Device,a.Last.Category,a.Last.Type,a.Last.Name,SensorUnit(a.Last.Type),a.Last.Value,a.Min,a.Sum/a.N,a.Max,a.N,x.Key);}).OrderBy(x=>x.Device).ThenBy(x=>x.Type).ThenBy(x=>x.Name).ToList();
    private void SensorSearchChanged(object sender,TextChangedEventArgs e)=>ShowSensors();
    private void SensorFilterChanged(object sender,SelectionChangedEventArgs e)=>ShowSensors();
    private void ResetSensors(object sender,RoutedEventArgs e){sensorStats.Clear();if(latest!=null)AccumulateSensors(latest);ShowSensors();}
    private void ShowSensors(){
        if(SensorGrid==null||SensorCategory==null||SensorSearch==null||SensorSummaryText==null)return;
        string category=(SensorCategory.SelectedItem as ComboBoxItem)?.Content?.ToString()??"Principali";string search=SensorSearch.Text.Trim();
        var rows=SensorRows();
        var filtered=rows.Where(r=>category switch{
            "CPU"=>r.Category=="Cpu","GPU"=>r.Category.StartsWith("Gpu"),"RAM"=>r.Category=="Memory","Dischi"=>r.Category=="Storage","Ventole"=>r.Type=="Fan","Tutti"=>true,
            _=>r.Type=="Temperature"&&!r.Name.Contains("Warning",StringComparison.OrdinalIgnoreCase)&&!r.Name.Contains("Critical",StringComparison.OrdinalIgnoreCase)||r.Type=="Power"||r.Type=="Fan"||r.Name is "CPU Total" or "GPU Core" or "GPU Memory" or "Memory" or "Life"
        }).Where(r=>r.Name.Contains(search,StringComparison.OrdinalIgnoreCase)||r.Device.Contains(search,StringComparison.OrdinalIgnoreCase)).ToList();
        SensorGrid.ItemsSource=filtered;SensorSummaryText.Text=$"{filtered.Count} di {rows.Count} sensori · CPU temperatura {Temp(latest?.CpuTemp)} · frequenza {(latest?.CpuClockMhz is double clock?$"{clock:N0} MHz":"N/D")}. Statistiche dei campioni validi di sessione, non picchi assoluti.";
    }
    private ScheduledTaskAudit? taskAudit;
    private readonly List<TaskChange> taskChanges=new();
    private CancellationTokenSource? taskCancel;
    private bool taskBusy;
    private async Task RefreshTaskAudit(){
        if(taskBusy)return;taskBusy=true;TaskScanButton.IsEnabled=false;TaskCancelButton.IsEnabled=true;RefreshTaskButtons();TaskStatus.Text="Lettura attività pianificate…";
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);taskCancel=cts;
        try{
            taskAudit=await Task.Run(()=>ScheduledTasks.Scan(cts.Token),cts.Token);ShowTaskRows();
            TaskStatus.Text=$"{taskAudit.Tasks.Count} attività · {taskAudit.Tasks.Count(t=>t.Enabled)} abilitate · {taskAudit.Tasks.Count(t=>t.CanDisable)} candidati disattivabili"+(taskAudit.Limited?" · risultati parziali":"")+(taskAudit.Warnings.Count>0?"\n"+string.Join("\n",taskAudit.Warnings.Take(5)):"");
        }catch(OperationCanceledException){TaskStatus.Text="Analisi interrotta.";}catch(Exception ex){TaskStatus.Text=ex.Message;}
        finally{taskCancel=null;taskBusy=false;TaskScanButton.IsEnabled=true;TaskCancelButton.IsEnabled=false;RefreshTaskButtons();}
    }
    private async void ScanTasks(object sender,RoutedEventArgs e)=>await RefreshTaskAudit();
    private void CancelTasks(object sender,RoutedEventArgs e)=>taskCancel?.Cancel();
    private void TaskFilterChanged(object sender,SelectionChangedEventArgs e)=>ShowTaskRows();
    private void TaskSearchChanged(object sender,TextChangedEventArgs e)=>ShowTaskRows();
    private void ShowTaskRows(){
        if(TaskGrid==null||TaskFilterMode==null||TaskSearch==null||taskAudit==null)return;
        string mode=(TaskFilterMode.SelectedItem as ComboBoxItem)?.Content?.ToString()??"Da verificare";string q=TaskSearch.Text.Trim();
        TaskGrid.ItemsSource=taskAudit.Tasks.Where(t=>mode switch{"Tutte"=>true,"Attive"=>t.Enabled,"Disattivate"=>!t.Enabled,"Ripristinabili"=>t.CanRestore,_=>t.Actions.Any(a=>a.Missing==true)||t.Result=="0x80070002"||t.CanRestore}).Where(t=>t.Path.Contains(q,StringComparison.OrdinalIgnoreCase)||t.Author.Contains(q,StringComparison.OrdinalIgnoreCase)||t.Actions.Any(a=>a.Path.Contains(q,StringComparison.OrdinalIgnoreCase))).ToList();
    }
    private void RefreshTaskButtons(){
        if(TaskGrid==null||TaskDisableButton==null||TaskRestoreButton==null)return;
        var t=TaskGrid.SelectedItem as ScheduledTaskReading;
        TaskDisableButton.IsEnabled=elevated&&!taskBusy&&t?.CanDisable==true;
        TaskRestoreButton.IsEnabled=elevated&&!taskBusy&&t?.CanRestore==true;
    }
    private void TaskSelected(object sender,SelectionChangedEventArgs e){
        RefreshTaskButtons();
        if(TaskDetail!=null&&TaskGrid.SelectedItem is ScheduledTaskReading t)
            TaskDetail.Text=t.Path+" · "+t.Author+"\n"+t.Note+" · "+t.Result+"\n"+string.Join("\n",t.Actions.Select(a=>a.Path+" "+a.Arguments+" · "+(a.Missing==true?"Mancante":a.Missing==false?"Presente":"N/D")));
    }
    private async void DisableSelectedTask(object sender,RoutedEventArgs e)=>await ChangeTask(false);
    private async void RestoreSelectedTask(object sender,RoutedEventArgs e)=>await ChangeTask(true);
    private async Task ChangeTask(bool enable){
        if(taskBusy||!elevated||TaskGrid.SelectedItem is not ScheduledTaskReading t||!(enable?t.CanRestore:t.CanDisable))return;
        if(MessageBox.Show(this,(enable?"Riattivare":"Disattivare")+" l'attività "+t.Path+"?\n"+string.Join("\n",t.Actions.Select(a=>a.Path))+"\nL'attività non viene eliminata.","Attività pianificata",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes)return;
        taskBusy=true;TaskScanButton.IsEnabled=false;RefreshTaskButtons();string status;
        try{var result=await Task.Run(()=>ScheduledTasks.Change(t,enable));taskChanges.Add(result);if(taskChanges.Count>200)taskChanges.RemoveAt(0);status=result.Action+" confermata: "+t.Path;}
        catch(Exception ex){status="Modifica non confermata: "+ex.Message;}
        finally{taskBusy=false;TaskScanButton.IsEnabled=true;RefreshTaskButtons();}
        await RefreshTaskAudit();TaskStatus.Text=status+"\n"+TaskStatus.Text;
    }
    private void OpenTaskScheduler(object sender,RoutedEventArgs e){
        try{using var p=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"taskschd.msc")){UseShellExecute=true});}
        catch(Exception ex){TaskStatus.Text=ex.Message;}
    }
    private readonly HashSet<string> residueExclusions=new(StringComparer.OrdinalIgnoreCase);
    private static string ResidueExclusionFile=>Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"MonitorX","residue-exclusions.json");
    private void SaveResidueExclusions(){
        Directory.CreateDirectory(Path.GetDirectoryName(ResidueExclusionFile)!);var temp=ResidueExclusionFile+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{File.WriteAllText(temp,JsonSerializer.Serialize(residueExclusions));File.Move(temp,ResidueExclusionFile,true);}finally{try{File.Delete(temp);}catch{}}
    }
    private void ShowResidues(){
        if(residues==null)return;ResidueGrid.ItemsSource=residues.Candidates.Where(r=>!residueExclusions.Contains(r.Path)).ToList();
    }
    private void ExcludeResidue(object sender,RoutedEventArgs e){
        var rows=ResidueGrid.SelectedItems.OfType<ResidueReading>().Where(r=>r.Kind=="Cartella non associata").ToList();if(rows.Count==0)return;
        if(MessageBox.Show(this,$"Nascondere {rows.Count} cartelle dalle scansioni visualizzate? Non modifica i file.","Escludi cartelle",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        try{foreach(var r in rows)if(residueExclusions.Count<2000)residueExclusions.Add(r.Path);SaveResidueExclusions();ShowResidues();ResidueStatus.Text=$"{residueExclusions.Count} percorsi esclusi. Le esclusioni non cancellano file.";}catch(Exception ex){ResidueStatus.Text=ex.Message;}
    }
    private void ResetResidueExclusions(object sender,RoutedEventArgs e){
        if(MessageBox.Show(this,"Mostrare nuovamente tutti i percorsi esclusi?","Esclusioni",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        try{residueExclusions.Clear();SaveResidueExclusions();ShowResidues();}catch(Exception ex){ResidueStatus.Text=ex.Message;}
    }
    private void OpenResidueFolder(object sender,RoutedEventArgs e){
        if(ResidueGrid.SelectedItem is not ResidueReading r)return;
        if(r.Kind!="Cartella non associata"&&r.Kind!="Temp/cache"){ResidueDetail.Text="Apertura disponibile per le cartelle, non per le azioni o gli eseguibili.";return;}
        try{if(!Directory.Exists(r.Path))throw new DirectoryNotFoundException();using var p=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){UseShellExecute=false,ArgumentList={r.Path}});}
        catch(Exception ex){ResidueDetail.Text=ex.Message;}
    }
    private async void MeasureResidue(object sender,RoutedEventArgs e){
        if(residueCancel!=null||ResidueGrid.SelectedItem is not ResidueReading r||residues==null||(r.Kind!="Cartella non associata"&&r.Kind!="Temp/cache"))return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);residueCancel=cts;ResidueButton.IsEnabled=false;ResidueMeasureButton.IsEnabled=false;CancelResidueButton.IsEnabled=true;
        try{
            var result=await Task.Run(()=>Maintenance.AnalyzeSpace(r.Path,cts.Token),cts.Token);
            var revised=r with{Bytes=result.Bytes,Count=(int?)Math.Min(result.Files,int.MaxValue),Modified=Directory.GetLastWriteTime(r.Path),SizePartial=result.Limited||result.Skipped>0};
            residues=residues with{Candidates=residues.Candidates.Select(x=>x==r?revised:x).ToList()};ShowResidues();
            ResidueDetail.Text=r.Path+$" · {result.Bytes/1048576d:N1} MiB · {result.Files} file"+(revised.SizePartial==true?" · risultato parziale":"")+"\n"+r.Reason;
        }catch(OperationCanceledException){ResidueDetail.Text="Misurazione interrotta.";}catch(Exception ex){ResidueDetail.Text=ex.Message;}
        finally{residueCancel=null;ResidueButton.IsEnabled=true;ResidueMeasureButton.IsEnabled=true;CancelResidueButton.IsEnabled=false;}
    }
    private ResidueResult? residues;
    private DuplicateResult? duplicates;
    private CancellationTokenSource? residueCancel,duplicateCancel;
    private async void ScanResidues(object sender,RoutedEventArgs e){
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);residueCancel=cts;ResidueButton.IsEnabled=false;CancelResidueButton.IsEnabled=true;ResidueStatus.Text="Analisi in sola lettura…";
        try{residues=await Task.Run(()=>ResidueAudit.Scan(cts.Token),cts.Token);ShowResidues();ResidueStatus.Text=$"{residues.Candidates.Count} indizi · {residues.Visited} elementi esaminati"+(residues.Limited?" · risultati parziali":"")+(residues.Warnings.Count>0?"\n"+string.Join("\n",residues.Warnings.Take(6)):"")+"\nNon eliminare in base al solo elenco.";}
        catch(OperationCanceledException){ResidueStatus.Text="Analisi interrotta.";}catch(Exception ex){ResidueStatus.Text=ex.Message;}
        finally{residueCancel=null;ResidueButton.IsEnabled=true;CancelResidueButton.IsEnabled=false;}
    }
    private void CancelResidues(object sender,RoutedEventArgs e)=>residueCancel?.Cancel();
    private void ResidueSelected(object sender,SelectionChangedEventArgs e){if(ResidueDetail!=null&&ResidueGrid.SelectedItem is ResidueReading r)ResidueDetail.Text=r.Path+"\n"+r.Reason;}
    private async void ScanDuplicates(object sender,RoutedEventArgs e){
        var dialog=new OpenFolderDialog{Title="Scegli cartella da confrontare"};if(dialog.ShowDialog()!=true)return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);duplicateCancel=cts;DuplicateButton.IsEnabled=false;CancelDuplicateButton.IsEnabled=true;DuplicateStatus.Text="Confronto file in corso…";
        try{duplicates=await Task.Run(()=>ResidueAudit.Duplicates(dialog.FolderName,cts.Token),cts.Token);DuplicateGrid.ItemsSource=duplicates.Files;DuplicateStatus.Text=$"{duplicates.Files.Count} file in gruppi con hash identico · {duplicates.Visited} elementi · {duplicates.Skipped} saltati"+(duplicates.Limited?" · risultati parziali":"")+". Nessuna eliminazione.";}
        catch(OperationCanceledException){DuplicateStatus.Text="Confronto interrotto.";}catch(Exception ex){DuplicateStatus.Text=ex.Message;}
        finally{duplicateCancel=null;DuplicateButton.IsEnabled=true;CancelDuplicateButton.IsEnabled=false;}
    }
    private void CancelDuplicates(object sender,RoutedEventArgs e)=>duplicateCancel?.Cancel();
    private async void CheckUpdates(object sender,RoutedEventArgs e)=>await CheckUpdateCore();
    private async Task CheckUpdateCore() {
        CheckUpdateButton.IsEnabled=false; InstallUpdateButton.IsEnabled=false; UpdateStatus.Text="Verifica in corso…";
        try {
            release=await Updater.Check(stop.Token);
            UpdateStatus.Text=release==null?"Nessuna release più recente accessibile.":$"Disponibile v{release.Version}.";
            InstallUpdateButton.IsEnabled=release!=null && !elevated;
            if(release!=null && elevated) UpdateStatus.Text += " Chiudi e riapri in modalità standard per installare.";
        } catch(Exception ex) { UpdateStatus.Text="Controllo non riuscito: "+ex.Message; }
        finally { CheckUpdateButton.IsEnabled=true; }
    }
    private async void InstallUpdate(object sender,RoutedEventArgs e) {
        if(release==null || elevated || benchmarkCancel!=null || taskBusy) return;
        if(MessageBox.Show(this,"La nuova versione verrà scaricata, verificata e avviata. La sessione corrente non salvata verrà chiusa; esporta prima il report se necessario. Continuare?","Aggiornamento",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
        CheckUpdateButton.IsEnabled=false; InstallUpdateButton.IsEnabled=false; UpdateStatus.Text="Download e verifica in corso…";
        try {
            AppUpdateProgress.Value=0;AppUpdateProgress.IsIndeterminate=true;AppUpdateProgress.Visibility=Visibility.Visible;
            var progress=new Progress<(double? Percent,string Status)>(p=>{AppUpdateProgress.IsIndeterminate=p.Percent==null; if(p.Percent is double percent)AppUpdateProgress.Value=percent;UpdateStatus.Text=p.Status;});
            var exe=await Updater.Install(release,stop.Token,progress);
            var p=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe){UseShellExecute=true,WorkingDirectory=System.IO.Path.GetDirectoryName(exe)!});
            if(p==null) throw new InvalidOperationException("Avvio non riuscito.");
            p.Dispose(); Application.Current.Shutdown();
        } catch(Exception ex) { UpdateStatus.Text="Aggiornamento non riuscito: "+ex.Message; CheckUpdateButton.IsEnabled=true; InstallUpdateButton.IsEnabled=true; }
        finally {AppUpdateProgress.Visibility=Visibility.Collapsed;}
    }

    private CancellationTokenSource? spaceCancel;
    private SpaceScan? spaceScan;
    private void FilterPrograms(object sender,TextChangedEventArgs e)=>RefreshPrograms();
    private void RefreshPrograms() {
        if(ProgramsGrid==null || ProgramFilter==null || diagnostics==null) return;
        var q=ProgramFilter.Text.Trim();
        ProgramsGrid.ItemsSource=diagnostics.InstalledPrograms.Where(p=>p.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||p.Publisher.Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
    }
    private void FilterServices(object sender,TextChangedEventArgs e)=>RefreshServices();
    private void RefreshServices() {
        if(ServicesGrid==null || ServiceFilter==null || diagnostics==null) return;
        var q=ServiceFilter.Text.Trim();
        ServicesGrid.ItemsSource=diagnostics.Services.Where(p=>p.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||p.DisplayName.Contains(q,StringComparison.OrdinalIgnoreCase)||p.Path.Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
    }
    private void ServiceSelected(object sender,SelectionChangedEventArgs e) {
        if(ServiceDetail!=null && ServicesGrid.SelectedItem is ServiceReading s)
            ServiceDetail.Text=$"{s.Name} · PID {s.Pid} · {s.Account}\n{s.Path}\n{s.Note}";
    }
    private void BootEventSelected(object sender,SelectionChangedEventArgs e) {
        if(BootDetail!=null && BootEventsGrid.SelectedItem is EventReading ev) BootDetail.Text=ev.Message;
    }
    private async void UninstallSelected(object sender,RoutedEventArgs e) {
        if(ProgramsGrid.SelectedItem is not ProgramReading p) {ProgramStatus.Text="Seleziona un programma.";return;}
        try {
            if(p.Note.StartsWith("Componente nascosto")) {ProgramStatus.Text="Componente nascosto: usa il programma proprietario o le Impostazioni Windows.";return;}
            if(!elevated && SystemAudit.VerifyMsi(p)) {
                if(MessageBox.Show(this,$"Avviare la disinstallazione di {p.Name} ({p.Version})? Windows Installer mostrerà la propria interfaccia. Salva il lavoro prima di continuare.","Disinstallazione",MessageBoxButton.YesNo,MessageBoxImage.Warning)!=MessageBoxResult.Yes) return;
                var exe=System.IO.Path.Combine(Environment.SystemDirectory,"msiexec.exe");
                var psi=new System.Diagnostics.ProcessStartInfo(exe) {UseShellExecute=true,Arguments="/x "+p.MsiProductCode+" /norestart"};
                using var process=System.Diagnostics.Process.Start(psi);
                if(process==null) throw new InvalidOperationException("Avvio non riuscito.");
                ProgramStatus.Text="Disinstallazione interattiva avviata. Attendi il termine.";
                await process.WaitForExitAsync(stop.Token);
                ProgramStatus.Text=$"Windows Installer ha restituito {process.ExitCode}. Ripeti Analizza sistema per aggiornare l'inventario.";
            } else {
                if(MessageBox.Show(this,$"Aprire App installate di Windows per cercare e disinstallare {p.Name}?","Disinstallazione guidata",MessageBoxButton.YesNo)!=MessageBoxResult.Yes) return;
                using var process=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:appsfeatures"){UseShellExecute=true});
                ProgramStatus.Text="Cerca: "+p.Name+". Poi conferma in Windows.";
            }
        } catch(Exception ex) {ProgramStatus.Text="Disinstallazione non avviata o interrotta: "+ex.Message;}
    }
    private async void ScanSpace(object sender,RoutedEventArgs e) {
        var dialog=new OpenFolderDialog{Title="Seleziona cartella o unità per l'analisi dello spazio"};
        if(dialog.ShowDialog()!=true)return;
        SpaceButton.IsEnabled=false;CancelSpaceButton.IsEnabled=true; SpaceStatus.Text="Scansione in corso…";
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);spaceCancel=cts;
        try {
            spaceScan=await Task.Run(()=>Maintenance.AnalyzeSpace(dialog.FolderName,cts.Token),cts.Token);
            SpaceFoldersGrid.ItemsSource=spaceScan.Folders; SpaceFilesGrid.ItemsSource=spaceScan.LargestFiles;
            SpaceStatus.Text=$"{spaceScan.Files:N0} file · {spaceScan.Bytes/1073741824d:N2} GiB logici · {spaceScan.Skipped} elementi saltati"+(spaceScan.Limited?" · limite raggiunto, risultati parziali":"");
        } catch(OperationCanceledException){SpaceStatus.Text="Scansione interrotta.";}
        catch(Exception ex){SpaceStatus.Text=ex.Message;}
        finally {spaceCancel=null;SpaceButton.IsEnabled=true;CancelSpaceButton.IsEnabled=false;}
    }
    private void CancelSpace(object sender,RoutedEventArgs e)=>spaceCancel?.Cancel();

    private DriverAuditResult? driverAudit;
    private DriverUpdateResult? driverUpdates;
    private DriverLocalPackages? localDriverPackages;
    private readonly List<DriverTransfer> driverTransfers=new();
    private bool driverTransferBusy;
    private void DriverCandidateSelected(object sender,SelectionChangedEventArgs e)=>RefreshTransferButtons();
    private void RefreshTransferButtons(){
        if(DriverDownloadButton==null||DriverInstallButton==null||DriverUpdatesGrid==null)return;
        var candidate=DriverUpdatesGrid.SelectedItem as DriverCandidate;
        bool valid=elevated&&!driverTransferBusy&&DriverUpdateButton.IsEnabled&&candidate?.Revision!=null&&Guid.TryParse(candidate.UpdateId,out _);
        DriverDownloadButton.IsEnabled=valid&&candidate?.Downloaded!=true;
        DriverInstallButton.IsEnabled=valid&&candidate?.Downloaded==true;
    }
    private void OpenWindowsUpdate(object sender,RoutedEventArgs e){
        try{using var p=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("ms-settings:windowsupdate"){UseShellExecute=true});}
        catch(Exception ex){DriverTransferStatus.Text=ex.Message;}
    }
    private bool AcceptDriverLicense(string text){
        var dialog=new Window{Owner=this,Title="Condizioni di licenza del driver",Width=720,Height=550,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var dock=new DockPanel{Margin=new Thickness(12)};
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var accept=new Button{Content="Accetto",Margin=new Thickness(5),Padding=new Thickness(15,8,15,8)};
        var reject=new Button{Content="Annulla",IsCancel=true,Margin=new Thickness(5),Padding=new Thickness(15,8,15,8)};
        accept.Click+=(_,_)=>dialog.DialogResult=true;buttons.Children.Add(reject);buttons.Children.Add(accept);DockPanel.SetDock(buttons,Dock.Bottom);dock.Children.Add(buttons);
        dock.Children.Add(new TextBox{Text=text,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        dialog.Content=dock;return dialog.ShowDialog()==true;
    }
    private async void DownloadDriver(object sender,RoutedEventArgs e)=>await TransferDriver(false);
    private async void InstallDriver(object sender,RoutedEventArgs e)=>await TransferDriver(true);
    private async Task TransferDriver(bool install){
        if(!elevated||driverTransferBusy||DriverUpdatesGrid.SelectedItem is not DriverCandidate c)return;
        if(install&&c.Downloaded!=true)return;
        var note=install?"Installare questo solo driver? Salva il lavoro: il dispositivo potrebbe interrompersi temporaneamente. MonitorX non riavvia il PC.":"Scaricare questo solo driver nella cache di Windows Update? Il download non installa nulla.";
        if(MessageBox.Show(this,c.Title+"\n\n"+note,install?"Installa driver":"Scarica driver",MessageBoxButton.YesNo,install?MessageBoxImage.Warning:MessageBoxImage.Question)!=MessageBoxResult.Yes)return;
        driverTransferBusy=true;DriverUpdateButton.IsEnabled=false;RefreshTransferButtons();DriverTransferProgress.Visibility=Visibility.Visible;
        try{
            var result=await Task.Run(()=>DriverAudit.Transfer(c,install,license=>Dispatcher.Invoke(()=>AcceptDriverLicense(license)),status=>Dispatcher.Invoke(()=>{DriverTransferStatus.Text=status;})));
            driverTransfers.Add(result);if(driverTransfers.Count>100)driverTransfers.RemoveAt(0);
            DriverTransferStatus.Text=result.Status+(result.HResult is int hr?$" · HRESULT 0x{hr:X8}":"")+(result.RebootRequired?" · Riavvio richiesto.":"");
            if(driverUpdates!=null){
                bool installed=install&&result.Status=="Installazione riuscita.";
                var candidates=driverUpdates.Candidates.Where(x=>!installed||x!=c).Select(x=>x==c&&result.Downloaded.HasValue?x with{Downloaded=result.Downloaded}:x).ToList();
                driverUpdates=driverUpdates with{Candidates=candidates};DriverUpdatesGrid.ItemsSource=candidates;
                if(!installed)DriverUpdatesGrid.SelectedItem=candidates.FirstOrDefault(x=>x.UpdateId==c.UpdateId&&x.Revision==c.Revision);
                else DriverTransferStatus.Text+=" Ripeti Analizza driver per verificare la versione installata.";
            }
        }catch(Exception ex){DriverTransferStatus.Text=ex.Message;}
        finally{driverTransferBusy=false;DriverUpdateButton.IsEnabled=true;DriverTransferProgress.Visibility=Visibility.Collapsed;RefreshTransferButtons();}
    }
    private async void ScanDrivers(object sender,RoutedEventArgs e) {
        DriverScanButton.IsEnabled=false; ScanButton.IsEnabled=false; DriverStatus.Text="Inventario in corso…";
        try {driverAudit=await Task.Run(DriverAudit.Read);PresentDrivers();}
        catch(Exception ex){DriverStatus.Text="Inventario non riuscito: "+ex.Message;}
        finally{DriverScanButton.IsEnabled=true;ScanButton.IsEnabled=true;}
    }
    private void PresentDrivers() {
        if(driverAudit==null)return;
        DriverStatus.Text=$"{driverAudit.Drivers.Count} driver rilevati · {driverAudit.Changes.Count} cambi registrati · {driverAudit.Warnings.Count} limitazioni"+(driverAudit.Warnings.Count>0?"\n"+string.Join("\n",driverAudit.Warnings):"");
        DriverChangesGrid.ItemsSource=driverAudit.Changes;DriverEventsGrid.ItemsSource=driverAudit.Events;RefreshDrivers();
    }
    private void FilterDrivers(object sender,TextChangedEventArgs e)=>RefreshDrivers();
    private void RefreshDrivers() {
        if(DriversGrid==null||DriverFilter==null||driverAudit==null)return;
        var q=DriverFilter.Text.Trim();
        DriversGrid.ItemsSource=driverAudit.Drivers.Where(d=>d.Name.Contains(q,StringComparison.OrdinalIgnoreCase)||d.Provider.Contains(q,StringComparison.OrdinalIgnoreCase)||d.Class.Contains(q,StringComparison.OrdinalIgnoreCase)||d.Version.Contains(q,StringComparison.OrdinalIgnoreCase)).ToList();
    }
    private void DriverSelected(object sender,SelectionChangedEventArgs e)=>PresentSelectedDriver();
    private void PresentSelectedDriver() {
        if(DriverDetail==null||DriversGrid.SelectedItem is not DriverReading d)return;
        var matches=driverUpdates?.Candidates.Where(c=>c.HardwareId!="N/D"&&d.HardwareIds.Contains(c.HardwareId,StringComparer.OrdinalIgnoreCase)).Select(c=>c.Title).ToList();
        string candidates=matches==null?"Ricerca aggiornamenti non eseguita":matches.Count==0?"Nessun candidato associato tramite ID hardware (non prova che sia aggiornato)":"Candidati Windows Update: "+string.Join(" · ",matches);
        DriverDetail.Text=$"{d.Name} · INF {d.Inf} · Firma: {(d.Signed==true?"sì":d.Signed==false?"no":"N/D")} · Presente: {(d.Present==true?"sì":d.Present==false?"no":"N/D")}\nVersione: {d.Version} · Data: {d.DriverDate} · Problema PnP: {d.ProblemCode?.ToString()??"N/D"}\n{candidates}\nID istanza: {d.DeviceId}";
    }
    private async void SearchDriverUpdates(object sender,RoutedEventArgs e) {
        if(MessageBox.Show(this,"Cercare aggiornamenti driver applicabili tramite Windows Update? Richiede Internet e può durare alcuni minuti. Non installa nulla.","Ricerca driver",MessageBoxButton.YesNo)!=MessageBoxResult.Yes)return;
        DriverUpdateButton.IsEnabled=false;RefreshTransferButtons();DriverUpdateStatus.Text="Windows Update: ricerca in corso…";
        try {
            driverUpdates=await Task.Run(DriverAudit.SearchUpdates);
            DriverUpdatesGrid.ItemsSource=driverUpdates.Candidates;
            DriverUpdateStatus.Text=driverUpdates.Status+" · I driver OEM possono essere più recenti o più adatti; non è una valutazione di stabilità.";
            PresentSelectedDriver();
        }catch(Exception ex){DriverUpdateStatus.Text=ex.Message;}
        finally{DriverUpdateButton.IsEnabled=true;RefreshTransferButtons();}
    }
    private async void InspectLocalDrivers(object sender,RoutedEventArgs e) {
        if(DriversGrid.SelectedItem is not DriverReading d){LocalDriverText.Text="Seleziona un dispositivo.";return;}
        DriverLocalButton.IsEnabled=false;LocalDriverText.Text="Lettura pacchetti locali…";
        try {localDriverPackages=await DriverAudit.LocalPackages(d,stop.Token);LocalDriverText.Text=$"{d.Name} · esito {localDriverPackages.ExitCode?.ToString()??"N/D"}\n"+localDriverPackages.Output;}
        catch(Exception ex){LocalDriverText.Text="Lettura non riuscita: "+ex.Message;}
        finally{DriverLocalButton.IsEnabled=true;}
    }
    private void DriverEventSelected(object sender,SelectionChangedEventArgs e){if(DriverEventText!=null&&DriverEventsGrid.SelectedItem is EventReading ev)DriverEventText.Text=ev.Message;}
    private void OpenNvidia(object sender,RoutedEventArgs e)=>OpenDriverSite("https://www.nvidia.com/en-us/drivers/");
    private void OpenAmd(object sender,RoutedEventArgs e)=>OpenDriverSite("https://www.amd.com/en/support/download/drivers.html");
    private void OpenAsus(object sender,RoutedEventArgs e)=>OpenDriverSite("https://www.asus.com/support/download-center/");
    private void OpenDriverSite(string url) {
        try{using var p=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url){UseShellExecute=true});}
        catch(Exception ex){DriverStatus.Text=ex.Message;}
    }
}