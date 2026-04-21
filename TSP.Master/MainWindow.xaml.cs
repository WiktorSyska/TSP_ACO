using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TSP.Master;

/// <summary>
/// Model danych do wyświetlania postępu Workera w UI (binding).
/// </summary>
public class WorkerProgressItem : INotifyPropertyChanged
{
    private string _workerId = "";
    private int _progressPercent;
    private string _statusText = "";

    public string WorkerId
    {
        get => _workerId;
        set { _workerId = value; OnPropertyChanged(nameof(WorkerId)); }
    }

    public int ProgressPercent
    {
        get => _progressPercent;
        set { _progressPercent = value; OnPropertyChanged(nameof(ProgressPercent)); }
    }

    public string StatusText
    {
        get => _statusText;
        set { _statusText = value; OnPropertyChanged(nameof(StatusText)); }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// Wrapper wokół WorkerInfo dla listy z checkboxami.
/// Zmiana IsEnabled propaguje się do WorkerManager.
/// </summary>
public class WorkerCheckItem : INotifyPropertyChanged
{
    private readonly WorkerManager _manager;
    private readonly WorkerInfo _info;

    public WorkerCheckItem(WorkerManager manager, WorkerInfo info)
    {
        _manager = manager;
        _info = info;
    }

    public string WorkerId => _info.WorkerId;

    public string DisplayText => $"{_info.WorkerId} @ {_info.Address}:{_info.Port}  [{_info.CpuCores} CPU]";

    public string Tooltip => $"ID: {_info.WorkerId}\nAdres: {_info.Address}:{_info.Port}\nRdzenie CPU: {_info.CpuCores}";

    public bool IsEnabled
    {
        get => _info.IsEnabled;
        set
        {
            if (_info.IsEnabled != value)
            {
                _manager.SetEnabled(_info.WorkerId, value);
                OnPropertyChanged(nameof(IsEnabled));
            }
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnPropertyChanged(string name) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public partial class MainWindow : Window
{
    private TspInstance? _instance;
    private TaskCoordinator? _coordinator;
    private CancellationTokenSource? _cts;
    private DateTime _startTime;

    /// <summary>Kolekcja postępu per Worker — bindowana do UI.</summary>
    private readonly ObservableCollection<WorkerProgressItem> _workerProgress = new();

    /// <summary>Kolekcja Workerów z checkboxami — bindowana do UI.</summary>
    private readonly ObservableCollection<WorkerCheckItem> _workerChecks = new();

    /// <summary>Flaga do rozróżnienia zmiany presetu od ręcznej edycji pól.</summary>
    private bool _suppressCustomPreset;

    public MainWindow()
    {
        InitializeComponent();

        WorkerProgressPanel.ItemsSource = _workerProgress;
        WorkerCheckList.ItemsSource = _workerChecks;

        App.Workers.WorkerListChanged += () => Dispatcher.Invoke(RefreshWorkerList);
        RefreshWorkerList();
    }

    // ═══════════════════════════════════════════════════════════════
    // Presety ziarnistości
    // ═══════════════════════════════════════════════════════════════

    private void CmbGranularity_Changed(object sender, SelectionChangedEventArgs e)
    {
        // Podczas ładowania XAML event może odpalić się ZANIM TxtAnts/TxtIterations
        // zostaną utworzone (bo są zdefiniowane niżej w drzewie XAML).
        // IsInitialized=true dopiero po pełnym zbudowaniu drzewa.
        if (!IsInitialized) return;
        if (TxtAnts == null || TxtIterations == null) return;
        if (CmbGranularity.SelectedItem is not ComboBoxItem item) return;
        var tag = item.Tag?.ToString();

        _suppressCustomPreset = true;
        try
        {
            switch (tag)
            {
                case "fine":
                    // Dużo częsta synchronizacja — mało pracy lokalnej
                    TxtAnts.Text = "5";
                    TxtIterations.Text = "5";
                    break;
                case "medium":
                    TxtAnts.Text = "10";
                    TxtIterations.Text = "20";
                    break;
                case "coarse":
                    // Rzadka synchronizacja — dużo pracy lokalnej
                    TxtAnts.Text = "50";
                    TxtIterations.Text = "100";
                    break;
                case "custom":
                    // Nic nie zmieniamy
                    break;
            }
        }
        finally
        {
            _suppressCustomPreset = false;
        }
    }

    /// <summary>
    /// Gdy użytkownik ręcznie zmienia TxtAnts albo TxtIterations,
    /// przełącz combo na "Własny" (jeśli zmiana nie pochodzi z presetu).
    /// </summary>
    private void CustomParam_Changed(object sender, TextChangedEventArgs e)
    {
        if (_suppressCustomPreset) return;
        if (!IsInitialized) return;
        if (CmbGranularity == null) return;

        foreach (var obj in CmbGranularity.Items)
        {
            if (obj is ComboBoxItem cbi && cbi.Tag?.ToString() == "custom")
            {
                if (!cbi.IsSelected) CmbGranularity.SelectedItem = cbi;
                return;
            }
        }
    }

    private string GetSelectedGranularity()
    {
        if (CmbGranularity.SelectedItem is ComboBoxItem item)
            return item.Tag?.ToString() ?? "custom";
        return "custom";
    }

    // ═══════════════════════════════════════════════════════════════
    // Ładowanie pliku .tsp
    // ═══════════════════════════════════════════════════════════════

    private void BtnLoadFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Filter = "TSP files (*.tsp)|*.tsp|All files (*.*)|*.*",
            Title = "Wybierz plik TSP"
        };

        if (dlg.ShowDialog() == true)
        {
            try
            {
                _instance = GraphLoader.LoadFromFile(dlg.FileName);
                TxtInstanceInfo.Text = $"{_instance.Name}\n{_instance.CityCount} miast";
                Log($"Załadowano: {_instance.Name}, {_instance.CityCount} miast");
                DrawCities();

                TxtOptimalInput.Text = GetKnownOptimum(_instance.Name);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Błąd ładowania: {ex.Message}");
            }
        }
    }

    private static string GetKnownOptimum(string instanceName)
    {
        var name = instanceName.ToLowerInvariant().Trim();
        return name switch
        {
            "dj38" => "6656",
            "berlin52" => "7542",
            "st70" => "675",
            "eil76" => "538",
            "pr76" => "108159",
            "kroa100" => "21282",
            "krob100" => "22141",
            "eil101" => "629",
            "lin105" => "14379",
            "ch130" => "6110",
            "ch150" => "6528",
            "tsp225" => "3916",
            "a280" => "2579",
            "pcb442" => "50778",
            "att532" => "27686",
            "ali535" => "202339",
            "pa561" => "2763",
            "rat783" => "8806",
            "pr1002" => "259045",
            "d1291" => "50801",
            "d1655" => "62128",
            "fl1577" => "22249",
            "rl1889" => "316536",
            "pr2392" => "378032",
            "pcb3038" => "137694",
            "fl3795" => "28772",
            "fnl4461" => "182566",
            "rl5915" => "565530",
            "rl5934" => "556045",
            "rl11849" => "923288",
            "fi10639" => "520527",
            "usa13509" => "19982859",
            "brd14051" => "469385",
            "d15112" => "1573084",
            "d18512" => "645238",
            _ => ""
        };
    }

    private double? GetOptimum()
    {
        var text = TxtOptimalInput.Text.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out double val) && val > 0)
            return val;
        return null;
    }

    private void UpdateGap(double bestLength)
    {
        var optimum = GetOptimum();
        if (optimum.HasValue && optimum.Value > 0)
        {
            double gap = (bestLength / optimum.Value - 1) * 100;
            TxtGap.Text = $"Optimum: {optimum.Value:F0}  |  Gap: {gap:F2}%";
        }
        else
        {
            TxtGap.Text = "Optimum: nieznane";
        }
    }

    private void UpdateElapsed()
    {
        var elapsed = DateTime.UtcNow - _startTime;
        TxtElapsed.Text = $"Czas: {elapsed.TotalSeconds:F0}s";
    }

    private void UpdateWorkerProgress(string workerId, int iteration, int totalIterations, double bestLength)
    {
        Dispatcher.Invoke(() =>
        {
            var item = null as WorkerProgressItem;
            foreach (var p in _workerProgress)
            {
                if (p.WorkerId == workerId) { item = p; break; }
            }

            if (item == null)
            {
                item = new WorkerProgressItem { WorkerId = workerId };
                _workerProgress.Add(item);
            }

            int percent = totalIterations > 0
                ? (int)((iteration + 1) * 100.0 / totalIterations)
                : 0;

            item.ProgressPercent = Math.Min(100, percent);
            item.StatusText = $"iter {iteration + 1}/{totalIterations}  best={bestLength:F0}";
        });
    }

    // ═══════════════════════════════════════════════════════════════
    // Metryki wydajności — aktualizacja w locie
    // ═══════════════════════════════════════════════════════════════

    private void HandleTaskMetric(TaskMetric m)
    {
        Dispatcher.Invoke(() =>
        {
            if (_coordinator == null) return;
            var all = _coordinator.Logger.Snapshot().Where(x => !x.Failed).ToList();
            if (all.Count == 0) return;

            TxtMetricTasks.Text = _coordinator.Logger.Count.ToString();
            TxtMetricTotal.Text = $"{all.Average(x => x.TotalTimeMs):F1} ms";
            TxtMetricCompute.Text = $"{all.Average(x => x.ComputationTimeMs):F1} ms";
            TxtMetricComm.Text = $"{all.Average(x => x.CommunicationTimeMs):F1} ms";

            BtnExportMetrics.IsEnabled = true;
        });
    }

    // ═══════════════════════════════════════════════════════════════
    // Eksport CSV
    // ═══════════════════════════════════════════════════════════════

    private void BtnExportMetrics_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator == null || _coordinator.Logger.Count == 0)
        {
            MessageBox.Show("Brak danych do eksportu.");
            return;
        }

