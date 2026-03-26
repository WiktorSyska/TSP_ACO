using Grpc.Core;
using TSP.Shared;

namespace TSP.Worker;

public class WorkerGrpcService : TspWorker.TspWorkerBase
{
    private readonly string _workerId;
    private readonly string _masterUrl;

    public WorkerGrpcService(string workerId, string masterUrl)
    {
        _workerId = workerId;
        _masterUrl = masterUrl;
    }

    public override Task<Ack> Ping(PingRequest request, ServerCallContext context)
    {
        return Task.FromResult(new Ack { Ok = true, Message = "pong" });
    }

    public override async Task<Ack> AssignTask(TaskRequest request, ServerCallContext context)
    {
        Console.WriteLine($"[Worker] Otrzymano zadanie {request.TaskId}: " +
            $"{request.AntCount} mrówek, {request.Iterations} iteracji, {request.CityCount} miast");

        // Uruchom ACS w tle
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
                    candidateListSize: request.CandidateListSize > 0 ? request.CandidateListSize : 20
                );

                var result = solver.Solve(task);

                Console.WriteLine($"[Worker] Zadanie {request.TaskId} zakończone: {result.BestLength:F2}");

                // Wyślij wynik do Mastera
                using var channel = Grpc.Net.Client.GrpcChannel.ForAddress(_masterUrl);
                var coordinator = new TspCoordinator.TspCoordinatorClient(channel);

                var taskResult = new TaskResult
                {
                    TaskId = request.TaskId,
                    WorkerId = _workerId,
                    BestLength = result.BestLength,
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
        });

        return new Ack { Ok = true, Message = "Zadanie przyjęte" };
    }
}