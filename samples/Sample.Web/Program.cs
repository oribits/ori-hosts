// A made-up web app for trying orihosts and for its integration tests.
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
WebApplication app = builder.Build();

app.MapGet("/", () => "Sample.Web says hello.");
app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));

app.Lifetime.ApplicationStarted.Register(() => Console.WriteLine("Sample.Web started."));
app.Lifetime.ApplicationStopping.Register(() => Console.WriteLine("Sample.Web is stopping gracefully."));

app.Run();
