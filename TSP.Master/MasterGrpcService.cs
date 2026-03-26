using Grpc.Core;
using Grpc.Net.Client;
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

        Console.WriteLine($"[Master] Worker zarejestrowany: {request.WorkerId} @ {request.Address}:{request.Port}");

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
            $"[Master] Wynik od {request.WorkerId}: długość={request.BestLength:F2}, miast={request.BestPath.Count}");

        // TODO: tutaj zbieranie wyników i aktualizacja feromonów

        return Task.FromResult(new Ack { Ok = true, Message = "Wynik przyjęty" });
    }

    /// <summary>
    /// Wysyła zadanie do konkretnego Workera przez jego adres gRPC.
    /// Wywoływane z poziomu logiki Mastera (nie jest to endpoint gRPC).
    /// </summary>
    public static async Task<bool> SendTaskToWorker(WorkerInfo worker, TaskRequest task)
    {
        try
        {
            var workerUrl = $"http://{worker.Address}:{worker.Port}";
            using var channel = GrpcChannel.ForAddress(workerUrl);
            var client = new TspWorker.TspWorkerClient(channel);

            var ack = await client.AssignTaskAsync(task);
            Console.WriteLine($"[Master] Zadanie {task.TaskId} wysłane do {worker.WorkerId}: {ack.Message}");
            return ack.Ok;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Master] Błąd wysyłania do {worker.WorkerId}: {ex.Message}");
            return false;
        }
    }
}