        var dlg = new SaveFileDialog
        {
            Filter = "CSV prefix (utworzy _details.csv i _summary.csv)|*.csv",
            FileName = $"tsp_test_{_instance?.Name ?? "run"}_{_coordinator.Logger.SessionId}.csv",
            Title = "Wybierz bazę nazwy plików CSV"
        };

        if (dlg.ShowDialog() == true)
        {
            try
            {
                // Chcemy prefix bez rozszerzenia .csv
                var path = dlg.FileName;
                if (path.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
                    path = path.Substring(0, path.Length - 4);

                _coordinator.Logger.Export(path);
                Log($"Wyeksportowano metryki: {path}_details.csv  +  {path}_summary.csv");
                MessageBox.Show(
                    $"Zapisano:\n\n{path}_details.csv\n{path}_summary.csv\n\n" +
                    $"Łącznie zadań: {_coordinator.Logger.Count}",
                    "Eksport metryk", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Błąd eksportu: {ex.Message}");
            }
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // Start / Stop
    // ═══════════════════════════════════════════════════════════════

    private void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null)
        {
            MessageBox.Show("Najpierw wczytaj plik .tsp");
            return;
        }

        bool useLocal = ChkLocalWorker.IsChecked == true;
        int enabledWorkers = App.Workers.EnabledCount;

        if (enabledWorkers == 0 && !useLocal)
        {
            MessageBox.Show("Brak aktywnych Workerów i lokalny worker wyłączony!");
            return;
        }

        int maxNoImprove = int.Parse(TxtMaxNoImprove.Text);
        double timeoutMin = double.Parse(TxtTimeout.Text, CultureInfo.InvariantCulture);

        // Wyczyść postęp i metryki z poprzedniego uruchomienia
        _workerProgress.Clear();
        TxtMetricTasks.Text = "0";
        TxtMetricTotal.Text = "— ms";
        TxtMetricCompute.Text = "— ms";
        TxtMetricComm.Text = "— ms";
        BtnExportMetrics.IsEnabled = false;

        _coordinator = new TaskCoordinator(App.Workers, _instance)
        {
            TotalAntsPerRound = int.Parse(TxtAnts.Text),
            TotalRounds = int.Parse(TxtRounds.Text),
            IterationsPerWorker = int.Parse(TxtIterations.Text),
            Beta = double.Parse(TxtBeta.Text, CultureInfo.InvariantCulture),
            Q0 = double.Parse(TxtQ0.Text, CultureInfo.InvariantCulture),
            Rho = double.Parse(TxtRho.Text, CultureInfo.InvariantCulture),
            Xi = double.Parse(TxtXi.Text, CultureInfo.InvariantCulture),
            CandidateListSize = int.Parse(TxtCandidates.Text),
            MaxRoundsNoImprovement = maxNoImprove,
            MaxTime = timeoutMin > 0 ? TimeSpan.FromMinutes(timeoutMin) : TimeSpan.Zero,
            UseLocalWorker = useLocal,
            Logger = new PerformanceLogger
            {
                GranularityPreset = GetSelectedGranularity()
            }
        };

        MasterGrpcService.Coordinator = _coordinator;

        _coordinator.OnLog += msg => Dispatcher.Invoke(() => Log(msg));
        _coordinator.OnRoundComplete += (round, best, workers) =>
            Dispatcher.Invoke(() =>
            {
                TxtBestLength.Text = $"Najlepsza trasa: {best:F2}";
                UpdateGap(best);
                UpdateElapsed();
            });
        _coordinator.OnNewBestFound += (path, length) =>
            Dispatcher.Invoke(() => DrawTour(path));
        _coordinator.OnStopped += reason =>
            Dispatcher.Invoke(() => TxtStopReason.Text = reason);

        _coordinator.OnWorkerProgress += UpdateWorkerProgress;
        _coordinator.OnTaskMetric += HandleTaskMetric;

        BtnStart.IsEnabled = false;
        BtnStop.IsEnabled = true;
        BtnSaveTour.IsEnabled = false;
        TxtStopReason.Text = "";
        _startTime = DateTime.UtcNow;

        _cts = new CancellationTokenSource();

        _ = Task.Run(async () =>
        {
            try
            {
                await _coordinator.RunAsync(_cts.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() => Log($"BŁĄD: {ex.Message}"));
            }
            finally
            {
                Dispatcher.Invoke(() =>
                {
                    BtnStart.IsEnabled = true;
                    BtnStop.IsEnabled = false;
                    BtnSaveTour.IsEnabled = _coordinator.GlobalBestPath.Length > 0;
                    BtnExportMetrics.IsEnabled = _coordinator.Logger.Count > 0;
                    UpdateElapsed();
                });
            }
        });
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Log("Zatrzymywanie...");
    }

    private void BtnSaveTour_Click(object sender, RoutedEventArgs e)
    {
        if (_coordinator == null || _coordinator.GlobalBestPath.Length == 0) return;

        var dlg = new SaveFileDialog
        {
            Filter = "Tour file (*.tour)|*.tour|Text file (*.txt)|*.txt",
            FileName = $"{_instance?.Name ?? "tour"}_best.tour"
        };

        if (dlg.ShowDialog() == true)
        {
            using var sw = new StreamWriter(dlg.FileName);
            sw.WriteLine($"NAME : {_instance?.Name ?? "unknown"}");
            sw.WriteLine($"COMMENT : Length = {_coordinator.GlobalBestLength:F2}");
            sw.WriteLine("TYPE : TOUR");
            sw.WriteLine($"DIMENSION : {_coordinator.GlobalBestPath.Length}");
            sw.WriteLine("TOUR_SECTION");
            foreach (var city in _coordinator.GlobalBestPath)
                sw.WriteLine(city + 1);
            sw.WriteLine("-1");
            sw.WriteLine("EOF");

            Log($"Trasa zapisana: {dlg.FileName}");
        }
    }

    // ═══════════════════════════════════════════════════════════════
    // Wizualizacja
    // ═══════════════════════════════════════════════════════════════

    private void DrawCities()
    {
        if (_instance == null) return;
        TourCanvas.Children.Clear();

        double cw = TourCanvas.ActualWidth > 0 ? TourCanvas.ActualWidth : 750;
        double ch = TourCanvas.ActualHeight > 0 ? TourCanvas.ActualHeight : 450;
        double margin = 20;

        double minX = _instance.X.Min(), maxX = _instance.X.Max();
        double minY = _instance.Y.Min(), maxY = _instance.Y.Max();
        double scaleX = (cw - 2 * margin) / (maxX - minX);
        double scaleY = (ch - 2 * margin) / (maxY - minY);
        double scale = Math.Min(scaleX, scaleY);

        for (int i = 0; i < _instance.CityCount; i++)
        {
            double px = margin + (_instance.X[i] - minX) * scale;
            double py = ch - margin - (_instance.Y[i] - minY) * scale;

            var dot = new Ellipse
            {
                Width = 2, Height = 2,
                Fill = new SolidColorBrush(Color.FromArgb(180, 100, 200, 255))
            };
            Canvas.SetLeft(dot, px - 1);
            Canvas.SetTop(dot, py - 1);
            TourCanvas.Children.Add(dot);
        }
    }

    private void DrawTour(int[] tour)
    {
        if (_instance == null || tour.Length == 0) return;

        DrawCities();

        double cw = TourCanvas.ActualWidth > 0 ? TourCanvas.ActualWidth : 750;
        double ch = TourCanvas.ActualHeight > 0 ? TourCanvas.ActualHeight : 450;
        double margin = 20;

        double minX = _instance.X.Min(), maxX = _instance.X.Max();
        double minY = _instance.Y.Min(), maxY = _instance.Y.Max();
        double scaleX = (cw - 2 * margin) / (maxX - minX);
        double scaleY = (ch - 2 * margin) / (maxY - minY);
        double scale = Math.Min(scaleX, scaleY);

        var polyline = new Polyline
        {
            Stroke = new SolidColorBrush(Color.FromArgb(200, 0, 255, 100)),
            StrokeThickness = 0.5
        };

        for (int i = 0; i <= tour.Length; i++)
        {
            int idx = tour[i % tour.Length];
            double px = margin + (_instance.X[idx] - minX) * scale;
            double py = ch - margin - (_instance.Y[idx] - minY) * scale;
            polyline.Points.Add(new System.Windows.Point(px, py));
        }

        TourCanvas.Children.Add(polyline);
    }

    // ═══════════════════════════════════════════════════════════════
    // Lista Workerów — odświeżanie
    // ═══════════════════════════════════════════════════════════════

    private void RefreshWorkerList()
    {
        var workers = App.Workers.GetAll();
        int totalCores = App.Workers.TotalCpuCores;
        int enabledCores = App.Workers.EnabledCpuCores;
        int enabledCount = App.Workers.EnabledCount;

        TxtWorkerCount.Text =
            $"Połączonych: {workers.Count} (aktywnych: {enabledCount})  " +
            $"rdzenie: {enabledCores}/{totalCores}";

        // Aktualizuj listę checkboxów: zachowaj istniejące, dodaj nowe, usuń zniknięte.
        var currentIds = _workerChecks.Select(x => x.WorkerId).ToHashSet();
        var newIds = workers.Select(x => x.WorkerId).ToHashSet();

        // Usuń zniknięte
        for (int i = _workerChecks.Count - 1; i >= 0; i--)
        {
            if (!newIds.Contains(_workerChecks[i].WorkerId))
                _workerChecks.RemoveAt(i);
        }

        // Dodaj nowe
        foreach (var w in workers)
        {
            if (!currentIds.Contains(w.WorkerId))
                _workerChecks.Add(new WorkerCheckItem(App.Workers, w));
        }
    }

    private void Log(string msg)
    {
        LstLog.Items.Add($"[{DateTime.Now:HH:mm:ss}] {msg}");
        if (LstLog.Items.Count > 500)
            LstLog.Items.RemoveAt(0);
        LstLog.ScrollIntoView(LstLog.Items[^1]);
    }
}