using System.Diagnostics;
using Grpc.Core;
using TSP.Shared;

namespace TSP.Worker;

public class WorkerGrpcService : TspWorker.TspWorkerBase
{
    private readonly string _workerId;
    private readonly string _masterUrl;

    // Przechowujemy solver między rundami — dzięki temu Master może
    // wstrzyknąć globalnie najlepszą trasę do feromonów Workera
    private AcsSolver? _currentSolver;
    private readonly object _solverLock = new();

    public WorkerGrpcService(string workerId, string masterUrl)
    {
        _workerId = workerId;
        _masterUrl = masterUrl;
    }

    public override Task<Ack> Ping(PingRequest request, ServerCallContext context)
    {
        return Task.FromResult(new Ack { Ok = true, Message = "pong" });
    }

    /// <summary>
    /// Master wysyła globalnie najlepszą trasę.
    /// Worker wstrzykuje ją do swoich feromonów — synchronizacja wiedzy między Workerami.
    /// </summary>
    public override Task<Ack> SyncBest(SyncBestRequest request, ServerCallContext context)
    {
        Console.WriteLine($"[Worker] SyncBest: otrzymano globalną trasę {request.BestLength:F2}");

        lock (_solverLock)
        {
            _currentSolver?.InjectGlobalBest(request.BestPath.ToArray(), request.BestLength);
        }

        return Task.FromResult(new Ack
        {
            Ok = true,
            Message = $"Wstrzyknięto global best {request.BestLength:F2}"
        });
    }

    public override async Task<Ack> AssignTask(TaskRequest request, ServerCallContext context)
    {
        int threadCount = request.ThreadCount > 0
            ? request.ThreadCount
            : Environment.ProcessorCount;

        // Przybliżony rozmiar odebranego payloadu (8 bajtów na współrzędną double, x + y per miasto)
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

                // Zachowaj referencję do solvera — SyncBest może wstrzyknąć feromony
                lock (_solverLock)
                {
                    _currentSolver = solver;
                }

                // ═══════════════════════════════════════════════════════════
                // POMIAR t2: Worker odnotowuje czas rozpoczęcia obliczeń
                // ═══════════════════════════════════════════════════════════
                long t2Ticks = Stopwatch.GetTimestamp();

                var result = solver.Solve(task);

                // ═══════════════════════════════════════════════════════════
                // POMIAR t3: Worker odnotowuje czas zakończenia obliczeń
                // ═══════════════════════════════════════════════════════════
                long t3Ticks = Stopwatch.GetTimestamp();
                double computationMs = (t3Ticks - t2Ticks) * 1000.0 / Stopwatch.Frequency;

                Console.WriteLine($"[Worker] Zadanie {request.TaskId} zakończone: " +
                    $"{result.BestLength:F2} (wątki: {result.ThreadsUsed}, " +
                    $"czas obliczeń: {computationMs:F1} ms)");

                using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(_masterUrl);
                var coordinator = new TspCoordinator.TspCoordinatorClient(channel);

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

                await coordinator.SubmitResultAsync(taskResult);
                Console.WriteLine($"[Worker] Wynik wysłany do Mastera " +
                    $"(compute={computationMs:F1} ms, out={taskResult.PayloadBytesOut} B).");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Worker] Błąd w zadaniu {request.TaskId}: {ex.Message}");
                Console.WriteLine(ex.StackTrace);
            }
            finally
            {
                lock (_solverLock)
                {
                    _currentSolver = null;
                }
            }
        });

        return new Ack { Ok = true, Message = "Zadanie przyjęte" };
    }
}