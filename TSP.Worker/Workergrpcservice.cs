using Grpc.Core;
using TSP.Shared;

namespace TSP.Worker;

public class WorkerGrpcService : TspWorker.TspWorkerBase
{
    private readonly AcoSolver _solver;
    private readonly string _workerId;
    private readonly string _masterUrl;

    public WorkerGrpcService(AcoSolver solver, string workerId, string masterUrl)
    {
        _solver = solver;
        _workerId = workerId;
        _masterUrl = masterUrl;
    }

    public override async Task<Ack> AssignTask(TaskRequest request, ServerCallContext context)
    {
        Console.WriteLine($"[Worker] Otrzymano zadanie {request.TaskId}: {request.AntCount} mrówek, {request.Iterations} iteracji, {request.CityCount} miast");

        // Uruchom ACO w tle, żeby nie blokować odpowiedzi gRPC
        _ = Task.Run(async () =>
        {
            try
            {
                var result = _solver.Solve(request);

                Console.WriteLine($"[Worker] Zadanie {request.TaskId} zakończone, najlepsza trasa: {result.BestLength:F2}");

                // Wyślij wynik do Mastera
                using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(_masterUrl);
                var coordinator = new TspCoordinator.TspCoordinatorClient(channel);

                await coordinator.SubmitResultAsync(new TaskResult
                {
                    TaskId = request.TaskId,
                    WorkerId = _workerId,
                    BestLength = result.BestLength,
                    BestPath = { result.BestPath }
                });

                Console.WriteLine($"[Worker] Wynik zadania {request.TaskId} wysłany do Mastera");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Worker] Błąd w zadaniu {request.TaskId}: {ex.Message}");
            }
        });

        return new Ack { Ok = true, Message = "Zadanie przyjęte" };
    }
}