using Grpc.Core;
using TSP.Shared;

namespace TSP.Master;

public class MasterGrpcService : TspCoordinator.TspCoordinatorBase
{
    private readonly WorkerManager _workers;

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
            Port = request.Port
        });

        Console.WriteLine($"[Master] Worker zarejestrowany: {request.WorkerId}");

        return Task.FromResult(new RegisterResponse
        {
            Accepted = true,
            Message = "OK"
        });
    }

    public override Task<Ack> SubmitResult(
        TaskResult request, ServerCallContext context)
    {
        Console.WriteLine(
            $"[Master] Wynik od {request.WorkerId}: {request.BestLength:F2}");

        return Task.FromResult(new Ack { Ok = true });
    }
}