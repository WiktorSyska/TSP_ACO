using Grpc.Net.Client;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Sockets;
using TSP.Shared;
using TSP.Worker;

// ── Konfiguracja ──
// Domyślnie Worker sam wykrywa swoje IP i szuka Mastera przez broadcast.
// Można nadpisać ręcznie:
//   --master http://192.168.1.99:5000   (pomiń auto-discovery)
//   --port 6000                          (port gRPC Workera)
//   --ip 192.168.1.72                    (nadpisz wykryte IP)

string? masterUrl = null;  // null = auto-discovery
string? workerIpOverride = null;
int workerPort = 6000;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--master" when i + 1 < args.Length: masterUrl = args[++i]; break;
        case "--port" when i + 1 < args.Length: workerPort = int.Parse(args[++i]); break;
        case "--ip" when i + 1 < args.Length: workerIpOverride = args[++i]; break;
    }
}

var workerId = $"worker-{Environment.MachineName}-{Guid.NewGuid().ToString()[..4]}";
var workerIp = workerIpOverride ?? DiscoveryProtocol.GetLocalLanIp();
int cpuCores = Environment.ProcessorCount;

Console.WriteLine($"[Worker] ID:       {workerId}");
Console.WriteLine($"[Worker] IP:       {workerIp}");
Console.WriteLine($"[Worker] Port:     {workerPort}");
Console.WriteLine($"[Worker] Rdzenie:  {cpuCores}");

AppContext.SetSwitch(
    "System.Net.Http.SocketsHttpHandler.Http2UnencryptedSupport", true);

// ── Auto-discovery Mastera (jeśli nie podano --master) ──
if (masterUrl == null)
{
    Console.WriteLine($"[Worker] Szukam Mastera (broadcast UDP port {DiscoveryProtocol.DiscoveryPort})...");
    masterUrl = await DiscoverMasterAsync();
    Console.WriteLine($"[Worker] Znaleziono Mastera: {masterUrl}");
}
else
{
    Console.WriteLine($"[Worker] Master (ręcznie): {masterUrl}");
}

// ── gRPC Server ──
var workerService = new WorkerGrpcService(workerId, masterUrl);

var builder = WebApplication.CreateBuilder();
builder.WebHost.ConfigureKestrel(o =>
    o.ListenAnyIP(workerPort, l => l.Protocols = HttpProtocols.Http2));

builder.Services.AddSingleton(workerService);
builder.Services.AddGrpc(o => o.MaxReceiveMessageSize = 64 * 1024 * 1024);

var app = builder.Build();
app.MapGrpcService<WorkerGrpcService>();

await app.StartAsync();
Console.WriteLine($"[Worker] Serwer gRPC działa na porcie {workerPort}");

// ── Rejestracja u Mastera ──
await RegisterWithMaster(masterUrl, workerId, workerIp, workerPort, cpuCores);

// ── Nasłuchuj dalszych broadcast-ów (re-rejestracja po restarcie Mastera) ──
_ = Task.Run(() => ListenForMasterBroadcasts(workerId, workerIp, workerPort, cpuCores));

Console.WriteLine("[Worker] Oczekuję na zadania... (Ctrl+C żeby zakończyć)");
await app.WaitForShutdownAsync();

// ═══════════════════════════════════════════════════════
//  Funkcje pomocnicze
// ═══════════════════════════════════════════════════════

static async Task<string> DiscoverMasterAsync(int timeoutSeconds = 60)
{
    using var udp = new UdpClient();
    udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
    udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryProtocol.DiscoveryPort));

    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(timeoutSeconds));

    while (!cts.IsCancellationRequested)
    {
        try
        {
            var result = await udp.ReceiveAsync(cts.Token);
            var msg = DiscoveryProtocol.Deserialize(result.Buffer, result.Buffer.Length);
            if (msg != null)
            {
                return $"http://{msg.Address}:{msg.Port}";
            }
        }
        catch (OperationCanceledException)
        {
            break;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Worker] Discovery error: {ex.Message}");
        }
    }

    throw new Exception(
        $"Nie znaleziono Mastera w ciągu {timeoutSeconds}s. " +
        "Upewnij się, że Master jest uruchomiony w tej samej sieci LAN, " +
        "lub podaj adres ręcznie: --master http://IP:5000");
}

static async Task RegisterWithMaster(string masterUrl, string workerId,
    string workerIp, int workerPort, int cpuCores)
{
    try
    {
        using var channel = GrpcChannel.ForAddress(masterUrl);
        var coordinator = new TspCoordinator.TspCoordinatorClient(channel);

        var response = await coordinator.RegisterWorkerAsync(new RegisterRequest
        {
            WorkerId = workerId,
            Address = workerIp,
            Port = workerPort,
            CpuCores = cpuCores
        });

        Console.WriteLine($"[Worker] Rejestracja: {response.Message}");
    }
    catch (Exception ex)
    {
        Console.WriteLine($"[Worker] Błąd rejestracji: {ex.Message}");
    }
}

static async Task ListenForMasterBroadcasts(string workerId, string workerIp,
    int workerPort, int cpuCores)
{
    string? lastKnownMaster = null;

    using var udp = new UdpClient();
    udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
    udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryProtocol.DiscoveryPort));

    while (true)
    {
        try
        {
            var result = await udp.ReceiveAsync();
            var msg = DiscoveryProtocol.Deserialize(result.Buffer, result.Buffer.Length);
            if (msg == null) continue;

            var newMasterUrl = $"http://{msg.Address}:{msg.Port}";

            if (newMasterUrl != lastKnownMaster)
            {
                Console.WriteLine($"[Worker] Nowy/zmieniony Master: {newMasterUrl} — rejestruję się...");
                lastKnownMaster = newMasterUrl;
                await RegisterWithMaster(newMasterUrl, workerId, workerIp, workerPort, cpuCores);
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Worker] Broadcast listen error: {ex.Message}");
            await Task.Delay(5000);
        }
    }
}