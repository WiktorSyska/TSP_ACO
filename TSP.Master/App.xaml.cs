using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Net.Sockets;
using System.Windows;
using TSP.Shared;

namespace TSP.Master;

public partial class App : Application
{
    public static WebApplication? GrpcHost { get; private set; }
    public static WorkerManager Workers { get; } = new();

    private CancellationTokenSource? _discoveryCts;

    private async void OnStartup(object sender, StartupEventArgs e)
    {
        try
        {
            var builder = WebApplication.CreateBuilder();

            builder.WebHost.ConfigureKestrel(o =>
                o.ListenAnyIP(5000, l => l.Protocols = HttpProtocols.Http2));

            builder.Services.AddSingleton(Workers);
            builder.Services.AddGrpc(o =>
            {
                o.MaxReceiveMessageSize = 64 * 1024 * 1024;
                o.MaxSendMessageSize = 64 * 1024 * 1024;
            });

            GrpcHost = builder.Build();
            GrpcHost.MapGrpcService<MasterGrpcService>();

            await GrpcHost.StartAsync();

            // ── Uruchom UDP broadcast discovery ──
            _discoveryCts = new CancellationTokenSource();
            _ = Task.Run(() => BroadcastDiscoveryLoop(_discoveryCts.Token));

            var masterIp = DiscoveryProtocol.GetLocalLanIp();
            Console.WriteLine($"[Master] gRPC na porcie 5000, discovery broadcast na porcie {DiscoveryProtocol.DiscoveryPort}");
            Console.WriteLine($"[Master] LAN IP: {masterIp}");

            new MainWindow().Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Błąd startu: {ex.Message}\n{ex.InnerException?.Message}");
        }
    }

    /// <summary>
    /// Co 3 sekundy wysyła broadcast UDP z adresem Mastera.
    /// Każdy Worker w sieci LAN odbiera i automatycznie się rejestruje.
    /// </summary>
    private async Task BroadcastDiscoveryLoop(CancellationToken ct)
    {
        var masterIp = DiscoveryProtocol.GetLocalLanIp();
        var message = DiscoveryProtocol.Serialize(new DiscoveryProtocol.AnnounceMessage
        {
            Address = masterIp,
            Port = 5000
        });

        using var udp = new UdpClient();
        udp.EnableBroadcast = true;

        var broadcastEp = new IPEndPoint(IPAddress.Broadcast, DiscoveryProtocol.DiscoveryPort);

        Console.WriteLine($"[Master] Discovery broadcast: {masterIp}:5000 → port {DiscoveryProtocol.DiscoveryPort}");

        while (!ct.IsCancellationRequested)
        {
            try
            {
                await udp.SendAsync(message, message.Length, broadcastEp);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Master] Broadcast error: {ex.Message}");
            }

            await Task.Delay(3000, ct);
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        _discoveryCts?.Cancel();
        if (GrpcHost != null) await GrpcHost.StopAsync();
        base.OnExit(e);
    }
}