using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using TSP.Shared;
using TSP.Worker;

// ── Konfiguracja ──────────────────────────────────────────
// Zmień te wartości lub przekaż jako argumenty wiersza poleceń:
//   dotnet run -- --master http://192.168.1.99:5000 --port 6000 --ip 192.168.1.72

string masterUrl = "http://192.168.1.99:5000";
string workerIp = "192.168.1.72";
int workerPort = 6000;

// Parsowanie argumentów
for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--master" when i + 1 < args.Length:
            masterUrl = args[++i]; break;
        case "--port" when i + 1 < args.Length:
            workerPort = int.Parse(args[++i]); break;
        case "--ip" when i + 1 < args.Length:
            workerIp = args[++i]; break;
    }
}

var workerId = $"worker-{Guid.NewGuid().ToString()[..8]}";

Console.WriteLine($"[Worker] ID:       {workerId}");
Console.WriteLine($"[Worker] IP:       {workerIp}");
Console.WriteLine($"[Worker] Port:     {workerPort}");
Console.WriteLine($"[Worker] Master:   {masterUrl}");

// ── Uruchom serwer gRPC Workera ───────────────────────────
AppContext.SetSwitch(
    "System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);

var solver = new AcoSolver();
var workerService = new WorkerGrpcService(solver, workerId, masterUrl);

var builder = WebApplication.CreateBuilder();
builder.WebHost.ConfigureKestrel(o =>
    o.ListenAnyIP(workerPort, l => l.Protocols = HttpProtocols.Http2));

builder.Services.AddSingleton(workerService);
builder.Services.AddGrpc();

var app = builder.Build();
app.MapGrpcService<WorkerGrpcService>();

await app.StartAsync();
Console.WriteLine($"[Worker] Serwer gRPC uruchomiony na porcie {workerPort}");

// ── Rejestracja u Mastera ─────────────────────────────────
try
{
    using var channel = GrpcChannel.ForAddress(masterUrl);
    var coordinator = new TspCoordinator.TspCoordinatorClient(channel);

    var response = await coordinator.RegisterWorkerAsync(new RegisterRequest
    {
        WorkerId = workerId,
        Address = workerIp,
        Port = workerPort
    });

    Console.WriteLine($"[Worker] Rejestracja: {response.Message}");
}
catch (Exception ex)
{
    Console.WriteLine($"[Worker] Nie udało się zarejestrować u Mastera: {ex.Message}");
    Console.WriteLine("[Worker] Sprawdź czy Master działa i czy firewall nie blokuje portu 5000");
}

// ── Czekaj na zadania ─────────────────────────────────────
Console.WriteLine("[Worker] Oczekuję na zadania... (Ctrl+C żeby zakończyć)");
await app.WaitForShutdownAsync();