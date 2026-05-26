using System.Collections.Concurrent;
using System.Diagnostics;
using Grpc.Net.Client;
using TSP.Shared;

namespace TSP.Master;


public class TaskCoordinator
{
    private readonly WorkerManager _workers;
    private readonly TspInstance _instance;
    private readonly LocalWorker _localWorker = new();
    private readonly object _resultLock = new();


    private readonly ConcurrentDictionary<string, PendingMeasurement> _pending = new();

    public int TotalAntsPerRound { get; set; } = 10;
    public int TotalRounds { get; set; } = 100;
    public double Beta { get; set; } = 2.0;
    public double Q0 { get; set; } = 0.9;
    public double Rho { get; set; } = 0.1;
    public double Xi { get; set; } = 0.1;
    public int CandidateListSize { get; set; } = 20;
    public int IterationsPerWorker { get; set; } = 20;


    public bool UseLocalWorker { get; set; } = true;


    public int MaxRoundsNoImprovement { get; set; } = 0;
    public TimeSpan MaxTime { get; set; } = TimeSpan.Zero;


    public PerformanceLogger Logger { get; set; } = new();

    // Stan
    private int[] _globalBestPath = [];
    private double _globalBestLength = double.MaxValue;
    private int _resultsReceived;
    private int _resultsExpected;
    private TaskCompletionSource<bool>? _roundComplete;
    private int _currentRound;

    public event Action<int, double, int>? OnRoundComplete;
    public event Action<string>? OnLog;
    public event Action<int[], double>? OnNewBestFound;
    public event Action<string>? OnStopped;


    public event Action<TaskMetric>? OnTaskMetric;

    public event Action<string, int, int, double>? OnWorkerProgress;

    public TaskCoordinator(WorkerManager workers, TspInstance instance)
    {
        _workers = workers;
        _instance = instance;

        _localWorker.OnProgress = (workerId, taskId, iter, best) =>
        {
            OnWorkerProgress?.Invoke(workerId, iter, IterationsPerWorker, best);
        };
    }

    public double GlobalBestLength => _globalBestLength;
    public int[] GlobalBestPath => _globalBestPath;


    public void ReceiveProgress(string workerId, string taskId, int iteration, double bestLength)
    {
        OnWorkerProgress?.Invoke(workerId, iteration, IterationsPerWorker, bestLength);
    }

