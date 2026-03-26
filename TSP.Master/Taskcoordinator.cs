using Grpc.Net.Client;
using TSP.Shared;

namespace TSP.Master;

/// <summary>
/// Koordynator rozproszonego ACS.
/// Każda runda:
///   1. Dzieli mrówki równomiernie na dostępnych Workerów
///   2. Wysyła TaskRequest do każdego Workera
///   3. Czeka na wyniki (TaskResult) od wszystkich
///   4. Wybiera globalnie najlepszą trasę
///   5. Raportuje postęp do UI
/// </summary>
public class TaskCoordinator
{
    private readonly WorkerManager _workers;
    private readonly TspInstance _instance;
    private readonly object _resultLock = new();

    // Parametry
    public int TotalAntsPerRound { get; set; } = 10;
    public int TotalRounds { get; set; } = 100;
    public double Beta { get; set; } = 2.0;
    public double Q0 { get; set; } = 0.9;
    public double Rho { get; set; } = 0.1;
    public double Xi { get; set; } = 0.1;
    public int CandidateListSize { get; set; } = 20;
    public int IterationsPerWorker { get; set; } = 20;

    // Stan
    private int[] _globalBestPath = [];
    private double _globalBestLength = double.MaxValue;
    private int _resultsReceived;
    private int _resultsExpected;
    private TaskCompletionSource<bool>? _roundComplete;

    // Eventy do UI
    public event Action<int, double, int>? OnRoundComplete;  // round, bestLength, workerCount
    public event Action<string>? OnLog;
    public event Action<int[], double>? OnNewBestFound;       // path, length

    public TaskCoordinator(WorkerManager workers, TspInstance instance)
    {
        _workers = workers;
        _instance = instance;
    }

    public double GlobalBestLength => _globalBestLength;
    public int[] GlobalBestPath => _globalBestPath;

    /// <summary>
    /// Wywoływane przez MasterGrpcService gdy Worker odeśle wynik.
    /// </summary>
    public void ReceiveResult(TaskResult result)
    {
        lock (_resultLock)
        {
            Log($"Wynik od {result.WorkerId}: {result.BestLength:F2}");

            if (result.BestLength < _globalBestLength)
            {
                _globalBestLength = result.BestLength;
                _globalBestPath = result.BestPath.ToArray();
                OnNewBestFound?.Invoke(_globalBestPath, _globalBestLength);
                Log($"★ Nowy global best: {_globalBestLength:F2}");
            }

            _resultsReceived++;
            if (_resultsReceived >= _resultsExpected)
            {
                _roundComplete?.TrySetResult(true);
            }
        }
    }

    /// <summary>
    /// Uruchamia pętlę rozproszonego ACS.
    /// </summary>
    public async Task RunAsync(CancellationToken ct)
    {
        Log($"Start: {_instance.Name}, {_instance.CityCount} miast, " +
            $"{TotalAntsPerRound} mrówek/rundę, {TotalRounds} rund");

        for (int round = 0; round < TotalRounds; round++)
        {
            if (ct.IsCancellationRequested) break;

            var workers = _workers.GetAll();
            if (workers.Count == 0)
            {
                Log("Brak Workerów — czekam 5 s...");
                await Task.Delay(5000, ct);
                continue;
            }

            // Podziel mrówki na Workerów
            int antsPerWorker = Math.Max(1, TotalAntsPerRound / workers.Count);

            _resultsReceived = 0;
            _resultsExpected = workers.Count;
            _roundComplete = new TaskCompletionSource<bool>();

            var taskId = $"round-{round}";

            // Wyślij zadanie do każdego Workera
            foreach (var worker in workers)
            {
                _ = SendTaskToWorker(worker, new TaskRequest
                {
                    TaskId = $"{taskId}-{worker.WorkerId}",
                    AntCount = antsPerWorker,
                    Iterations = IterationsPerWorker,
                    CityCount = _instance.CityCount,
                    Beta = Beta,
                    Q0 = Q0,
                    Rho = Rho,
                    Xi = Xi,
                    CandidateListSize = CandidateListSize,
                    CitiesX = { _instance.X },
                    CitiesY = { _instance.Y }
                });
            }

            // Czekaj na wyniki z timeoutem
            var timeout = Task.Delay(TimeSpan.FromMinutes(30), ct);
            var completed = await Task.WhenAny(_roundComplete.Task, timeout);

            if (completed == timeout)
            {
                Log($"Runda {round}: timeout — otrzymano {_resultsReceived}/{_resultsExpected} wyników");
            }

            OnRoundComplete?.Invoke(round, _globalBestLength, workers.Count);
            Log($"Runda {round}/{TotalRounds}: best={_globalBestLength:F2} workerów={workers.Count}");
        }

        Log($"Zakończono! Najlepsza trasa: {_globalBestLength:F2}");
    }

    private async Task SendTaskToWorker(WorkerInfo worker, TaskRequest task)
    {
        try
        {
            var url = $"http://{worker.Address}:{worker.Port}";
            using var channel = GrpcChannel.ForAddress(url, new GrpcChannelOptions
            {
                MaxReceiveMessageSize = 64 * 1024 * 1024,
                MaxSendMessageSize = 64 * 1024 * 1024
            });
            var client = new TspWorker.TspWorkerClient(channel);
            var ack = await client.AssignTaskAsync(task);
            Log($"Zadanie wysłane do {worker.WorkerId}: {ack.Message}");
        }
        catch (Exception ex)
        {
            Log($"Błąd wysyłania do {worker.WorkerId}: {ex.Message}");
            lock (_resultLock)
            {
                // Zmniejsz oczekiwanie, żeby runda się nie zablokowała
                _resultsExpected--;
                if (_resultsReceived >= _resultsExpected)
                    _roundComplete?.TrySetResult(true);
            }
        }
    }

    private void Log(string msg)
    {
        var text = $"[Coordinator] {msg}";
        Console.WriteLine(text);
        OnLog?.Invoke(text);
    }
}