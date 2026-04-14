using Grpc.Net.Client;
using TSP.Shared;

namespace TSP.Master;

/// <summary>
/// Koordynator rozproszonego ACS — model asynchroniczny.
///
/// Master przechowuje globalnie najlepszą trasę. Każdy Worker pracuje niezależnie:
///   1. Dostaje zadanie + aktualny global best
///   2. Liczy (Parallel.For na wszystkich rdzeniach CPU)
///   3. Wysyła wynik do Mastera
///   4. Master aktualizuje global best i natychmiast wysyła Workerowi nowe zadanie
///
/// Nie ma "rund" w tradycyjnym sensie — zamiast tego liczymy ile wyników
/// (submissions) otrzymaliśmy łącznie. Każdy Worker pracuje we własnym tempie,
/// nie czeka na żadnego innego Workera. Jeśli Worker padnie — reszta pracuje dalej.
/// </summary>
public class TaskCoordinator
{
    private readonly WorkerManager _workers;
    private readonly TspInstance _instance;
    private readonly LocalWorker _localWorker = new();
    private readonly object _bestLock = new();

    // Parametry algorytmu
    public int TotalAntsPerRound { get; set; } = 10;
    public int TotalRounds { get; set; } = 100;
    public double Beta { get; set; } = 2.0;
    public double Q0 { get; set; } = 0.9;
    public double Rho { get; set; } = 0.1;
    public double Xi { get; set; } = 0.1;
    public int CandidateListSize { get; set; } = 20;
    public int IterationsPerWorker { get; set; } = 20;

    /// <summary>Czy komputer Mastera też liczy (domyślnie true).</summary>
    public bool UseLocalWorker { get; set; } = true;

    // Warunki stopu
    public int MaxRoundsNoImprovement { get; set; } = 0;
    public TimeSpan MaxTime { get; set; } = TimeSpan.Zero;

    // Stan globalny
    private int[] _globalBestPath = [];
    private double _globalBestLength = double.MaxValue;
    private int _totalSubmissions;      // ile wyników łącznie otrzymaliśmy
    private int _submissionsNoImprove;  // ile wyników bez poprawy
    private CancellationTokenSource? _cts;

    // Eventy do UI
    public event Action<int, double, int>? OnRoundComplete;  // (submission#, best, activeWorkers)
    public event Action<string>? OnLog;
    public event Action<int[], double>? OnNewBestFound;
    public event Action<string>? OnStopped;

    /// <summary>
    /// Event raportowania postępu per Worker.
    /// Parametry: (workerId, iteration, totalIterations, bestLength).
    /// </summary>
    public event Action<string, int, int, double>? OnWorkerProgress;

    public TaskCoordinator(WorkerManager workers, TspInstance instance)
    {
        _workers = workers;
        _instance = instance;

        // Podpięcie raportowania postępu z LocalWorkera
        _localWorker.OnProgress = (workerId, taskId, iter, best) =>
        {
            OnWorkerProgress?.Invoke(workerId, iter, IterationsPerWorker, best);
        };
    }

    public double GlobalBestLength => _globalBestLength;
    public int[] GlobalBestPath => _globalBestPath;

    /// <summary>
    /// Odbiera raport postępu od zdalnego Workera (przez gRPC ReportProgress).
    /// </summary>
    public void ReceiveProgress(string workerId, string taskId, int iteration, double bestLength)
    {
        OnWorkerProgress?.Invoke(workerId, iteration, IterationsPerWorker, bestLength);
    }

