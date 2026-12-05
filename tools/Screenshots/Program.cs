using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Playwright;

// Retakes the dashboard screenshots in docs/images.
//
// It copies the sample apps to a folder with a made-up name, starts them with a user config of its own
// (ORIHOSTS_HOME), opens the dashboard in Microsoft Edge without a window and saves one image per page. Nothing of
// the machine's own config, repositories or paths is read or shown. Everything it started is stopped at the end.
//
//   dotnet run --project tools/Screenshots [-- --work <folder>] [--keep]
//
// --work   the folder the samples are copied to; its path shows in the images. It must be empty or absent.
//          Default: \Temp\Code on the drive of the temporary folder.
// --keep   leave the hosts running and the folder in place, to look at the dashboard by hand afterwards.

// A page 1200 CSS pixels wide is saved 1800 wide.
const float Scale = 1.5f;

Shot[] shots = [
    new("dashboard-hosts.png", "#/hosts", null, 620, null, "table"),
    new("dashboard-host.png", "#/hosts", null, 760, "shop/web", "pre"),
    new("dashboard-catalog.png", "#/catalog", null, 400, null, "table"),
    // The report covers the whole machine, so its length changes: the whole page is saved, whatever its height.
    new("dashboard-doctor.png", "#/doctor", null, 600, null, ".finding") { WholePage = true },
    new("dashboard-hosts-dark.png", "#/hosts", "dark", 620, null, "table"),
    // Twice as wide as high, for the repository's social preview on GitHub (Settings, General, Social preview).
    new("social-preview.png", "#/hosts", null, 640, null, "table") { Width = 1280 },
];

string repo = FindRepository();
string work = Path.GetFullPath(Option("--work") ?? Path.Combine(Path.GetPathRoot(Path.GetTempPath())!, "Temp", "Code"));
bool keep = args.Contains("--keep");
string shop = Path.Combine(work, "shop");
string home = Path.Combine(work, ".orihosts-home");
string images = Path.Combine(repo, "docs", "images");
// The tool targets the framework this program does (Directory.Build.props): the name of the folder it runs from.
string framework = new DirectoryInfo(AppContext.BaseDirectory).Name;
string tool = Path.Combine(repo, "src", "OriHosts", "bin", "Release", framework, "orihosts.exe");

bool workExisted = Directory.Exists(work);
if (workExisted && Directory.EnumerateFileSystemEntries(work).Any()) {
    Console.Error.WriteLine($"'{work}' is not empty. Empty it, or pass another folder with --work.");
    return 1;
}

Process? dashboard = null;
try {
    Step("Building the tool");
    Run("dotnet", ["build", Path.Combine(repo, "src", "OriHosts"), "-c", "Release", "--nologo", "-v", "quiet"], repo);

    Step($"Copying the samples to {shop}");
    CopyFolder(Path.Combine(repo, "samples"), shop);
    File.Copy(Path.Combine(repo, "Directory.Build.props"), Path.Combine(shop, "Directory.Build.props"));
    File.Copy(Path.Combine(repo, "Directory.Packages.props"), Path.Combine(shop, "Directory.Packages.props"));
    // The tool takes the folder with .git as the repository, and names the hosts after it.
    Run("git", ["init", "--quiet"], shop);
    Directory.CreateDirectory(Path.Combine(home, "config"));
    File.WriteAllText(
        Path.Combine(home, "config", "config.json"),
        $$"""
        {
          "version": 1,
          "roots": [ {{JsonSerializer.Serialize(work)}} ],
          "protected": [
            { "name": "sample-protected", "ports": [ 7815 ], "note": "The sample of a protected host: stop it with --force." }
          ]
        }
        """);

    Step("Starting the sample hosts");
    Run(tool, ["scan"], shop);
    Run(tool, ["up"], shop);
    Run(tool, ["start", "Sample.Protected"], shop);
    using (var http = new HttpClient()) {
        // A few requests, so that the host's page has output to show.
        for (int i = 0; i < 3; i++) {
            await http.GetStringAsync("http://localhost:7811/");
        }
    }

    Step("Starting the dashboard");
    (dashboard, string link) = await StartDashboard();

    Step("Taking the screenshots");
    using IPlaywright playwright = await Playwright.CreateAsync();
    await using IBrowser browser = await playwright.Chromium.LaunchAsync(new() { Channel = "msedge" });
    IPage page = await browser.NewPageAsync(new() {
        ViewportSize = new() { Width = 1200, Height = 600 },
        DeviceScaleFactor = Scale,
        ColorScheme = ColorScheme.Light,
        Locale = "en-US",
    });
    await page.GotoAsync(link);
    string address = new Uri(link).GetLeftPart(UriPartial.Authority);
    foreach (Shot shot in shots) {
        await page.SetViewportSizeAsync(shot.Width, shot.Height);
        await page.EvaluateAsync(
            "theme => theme ? localStorage.setItem('orihosts.theme', theme) : localStorage.removeItem('orihosts.theme')",
            shot.Theme);
        await page.GotoAsync($"{address}/{shot.Route}");
        await page.ReloadAsync();
        if (shot.Open is not null) {
            await page.GetByRole(AriaRole.Link, new() { Name = shot.Open, Exact = true }).ClickAsync();
        }

        await page.Locator($"main {shot.Ready}").First.WaitForAsync();
        await page.Locator("#live .text").WaitForAsync();
        await Task.Delay(1000);
        await page.ScreenshotAsync(new() { Path = Path.Combine(images, shot.File), FullPage = shot.WholePage });
        Console.WriteLine($"  {shot.File}");
    }

    return 0;
}
finally {
    if (keep) {
        Console.WriteLine($"Kept. ORIHOSTS_HOME is {home}; the hosts run from {shop}.");
    }
    else {
        Step("Stopping what was started");
        if (dashboard is not null) {
            dashboard.Kill();
            dashboard.WaitForExit();
            dashboard.Dispose();
        }

        if (File.Exists(tool) && Directory.Exists(shop)) {
            Run(tool, ["stop", "sample-protected", "--force"], shop, mayFail: true);
            Run(tool, ["down"], shop, mayFail: true);
        }

        DeleteFolder(shop);
        DeleteFolder(home);
        if (!workExisted && Directory.Exists(work) && !Directory.EnumerateFileSystemEntries(work).Any()) {
            Directory.Delete(work);
        }
    }
}

