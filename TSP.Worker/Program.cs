using Grpc.Net.Client;
using TSP.Shared;

AppContext.SetSwitch(
    "System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);

var workerId = $"worker-{Guid.NewGuid().ToString()[..8]}";
var masterUrl = "http://localhost:5000";

Console.WriteLine($"[Worker] ID: {workerId}");
Console.WriteLine($"[Worker] Łączę z Master: {masterUrl}");

// --- Rejestracja u Mastera ---
using var channel = GrpcChannel.ForAddress(masterUrl);
var coordinator = new TspCoordinator.TspCoordinatorClient(channel);

var response = await coordinator.RegisterWorkerAsync(new RegisterRequest
{
    WorkerId = workerId,
    Address = "localhost",
    Port = 6000   // port własnego serwera gRPC workera (jeśli potrzebny)
});

Console.WriteLine($"[Worker] Rejestracja: {response.Message}");

// --- Pętla oczekiwania na zadania ---
// Na razie symulacja — docelowo Worker też wystawia serwer gRPC
Console.WriteLine("[Worker] Oczekuję na zadania... (Ctrl+C żeby zakończyć)");
await Task.Delay(Timeout.Infinite);