    public void ReceiveResult(TaskResult result)
    {

        DateTime t4 = DateTime.UtcNow;
        long t4Ticks = Stopwatch.GetTimestamp();

        TaskMetric? metric = null;

        lock (_resultLock)
        {
            Log($"Wynik od {result.WorkerId}: {result.BestLength:F2} " +
                $"(wątki: {result.ThreadsUsed}, obliczenia: {result.ComputationTimeMs:F1} ms)");

            if (result.BestLength < _globalBestLength)
            {
                _globalBestLength = result.BestLength;
                _globalBestPath = result.BestPath.ToArray();
                OnNewBestFound?.Invoke(_globalBestPath, _globalBestLength);
                Log($"★ Nowy global best: {_globalBestLength:F2}");
            }

            if (_pending.TryRemove(result.TaskId, out var pending))
            {
                double totalMs = (t4Ticks - pending.T1Ticks) * 1000.0 / Stopwatch.Frequency;
                double computeMs = result.ComputationTimeMs;
                double commMs = totalMs - computeMs;

                if (commMs < 0) commMs = 0;

                metric = new TaskMetric
                {
                    RoundNumber = pending.RoundNumber,
                    TaskId = result.TaskId,
                    WorkerId = result.WorkerId,
                    IsLocalWorker = pending.IsLocal,
                    T1Utc = pending.T1Utc,
                    T4Utc = t4,
                    TotalTimeMs = totalMs,
                    ComputationTimeMs = computeMs,
                    CommunicationTimeMs = commMs,
                    BestLengthThisTask = result.BestLength,
                    AntCount = pending.AntCount,
                    Iterations = pending.Iterations,
                    CityCount = _instance.CityCount,
                    ThreadsUsed = result.ThreadsUsed,
                    PayloadBytesIn = result.PayloadBytesIn,
                    PayloadBytesOut = result.PayloadBytesOut
                };

                Logger.Add(metric);

                Log($"  ⏱ total={totalMs:F1} ms  compute={computeMs:F1} ms  comm={commMs:F1} ms  " +
                    $"({(totalMs > 0 ? 100.0 * commMs / totalMs : 0):F1}% komunikacji)");
            }

            _resultsReceived++;
            if (_resultsReceived >= _resultsExpected)
            {
                _roundComplete?.TrySetResult(true);
            }
        }

        if (metric != null)
            OnTaskMetric?.Invoke(metric);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var remoteWorkers = _workers.GetEnabled();
        int totalWorkers = remoteWorkers.Count + (UseLocalWorker ? 1 : 0);
        int totalCores = remoteWorkers.Sum(w => w.CpuCores) + (UseLocalWorker ? Environment.ProcessorCount : 0);

        Log($"Start: {_instance.Name}, {_instance.CityCount} miast, " +
            $"{TotalAntsPerRound} mrówek/rundę, {TotalRounds} rund");
        Log($"Workerzy (aktywni): {remoteWorkers.Count} zdalnych + {(UseLocalWorker ? "1 lokalny" : "0 lokalnych")} = {totalWorkers}");
        Log($"Łączna liczba rdzeni CPU: {totalCores}");

        if (MaxRoundsNoImprovement > 0)
            Log($"Early stop: po {MaxRoundsNoImprovement} rundach bez poprawy");
        if (MaxTime > TimeSpan.Zero)
            Log($"Timeout: {MaxTime.TotalMinutes:F1} min");

        Logger.SessionStartUtc = DateTime.UtcNow;
        Logger.InstanceName = _instance.Name;
        Logger.CityCount = _instance.CityCount;
        Logger.TotalAntsPerRound = TotalAntsPerRound;
        Logger.IterationsPerWorker = IterationsPerWorker;
        Logger.TotalRounds = TotalRounds;
        Logger.Beta = Beta;
        Logger.Q0 = Q0;
        Logger.Rho = Rho;
        Logger.Xi = Xi;
        Logger.CandidateListSize = CandidateListSize;
        Logger.UseLocalWorker = UseLocalWorker;

        var startTime = DateTime.UtcNow;
        int roundsWithoutImprovement = 0;

        for (int round = 0; round < TotalRounds; round++)
        {
            _currentRound = round;

            if (ct.IsCancellationRequested) break;

            if (MaxTime > TimeSpan.Zero && (DateTime.UtcNow - startTime) >= MaxTime)
            {
                var reason = $"Timeout ({MaxTime.TotalMinutes:F1} min) — zatrzymuję po rundzie {round}.";
                Log(reason);
                OnStopped?.Invoke(reason);
                break;
            }

            remoteWorkers = _workers.GetEnabled();
            totalWorkers = remoteWorkers.Count + (UseLocalWorker ? 1 : 0);

            if (totalWorkers == 0)
            {
                Log("Brak aktywnych Workerów — czekam 5 s...");
                await Task.Delay(5000, ct);
                continue;
            }

            int antsPerWorker = Math.Max(1, TotalAntsPerRound / totalWorkers);
            double bestBefore = _globalBestLength;

            _resultsReceived = 0;
            _resultsExpected = totalWorkers;
            _roundComplete = new TaskCompletionSource<bool>();

            var taskId = $"round-{round}";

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
                ThreadCount = 0, // 0 = auto
                CitiesX = { _instance.X },
                CitiesY = { _instance.Y }
            };


            if (round > 0 && _globalBestPath.Length > 0)
            {
                await SyncBestToAllWorkers(remoteWorkers);
            }

            foreach (var worker in remoteWorkers)
            {
                var req = MakeRequest(worker.WorkerId);
                RegisterPending(req.TaskId, round, antsPerWorker, IterationsPerWorker, isLocal: false);
                _ = SendTaskToWorker(worker, req);
            }

            if (UseLocalWorker)
            {
                var req = MakeRequest(_localWorker.WorkerId);
                RegisterPending(req.TaskId, round, antsPerWorker, IterationsPerWorker, isLocal: true);

                _ = Task.Run(() =>
                {
                    try
                    {
                        var result = _localWorker.Execute(req);
                        ReceiveResult(result);
                    }
                    catch (Exception ex)
                    {
                        Log($"Błąd LocalWorker: {ex.Message}");
                        RegisterFailure(req.TaskId, ex.Message);
                    }
                }, ct);
            }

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

            if (MaxRoundsNoImprovement > 0 && roundsWithoutImprovement >= MaxRoundsNoImprovement)
            {
                var reason = $"Brak poprawy od {MaxRoundsNoImprovement} rund — zatrzymuję.";
                Log(reason);
                OnStopped?.Invoke(reason);
                break;
            }
        }

