using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using System.Windows;

namespace TSP.Master;

public partial class App : Application
{
    public static WebApplication? GrpcHost { get; private set; }
    public static WorkerManager Workers { get; } = new();

    private async void OnStartup(object sender, StartupEventArgs e)
    {
        try
        {
            var builder = WebApplication.CreateBuilder();

            builder.WebHost.ConfigureKestrel(o =>
                o.ListenAnyIP(5000, l => l.Protocols = HttpProtocols.Http2));

            builder.Services.AddSingleton(Workers);
            builder.Services.AddGrpc();

            GrpcHost = builder.Build();
            GrpcHost.MapGrpcService<MasterGrpcService>();

            await GrpcHost.StartAsync();

            new MainWindow().Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Błąd: {ex.Message}");
        }
    }

    protected override async void OnExit(ExitEventArgs e)
    {
        if (GrpcHost != null) await GrpcHost.StopAsync();
        base.OnExit(e);
    }
}