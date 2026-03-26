using Microsoft.Win32;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace TSP.Master;

public partial class MainWindow : Window
{
    private TspInstance? _instance;
    private TaskCoordinator? _coordinator;
    private CancellationTokenSource? _cts;

    public MainWindow()
    {
        InitializeComponent();

        // Odświeżaj listę workerów
        App.Workers.WorkerListChanged += () => Dispatcher.Invoke(RefreshWorkerList);
        RefreshWorkerList();
    }

    // ── Load TSP File ──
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
            }
            catch (Exception ex)
            {
                MessageBox.Show($"Błąd ładowania: {ex.Message}");
            }
        }
    }

    // ── Start ACS ──
    private void BtnStart_Click(object sender, RoutedEventArgs e)
    {
        if (_instance == null)
        {
            MessageBox.Show("Najpierw wczytaj plik .tsp");
            return;
        }

        if (App.Workers.Count == 0)
        {
            MessageBox.Show("Brak połączonych Workerów!");
            return;
        }

        _coordinator = new TaskCoordinator(App.Workers, _instance)
        {
            TotalAntsPerRound = int.Parse(TxtAnts.Text),
            TotalRounds = int.Parse(TxtRounds.Text),
            IterationsPerWorker = int.Parse(TxtIterations.Text),
            Beta = double.Parse(TxtBeta.Text, CultureInfo.InvariantCulture),
            Q0 = double.Parse(TxtQ0.Text, CultureInfo.InvariantCulture),
            Rho = double.Parse(TxtRho.Text, CultureInfo.InvariantCulture),
            Xi = double.Parse(TxtXi.Text, CultureInfo.InvariantCulture),
            CandidateListSize = int.Parse(TxtCandidates.Text)
        };

        MasterGrpcService.Coordinator = _coordinator;

        _coordinator.OnLog += msg => Dispatcher.Invoke(() => Log(msg));
        _coordinator.OnRoundComplete += (round, best, workers) =>
            Dispatcher.Invoke(() =>
            {
                TxtBestLength.Text = $"Najlepsza trasa: {best:F2}";
                double gap = (best / 520527.0 - 1) * 100;
                TxtGap.Text = $"Gap: {gap:F2}%";
            });
        _coordinator.OnNewBestFound += (path, length) =>
            Dispatcher.Invoke(() => DrawTour(path));

        BtnStart.IsEnabled = false;
        BtnStop.IsEnabled = true;
        BtnSaveTour.IsEnabled = false;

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
                });
            }
        });
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _cts?.Cancel();
        Log("Zatrzymywanie...");
    }

    // ── Zapisz trasę ──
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
                sw.WriteLine(city + 1); // 1-indexed w TSPLIB
            sw.WriteLine("-1");
            sw.WriteLine("EOF");

            Log($"Trasa zapisana: {dlg.FileName}");
        }
    }

    // ── Wizualizacja ──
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

        // Rysuj miasta jako małe punkty
        for (int i = 0; i < _instance.CityCount; i++)
        {
            double px = margin + (_instance.X[i] - minX) * scale;
            double py = ch - margin - (_instance.Y[i] - minY) * scale; // odwróć Y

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

        DrawCities(); // Przerysuj miasta

        double cw = TourCanvas.ActualWidth > 0 ? TourCanvas.ActualWidth : 750;
        double ch = TourCanvas.ActualHeight > 0 ? TourCanvas.ActualHeight : 450;
        double margin = 20;

        double minX = _instance.X.Min(), maxX = _instance.X.Max();
        double minY = _instance.Y.Min(), maxY = _instance.Y.Max();
        double scaleX = (cw - 2 * margin) / (maxX - minX);
        double scaleY = (ch - 2 * margin) / (maxY - minY);
        double scale = Math.Min(scaleX, scaleY);

        // Rysuj trasę jako Polyline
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
        TxtWorkerCount.Text = $"Połączonych: {workers.Count}";
        LstWorkers.Items.Clear();
        foreach (var w in workers)
            LstWorkers.Items.Add($"{w.WorkerId} @ {w.Address}:{w.Port}");
    }

    private void Log(string msg)
    {
        LstLog.Items.Add($"[{DateTime.Now:HH:mm:ss}] {msg}");
        if (LstLog.Items.Count > 500)
            LstLog.Items.RemoveAt(0);
        LstLog.ScrollIntoView(LstLog.Items[^1]);
    }
}