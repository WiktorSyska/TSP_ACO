using Grpc.Core;
using TSP.Shared;

namespace TSP.Master;

public class MasterGrpcService : TspCoordinator.TspCoordinatorBase
{
    private readonly WorkerManager _workers;

    // Ustawiane po stworzeniu koordynatora
    public static TaskCoordinator? Coordinator { get; set; }

    public MasterGrpcService(WorkerManager workers)
    {
        _workers = workers;
    }

    public override Task<RegisterResponse> RegisterWorker(
        RegisterRequest request, ServerCallContext context)
    {
        _workers.Register(new WorkerInfo
        {
            WorkerId = request.WorkerId,
            Address = request.Address,
            Port = request.Port,
            CpuCores = request.CpuCores > 0 ? request.CpuCores : 1
        });

        Console.WriteLine($"[Master] Worker zarejestrowany: {request.WorkerId} " +
                          $"@ {request.Address}:{request.Port} ({request.CpuCores} rdzeni CPU)");

        return Task.FromResult(new RegisterResponse
        {
            Accepted = true,
            Message = "OK"
        });
    }

    public override Task<Ack> SubmitResult(
        TaskResult request, ServerCallContext context)
    {
        Console.WriteLine($"[Master] Wynik od {request.WorkerId}: {request.BestLength:F2} " +
                          $"(wątki: {request.ThreadsUsed})");

        Coordinator?.ReceiveResult(request);

        return Task.FromResult(new Ack { Ok = true, Message = "Wynik przyjęty" });
    }

    public override Task<Ack> ReportProgress(
        ProgressReport request, ServerCallContext context)
    {
        Console.WriteLine($"[Master] Postęp {request.WorkerId}: iter={request.Iteration} best={request.BestLength:F2}");

        // Przekaż do koordynatora → UI
        Coordinator?.ReceiveProgress(request.WorkerId, request.TaskId, request.Iteration, request.BestLength);

        return Task.FromResult(new Ack { Ok = true });
    }
}