using System.Diagnostics;
using Grpc.Core;
using TSP.Shared;

namespace TSP.Worker;

public class WorkerGrpcService : TspWorker.TspWorkerBase
{
    private readonly string _workerId;

    // volatile — może być aktualizowany z wątku broadcast gdy Master zmieni adres
    private volatile string _masterUrl;

    /// <summary>
    /// Aktualizuje adres Mastera — wywoływane z Program.cs gdy broadcast przyniesie nowy adres.
    /// </summary>
    public string MasterUrl
    {
        get => _masterUrl;
        set
        {
            if (_masterUrl != value)
            {
                Console.WriteLine($"[Worker] Aktualizacja adresu Mastera: {_masterUrl} → {value}");
                _masterUrl = value;
            }
        }
    }

    // Przechowujemy solver między rundami
    private AcsSolver? _currentSolver;
    private readonly object _solverLock = new();

    public WorkerGrpcService(string workerId, string masterUrl)
    {
        _workerId = workerId;
        _masterUrl = masterUrl;
    }

    public override Task<Ack> Ping(PingRequest request, ServerCallContext context)
        => Task.FromResult(new Ack { Ok = true, Message = "pong" });

    public override Task<Ack> SyncBest(SyncBestRequest request, ServerCallContext context)
    {
        Console.WriteLine($"[Worker] SyncBest: otrzymano globalną trasę {request.BestLength:F2}");
        lock (_solverLock)
            _currentSolver?.InjectGlobalBest(request.BestPath.ToArray(), request.BestLength);
        return Task.FromResult(new Ack { Ok = true, Message = $"Wstrzyknięto global best {request.BestLength:F2}" });
    }

    public override async Task<Ack> AssignTask(TaskRequest request, ServerCallContext context)
    {
        int threadCount = request.ThreadCount > 0 ? request.ThreadCount : Environment.ProcessorCount;
        int payloadIn = request.CalculateSize();

        Console.WriteLine($"[Worker] Otrzymano zadanie {request.TaskId}: " +
            $"{request.AntCount} mrówek, {request.Iterations} iteracji, " +
            $"{request.CityCount} miast, {threadCount} wątków CPU, payload={payloadIn} B");

        _ = Task.Run(async () =>
        {
            try
            {
                var task = new TaskAssignment
                {
                    CityCount = request.CityCount,
                    Cx = request.CitiesX.ToArray(),
                    Cy = request.CitiesY.ToArray(),
                    AntCount = request.AntCount,
                    Iterations = request.Iterations
                };

                var solver = new AcsSolver(
                    beta: request.Beta > 0 ? request.Beta : 2.0,
                    q0: request.Q0 > 0 ? request.Q0 : 0.9,
                    rho: request.Rho > 0 ? request.Rho : 0.1,
                    xi: request.Xi > 0 ? request.Xi : 0.1,
                    candidateListSize: request.CandidateListSize > 0 ? request.CandidateListSize : 20,
                    threadCount: threadCount
                );

                lock (_solverLock) { _currentSolver = solver; }

                long t2Ticks = Stopwatch.GetTimestamp();
                var result = solver.Solve(task);
                long t3Ticks = Stopwatch.GetTimestamp();
                double computationMs = (t3Ticks - t2Ticks) * 1000.0 / Stopwatch.Frequency;

                Console.WriteLine($"[Worker] Zadanie {request.TaskId} zakończone: " +
                    $"{result.BestLength:F2} (wątki: {result.ThreadsUsed}, obliczenia: {computationMs:F1} ms)");

                var taskResult = new TaskResult
                {
                    TaskId = request.TaskId,
                    WorkerId = _workerId,
                    BestLength = result.BestLength,
                    ThreadsUsed = result.ThreadsUsed,
                    ComputationTimeMs = computationMs,
                    WorkerStartTicks = t2Ticks,
                    WorkerEndTicks = t3Ticks,
                    PayloadBytesIn = payloadIn
                };
                taskResult.BestPath.AddRange(result.BestPath);
                taskResult.PayloadBytesOut = taskResult.CalculateSize();

                await SubmitResultWithRetry(taskResult, computationMs);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Worker] Błąd w zadaniu {request.TaskId}: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
            }
            finally
            {
                lock (_solverLock) { _currentSolver = null; }
            }
        });

        return new Ack { Ok = true, Message = "Zadanie przyjęte" };
    }

    /// <summary>
    /// Wysyła wynik do Mastera z retry. Między próbami _masterUrl może się zaktualizować
    /// przez broadcast (wątek ListenForMasterBroadcasts w Program.cs).
    /// </summary>
    private async Task SubmitResultWithRetry(TaskResult taskResult, double computationMs)
    {
        const int maxAttempts = 3;
        const int retryDelayMs = 2000;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            var url = _masterUrl; // odczyt volatile — bierzemy aktualny adres
            try
            {
                using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(url, new Grpc.Net.Client.GrpcChannelOptions
                {
                    MaxReceiveMessageSize = 64 * 1024 * 1024,
                    MaxSendMessageSize = 64 * 1024 * 1024
                });
                var coordinator = new TspCoordinator.TspCoordinatorClient(channel);
                await coordinator.SubmitResultAsync(taskResult);

                Console.WriteLine($"[Worker] Wynik wysłany do {url} " +
                    $"(compute={computationMs:F1} ms, out={taskResult.PayloadBytesOut} B).");
                return;
            }
            catch (Exception ex) when (attempt < maxAttempts)
            {
                Console.WriteLine($"[Worker] Próba {attempt}/{maxAttempts} wysłania do {url} nieudana: {ex.Message}");
                Console.WriteLine($"[Worker] Retry za {retryDelayMs}ms... (aktualny masterUrl={_masterUrl})");
                await Task.Delay(retryDelayMs);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Worker] Nie udało się wysłać wyniku po {maxAttempts} próbach: {ex.Message}");
            }
        }
    }
}