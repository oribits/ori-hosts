// A made-up background worker for trying orihosts and for its integration tests. It listens on no port.
HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);
builder.Services.AddHostedService<Ticker>();
IHost host = builder.Build();

IHostApplicationLifetime lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();
lifetime.ApplicationStarted.Register(() => Console.WriteLine("Sample.Worker started."));
lifetime.ApplicationStopping.Register(() => Console.WriteLine("Sample.Worker is stopping gracefully."));

host.Run();

internal sealed class Ticker : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int count = 0;
        while (!stoppingToken.IsCancellationRequested) {
            Console.WriteLine($"tick {++count}");
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