    /// <summary>
    /// Odbiera wynik od Workera (zdalnego lub lokalnego).
    /// Aktualizuje global best i natychmiast wysyła nowe zadanie do tego Workera.
    /// </summary>
    public void ReceiveResult(TaskResult result)
    {
        bool improved = false;
        int submissionNumber;

        lock (_bestLock)
        {
            _totalSubmissions++;
            submissionNumber = _totalSubmissions;

            if (result.BestLength < _globalBestLength)
            {
                _globalBestLength = result.BestLength;
                _globalBestPath = result.BestPath.ToArray();
                improved = true;
                _submissionsNoImprove = 0;
            }
            else
            {
                _submissionsNoImprove++;
            }
        }

        Log($"Wynik #{submissionNumber} od {result.WorkerId}: {result.BestLength:F2} " +
            $"(wątki: {result.ThreadsUsed})" +
            (improved ? " ★ NOWY BEST" : ""));

        if (improved)
        {
            OnNewBestFound?.Invoke(_globalBestPath, _globalBestLength);
        }

        OnRoundComplete?.Invoke(submissionNumber, _globalBestLength, _workers.Count + (UseLocalWorker ? 1 : 0));

        // Sprawdź warunki stopu
        if (CheckStopConditions(submissionNumber))
            return;

        // ═══════════════════════════════════════════════════════
        // Natychmiast wyślij nowe zadanie do tego Workera
        // ═══════════════════════════════════════════════════════
        if (_cts != null && !_cts.IsCancellationRequested)
        {
            var worker = FindWorker(result.WorkerId);
            if (worker != null)
            {
                _ = DispatchToRemoteWorker(worker, submissionNumber);
            }
            // LocalWorker jest obsługiwany osobno w pętli LocalWorkerLoop
        }
    }

    private WorkerInfo? FindWorker(string workerId)
    {
        return _workers.GetAll().FirstOrDefault(w => w.WorkerId == workerId);
    }

    private bool CheckStopConditions(int submissionNumber)
    {
        if (_cts == null || _cts.IsCancellationRequested) return true;

        // Early stop — po N wynikach bez poprawy
        if (MaxRoundsNoImprovement > 0 && _submissionsNoImprove >= MaxRoundsNoImprovement)
        {
            var reason = $"Brak poprawy od {MaxRoundsNoImprovement} wyników — zatrzymuję.";
            Log(reason);
            OnStopped?.Invoke(reason);
            _cts?.Cancel();
            return true;
        }

        // Limit łącznych wyników
        if (submissionNumber >= TotalRounds)
        {
            var reason = $"Osiągnięto limit {TotalRounds} wyników — zatrzymuję.";
            Log(reason);
            OnStopped?.Invoke(reason);
            _cts?.Cancel();
            return true;
        }

        return false;
    }

    public async Task RunAsync(CancellationToken ct)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _totalSubmissions = 0;
        _submissionsNoImprove = 0;
        _globalBestLength = double.MaxValue;
        _globalBestPath = [];

        var remoteWorkers = _workers.GetAll();
        int totalWorkers = remoteWorkers.Count + (UseLocalWorker ? 1 : 0);
        int totalCores = _workers.TotalCpuCores + (UseLocalWorker ? Environment.ProcessorCount : 0);

        Log($"Start (model asynchroniczny): {_instance.Name}, {_instance.CityCount} miast");
        Log($"Workerzy: {remoteWorkers.Count} zdalnych + {(UseLocalWorker ? "1 lokalny" : "0 lokalnych")} = {totalWorkers}");
        Log($"Łączna liczba rdzeni CPU: {totalCores}");
        Log($"Każdy Worker: {TotalAntsPerRound} mrówek, {IterationsPerWorker} iteracji per zadanie");
        Log($"Limit wyników: {TotalRounds}");

        if (MaxRoundsNoImprovement > 0)
            Log($"Early stop: po {MaxRoundsNoImprovement} wynikach bez poprawy");
        if (MaxTime > TimeSpan.Zero)
            Log($"Timeout: {MaxTime.TotalMinutes:F1} min");