string? Option(string name)
{
    int at = Array.IndexOf(args, name);
    return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
}

void Step(string text) => Console.WriteLine($"{text}...");

static string FindRepository()
{
    for (DirectoryInfo? folder = new(AppContext.BaseDirectory); folder is not null; folder = folder.Parent) {
        if (File.Exists(Path.Combine(folder.FullName, "OriHosts.slnx"))) {
            return folder.FullName;
        }
    }

    throw new InvalidOperationException("OriHosts.slnx was not found above this program.");
}

ProcessStartInfo Command(string file, string[] arguments, string folder)
{
    var start = new ProcessStartInfo(file, arguments) {
        WorkingDirectory = folder,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
        CreateNoWindow = true,
    };
    start.Environment["ORIHOSTS_HOME"] = home;
    start.Environment["NO_COLOR"] = "1";
    return start;
}

void Run(string file, string[] arguments, string folder, bool mayFail = false)
{
    using Process process = Process.Start(Command(file, arguments, folder))!;
    Task<string> output = process.StandardOutput.ReadToEndAsync();
    Task<string> errors = process.StandardError.ReadToEndAsync();
    process.WaitForExit();
    if (process.ExitCode != 0 && !mayFail) {
        throw new InvalidOperationException(
            $"'{Path.GetFileName(file)} {string.Join(' ', arguments)}' ended with {process.ExitCode}:\n{output.Result}\n{errors.Result}");
    }
}

async Task<(Process Process, string Link)> StartDashboard()
{
    int port;
    using (var listener = new TcpListener(IPAddress.Loopback, 0)) {
        listener.Start();
        port = ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    Process process = Process.Start(Command(tool, ["dashboard", "--no-open", "--port", $"{port}"], shop))!;
    using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (await process.StandardOutput.ReadLineAsync(limit.Token) is { } line) {
        Match match = Regex.Match(line, @"https?://\S+");
        if (match.Success) {
            return (process, match.Value);
        }
    }

    process.Kill();
    throw new InvalidOperationException("The dashboard ended without printing its link.");
}

static void CopyFolder(string from, string to)
{
    Directory.CreateDirectory(to);
    foreach (string file in Directory.EnumerateFiles(from)) {
        File.Copy(file, Path.Combine(to, Path.GetFileName(file)));
    }

    foreach (string folder in Directory.EnumerateDirectories(from)) {
        string name = Path.GetFileName(folder);
        if (name is not ("bin" or "obj")) {
            CopyFolder(folder, Path.Combine(to, name));
        }
    }
}

static void DeleteFolder(string folder)
{
    // A host that has just ended can hold its files for a moment.
    for (int attempt = 0; Directory.Exists(folder); attempt++) {
        try {
            Directory.Delete(folder, recursive: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 20) {
            Thread.Sleep(500);
        }
    }
}

internal sealed record Shot(string File, string Route, string? Theme, int Height, string? Open, string Ready)
{
    public int Width { get; init; } = 1200;

    public bool WholePage { get; init; }
}
