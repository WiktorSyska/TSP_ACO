using Grpc.Net.Client;
using TSP.Shared;

namespace TSP.Master;

/// <summary>
/// Koordynator rozproszonego ACS.
/// Każda runda rozsyła zadania do:
///   - zdalnych Workerów (gRPC)
///   - wbudowanego LocalWorker (in-process, komputer Mastera)
/// </summary>
public class TaskCoordinator
{
    private readonly WorkerManager _workers;
    private readonly TspInstance _instance;
    private readonly LocalWorker _localWorker = new();
    private readonly object _resultLock = new();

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

    // Stan
    private int[] _globalBestPath = [];
    private double _globalBestLength = double.MaxValue;
    private int _resultsReceived;
    private int _resultsExpected;
    private TaskCompletionSource<bool>? _roundComplete;

    // Eventy do UI
    public event Action<int, double, int>? OnRoundComplete;
    public event Action<string>? OnLog;
    public event Action<int[], double>? OnNewBestFound;
    public event Action<string>? OnStopped;

    public TaskCoordinator(WorkerManager workers, TspInstance instance)
    {
        _workers = workers;
        _instance = instance;
    }

    public double GlobalBestLength => _globalBestLength;
    public int[] GlobalBestPath => _globalBestPath;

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

    public async Task RunAsync(CancellationToken ct)
    {
        var remoteWorkers = _workers.GetAll();
        int totalWorkers = remoteWorkers.Count + (UseLocalWorker ? 1 : 0);

        Log($"Start: {_instance.Name}, {_instance.CityCount} miast, " +
            $"{TotalAntsPerRound} mrówek/rundę, {TotalRounds} rund");
        Log($"Workerzy: {remoteWorkers.Count} zdalnych + {(UseLocalWorker ? "1 lokalny" : "0 lokalnych")} = {totalWorkers}");

        if (MaxRoundsNoImprovement > 0)
            Log($"Early stop: po {MaxRoundsNoImprovement} rundach bez poprawy");
        if (MaxTime > TimeSpan.Zero)
            Log($"Timeout: {MaxTime.TotalMinutes:F1} min");

        var startTime = DateTime.UtcNow;
        int roundsWithoutImprovement = 0;

        for (int round = 0; round < TotalRounds; round++)
        {
            if (ct.IsCancellationRequested) break;

            // Sprawdź timeout
            if (MaxTime > TimeSpan.Zero && (DateTime.UtcNow - startTime) >= MaxTime)
            {
                var reason = $"Timeout ({MaxTime.TotalMinutes:F1} min) — zatrzymuję po rundzie {round}.";
                Log(reason);
                OnStopped?.Invoke(reason);
                break;
            }

            remoteWorkers = _workers.GetAll();
            totalWorkers = remoteWorkers.Count + (UseLocalWorker ? 1 : 0);

            if (totalWorkers == 0)
            {
                Log("Brak Workerów — czekam 5 s...");
                await Task.Delay(5000, ct);
                continue;
            }

            int antsPerWorker = Math.Max(1, TotalAntsPerRound / totalWorkers);
            double bestBefore = _globalBestLength;

            _resultsReceived = 0;
            _resultsExpected = totalWorkers;
            _roundComplete = new TaskCompletionSource<bool>();

            var taskId = $"round-{round}";

            // Przygotuj bazowy request
            TaskRequest MakeRequest(string suffix) => new()
            {
                TaskId = $"{taskId}-{suffix}",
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
            };

            // Wyślij do zdalnych Workerów
            foreach (var worker in remoteWorkers)
            {
                _ = SendTaskToWorker(worker, MakeRequest(worker.WorkerId));
            }

            // Wyślij do lokalnego Workera (in-process)
            if (UseLocalWorker)
            {
                _ = Task.Run(() =>
                {
                    try
                    {
                        var result = _localWorker.Execute(MakeRequest(_localWorker.WorkerId));
                        ReceiveResult(result);
                    }
                    catch (Exception ex)
                    {
                        Log($"Błąd LocalWorker: {ex.Message}");
                        lock (_resultLock)
                        {
                            _resultsExpected--;
                            if (_resultsReceived >= _resultsExpected)
                                _roundComplete?.TrySetResult(true);
                        }
                    }
                }, ct);
            }

            // Czekaj na wyniki
            var timeout = Task.Delay(TimeSpan.FromMinutes(30), ct);
            var completed = await Task.WhenAny(_roundComplete.Task, timeout);

            if (completed == timeout)
            {
                Log($"Runda {round}: timeout — otrzymano {_resultsReceived}/{_resultsExpected} wyników");
            }

            bool improved = _globalBestLength < bestBefore;
            if (improved)
                roundsWithoutImprovement = 0;
            else
                roundsWithoutImprovement++;

            var elapsed = DateTime.UtcNow - startTime;
            OnRoundComplete?.Invoke(round, _globalBestLength, totalWorkers);
            Log($"Runda {round}/{TotalRounds}: best={_globalBestLength:F2}  " +
                $"bez poprawy={roundsWithoutImprovement}  " +
                $"czas={elapsed.TotalSeconds:F0}s  workerów={totalWorkers}");

            // Early stop
            if (MaxRoundsNoImprovement > 0 && roundsWithoutImprovement >= MaxRoundsNoImprovement)
            {
                var reason = $"Brak poprawy od {MaxRoundsNoImprovement} rund — zatrzymuję.";
                Log(reason);
                OnStopped?.Invoke(reason);
                break;
            }
        }

        var totalTime = DateTime.UtcNow - startTime;
        Log($"Zakończono! Najlepsza trasa: {_globalBestLength:F2}  Czas: {totalTime.TotalSeconds:F1}s");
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