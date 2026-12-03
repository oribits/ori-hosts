// A made-up background job for trying orihosts' protected hosts: think of a local copy of something that must not be
// stopped by accident. It works in the background and answers on one port, which is how the user config recognises
// it (see "A protected host" in the README). It is left out of samples/orihosts.json on purpose: 'up' and 'down'
// never touch it.
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddHostedService<Nightly>();
WebApplication app = builder.Build();

app.MapGet("/", () => "Sample.Protected is working. orihosts leaves it alone unless told otherwise.");

app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine("Sample.Protected started."));
app.Lifetime.ApplicationStopping.Register(() => Console.WriteLine("Sample.Protected is stopping gracefully."));

app.Run();

internal sealed class Nightly : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int batch = 0;
        while (!stoppingToken.IsCancellationRequested) {
            Console.WriteLine($"processed batch {++batch}");
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }
}
