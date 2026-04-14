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

public partial class MainWindow : Window
{
    private TspInstance? _instance;
    private TaskCoordinator? _coordinator;
    private CancellationTokenSource? _cts;
    private DateTime _startTime;

    /// <summary>Kolekcja postępu per Worker — bindowana do UI.</summary>
    private readonly ObservableCollection<WorkerProgressItem> _workerProgress = new();

    public MainWindow()
    {
        InitializeComponent();

        WorkerProgressPanel.ItemsSource = _workerProgress;

        App.Workers.WorkerListChanged += () => Dispatcher.Invoke(RefreshWorkerList);
        RefreshWorkerList();
    }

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

    /// <summary>
    /// Aktualizuje pasek postępu dla danego Workera.
    /// Wywoływane z dowolnego wątku — dispatchuje do UI.
    /// </summary>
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

    private void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null)
        {
            MessageBox.Show("Najpierw wczytaj plik .tsp");
            return;
        }

        bool useLocal = ChkLocalWorker.IsChecked == true;

        if (App.Workers.Count == 0 && !useLocal)
        {
            MessageBox.Show("Brak połączonych Workerów i lokalny worker wyłączony!");
            return;
        }

        int maxNoImprove = int.Parse(TxtMaxNoImprove.Text);
        double timeoutMin = double.Parse(TxtTimeout.Text, CultureInfo.InvariantCulture);

        // Wyczyść postęp z poprzedniego uruchomienia
        _workerProgress.Clear();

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
            UseLocalWorker = useLocal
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

        // Podpięcie raportowania postępu per Worker
        _coordinator.OnWorkerProgress += UpdateWorkerProgress;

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

    private void RefreshWorkerList()
    {
        var workers = App.Workers.GetAll();
        int totalCores = App.Workers.TotalCpuCores;
        TxtWorkerCount.Text = $"Połączonych: {workers.Count}  (rdzenie: {totalCores})";
        LstWorkers.Items.Clear();
        foreach (var w in workers)
            LstWorkers.Items.Add($"{w.WorkerId} @ {w.Address}:{w.Port}  [{w.CpuCores} CPU]");
    }

    private void Log(string msg)
    {
        LstLog.Items.Add($"[{DateTime.Now:HH:mm:ss}] {msg}");
        if (LstLog.Items.Count > 500)
            LstLog.Items.RemoveAt(0);
        LstLog.ScrollIntoView(LstLog.Items[^1]);
    }
}