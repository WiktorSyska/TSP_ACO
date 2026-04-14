using Grpc.Core;
using TSP.Shared;

namespace TSP.Worker;

public class WorkerGrpcService : TspWorker.TspWorkerBase
{
    private readonly string _workerId;
    private readonly string _masterUrl;

    // Przechowujemy solver między zadaniami — SyncBest może wstrzyknąć feromony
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
    /// Master wysyła globalnie najlepszą trasę — Worker wstrzykuje do feromonów.
    /// Wywoływane PRZED każdym AssignTask.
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

        Console.WriteLine($"[Worker] Zadanie {request.TaskId}: " +
            $"{request.AntCount} mrówek, {request.Iterations} iteracji, " +
            $"{request.CityCount} miast, {threadCount} wątków CPU");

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

                // Raportowanie postępu co ~10% iteracji
                solver.ProgressReportInterval = Math.Max(1, request.Iterations / 10);
                solver.OnIterationComplete = (iter, total, best) =>
                {
                    _ = SendProgressToMaster(request.TaskId, iter, best);
                };

                lock (_solverLock) { _currentSolver = solver; }

                var result = solver.Solve(task);

                Console.WriteLine($"[Worker] Zadanie {request.TaskId} zakończone: " +
                    $"{result.BestLength:F2} (użyto {result.ThreadsUsed} wątków)");

                // Wyślij wynik do Mastera — Master automatycznie
                // wyśle nowe zadanie w odpowiedzi (model asynchroniczny)
                using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(_masterUrl);
                var coordinator = new TspCoordinator.TspCoordinatorClient(channel);

                var taskResult = new TaskResult
                {
                    TaskId = request.TaskId,
                    WorkerId = _workerId,
                    BestLength = result.BestLength,
                    ThreadsUsed = result.ThreadsUsed
                };
                taskResult.BestPath.AddRange(result.BestPath);

                await coordinator.SubmitResultAsync(taskResult);
                Console.WriteLine($"[Worker] Wynik wysłany do Mastera.");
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
    /// Wysyła postęp do Mastera — fire-and-forget, nie blokuje solvera.
    /// </summary>
    private async Task SendProgressToMaster(string taskId, int iteration, double bestLength)
    {
        try
        {
            using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(_masterUrl);
            var coordinator = new TspCoordinator.TspCoordinatorClient(channel);

            await coordinator.ReportProgressAsync(new ProgressReport
            {
                TaskId = taskId,
                WorkerId = _workerId,
                Iteration = iteration,
                BestLength = bestLength
            });
        }
        catch (Exception ex)
        {
            // Nie loguj za często — to fire-and-forget
            Console.WriteLine($"[Worker] Postęp nie wysłany: {ex.Message}");
        }
    }
}