        var totalTime = DateTime.UtcNow - startTime;
        Logger.SessionEndUtc = DateTime.UtcNow;
        Log($"Zakończono! Najlepsza trasa: {_globalBestLength:F2}  Czas: {totalTime.TotalSeconds:F1}s");
        Log($"Zebrano {Logger.Count} pomiarów wydajności — dostępne do eksportu CSV.");
    }
    
    private void RegisterPending(string taskId, int round, int antCount, int iterations, bool isLocal)
    {
        _pending[taskId] = new PendingMeasurement
        {
            T1Utc = DateTime.UtcNow,
            T1Ticks = Stopwatch.GetTimestamp(),
            RoundNumber = round,
            AntCount = antCount,
            Iterations = iterations,
            IsLocal = isLocal
        };
    }

    private void RegisterFailure(string taskId, string reason)
    {
        if (_pending.TryRemove(taskId, out var pending))
        {
            var now = DateTime.UtcNow;
            var totalMs = (Stopwatch.GetTimestamp() - pending.T1Ticks) * 1000.0 / Stopwatch.Frequency;
            var metric = new TaskMetric
            {
                RoundNumber = pending.RoundNumber,
                TaskId = taskId,
                WorkerId = "(unknown)",
                IsLocalWorker = pending.IsLocal,
                T1Utc = pending.T1Utc,
                T4Utc = now,
                TotalTimeMs = totalMs,
                AntCount = pending.AntCount,
                Iterations = pending.Iterations,
                CityCount = _instance.CityCount,
                Failed = true,
                FailureReason = reason
            };
            Logger.Add(metric);
            OnTaskMetric?.Invoke(metric);
        }

        lock (_resultLock)
        {
            _resultsExpected--;
            if (_resultsReceived >= _resultsExpected)
                _roundComplete?.TrySetResult(true);
        }
    }


    private async Task SyncBestToAllWorkers(List<WorkerInfo> workers)
    {
        if (_globalBestPath.Length == 0) return;

        var syncRequest = new SyncBestRequest
        {
            BestLength = _globalBestLength
        };
        syncRequest.BestPath.AddRange(_globalBestPath);

        var syncTasks = workers.Select(worker => SyncBestToWorker(worker, syncRequest));
        await Task.WhenAll(syncTasks);

        Log($"SyncBest → {workers.Count} Workerów (trasa: {_globalBestLength:F2})");
    }

    private async Task SyncBestToWorker(WorkerInfo worker, SyncBestRequest request)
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
            await client.SyncBestAsync(request);
        }
        catch (Exception ex)
        {
            Log($"SyncBest do {worker.WorkerId} nie powiódł się: {ex.Message}");
        }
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
            RegisterFailure(task.TaskId, ex.Message);
        }
    }

    private void Log(string msg)
    {
        var text = $"[Coordinator] {msg}";
        Console.WriteLine(text);
        OnLog?.Invoke(text);
    }

    private class PendingMeasurement
    {
        public DateTime T1Utc { get; set; }
        public long T1Ticks { get; set; }
        public int RoundNumber { get; set; }
        public int AntCount { get; set; }
        public int Iterations { get; set; }
        public bool IsLocal { get; set; }
    }
}