        // ═══════════════════════════════════════════════════
        // Timeout w osobnym tasku
        // ═══════════════════════════════════════════════════
        if (MaxTime > TimeSpan.Zero)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(MaxTime, _cts.Token);
                    if (!_cts.IsCancellationRequested)
                    {
                        var reason = $"Timeout ({MaxTime.TotalMinutes:F1} min) — zatrzymuję.";
                        Log(reason);
                        OnStopped?.Invoke(reason);
                        _cts.Cancel();
                    }
                }
                catch (OperationCanceledException) { }
            });
        }

        // ═══════════════════════════════════════════════════
        // Wyślij pierwsze zadanie do każdego zdalnego Workera
        // Każdy Worker po zakończeniu dostanie nowe zadanie
        // automatycznie (w ReceiveResult)
        // ═══════════════════════════════════════════════════
        foreach (var worker in remoteWorkers)
        {
            _ = DispatchToRemoteWorker(worker, 0);
        }

        // ═══════════════════════════════════════════════════
        // LocalWorker pracuje w pętli — niezależnie od zdalnych
        // ═══════════════════════════════════════════════════
        if (UseLocalWorker)
        {
            _ = Task.Run(() => LocalWorkerLoop(_cts.Token));
        }

        // ═══════════════════════════════════════════════════
        // Czekaj na anulowanie (Stop, timeout, early stop)
        // ═══════════════════════════════════════════════════
        try
        {
            await Task.Delay(Timeout.Infinite, _cts.Token);
        }
        catch (OperationCanceledException) { }

        Log($"Zakończono! Najlepsza trasa: {_globalBestLength:F2}  Łączne wyniki: {_totalSubmissions}");
    }

    /// <summary>
    /// Pętla LocalWorkera — liczy w kółko aż do anulowania.
    /// Po każdym wyniku automatycznie zaczyna następne zadanie.
    /// </summary>
    private void LocalWorkerLoop(CancellationToken ct)
    {
        int taskNumber = 0;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                taskNumber++;
                var request = MakeRequest($"local-{taskNumber}");

                // Wstrzyknij global best do LocalWorkera jeśli mamy
                // (LocalWorker tworzy nowy solver za każdym razem,
                //  ale global best jest przekazywany przez callback OnProgress)

                var result = _localWorker.Execute(request);
                ReceiveResult(result);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Log($"Błąd LocalWorker: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Wysyła zadanie do zdalnego Workera: najpierw SyncBest (jeśli mamy best),
    /// potem AssignTask. Fire-and-forget — nie czekamy na wynik.
    /// </summary>
    private async Task DispatchToRemoteWorker(WorkerInfo worker, int taskNumber)
    {
        if (_cts == null || _cts.IsCancellationRequested) return;

        try
        {
            var url = $"http://{worker.Address}:{worker.Port}";
            using var channel = GrpcChannel.ForAddress(url, new GrpcChannelOptions
            {
                MaxReceiveMessageSize = 64 * 1024 * 1024,
                MaxSendMessageSize = 64 * 1024 * 1024
            });
            var client = new TspWorker.TspWorkerClient(channel);

            // SyncBest — wyślij globalnie najlepszą trasę
            int[] bestPath;
            double bestLength;
            lock (_bestLock)
            {
                bestPath = _globalBestPath;
                bestLength = _globalBestLength;
            }

            if (bestPath.Length > 0)
            {
                var syncReq = new SyncBestRequest { BestLength = bestLength };
                syncReq.BestPath.AddRange(bestPath);

                try
                {
                    await client.SyncBestAsync(syncReq);
                }
                catch (Exception ex)
                {
                    Log($"SyncBest do {worker.WorkerId} nie powiódł się: {ex.Message}");
                }
            }

            // AssignTask
            var task = MakeRequest($"task-{worker.WorkerId}-{taskNumber}");
            var ack = await client.AssignTaskAsync(task);
            Log($"Zadanie wysłane do {worker.WorkerId}: {ack.Message}");
        }
        catch (Exception ex)
        {
            Log($"Błąd wysyłania do {worker.WorkerId}: {ex.Message}");
            // Worker nie odpowiada — nie blokujemy niczego.
            // Worker może się ponownie zarejestrować i dostanie zadanie przy kolejnym ReceiveResult.
        }
    }

    private TaskRequest MakeRequest(string taskId) => new()
    {
        TaskId = taskId,
        AntCount = TotalAntsPerRound,
        Iterations = IterationsPerWorker,
        CityCount = _instance.CityCount,
        Beta = Beta,
        Q0 = Q0,
        Rho = Rho,
        Xi = Xi,
        CandidateListSize = CandidateListSize,
        ThreadCount = 0, // 0 = auto
        CitiesX = { _instance.X },
        CitiesY = { _instance.Y }
    };

    private void Log(string msg)
    {
        var text = $"[Coordinator] {msg}";
        Console.WriteLine(text);
        OnLog?.Invoke(text);
    }
}