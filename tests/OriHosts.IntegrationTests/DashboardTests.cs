using System.Net;
using System.Text;
using OriHosts.Config;
using OriHosts.Core.Tests;
using OriHosts.Dashboard;
using OriHosts.Launch;
using OriHosts.Lifecycle;
using OriHosts.Logs;
using OriHosts.Platform;
using OriHosts.State;

namespace OriHosts.IntegrationTests;

/// <summary>
/// The dashboard served for real on a loopback port of its own, over a made-up machine: no real process is looked
/// at or touched.
/// </summary>
#pragma warning disable CA1001 // xunit disposes through IAsyncLifetime.DisposeAsync
public sealed class DashboardTests : IAsyncLifetime
{
    private readonly TempFolder _temp = new();
    private readonly FakeProcessInspector _processes = new();
    private readonly FakePortInspector _ports = new();
    private readonly FakeProcessKiller _killer = new();
    private readonly AppPaths _paths;
    private readonly UserConfig _config;
    private readonly HttpClient _client = new(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false, UseProxy = false });
    private DashboardServer _server = null!;
    private string _cookie = "";

    public DashboardTests()
    {
        _paths = AppPaths.UnderHome(_temp.PathTo("home"));
        _temp.CreateFolder(Path.Combine("code", "shop", ".git"));
        _temp.WriteProject(Path.Combine("code", "shop"), "Shop.Web", "http://localhost:7811");
        _temp.Write(Path.Combine("code", "shop", "bin", "Debug", "net11.0", "Shop.Web.runtimeconfig.json"), "{}");
        _temp.Write(Path.Combine("prod", "Shop.Web.runtimeconfig.json"), "{}");
        _temp.Write(
            Path.Combine("code", "shop", RepoConfig.FileName),
            """{ "hosts": { "web": { "project": "Shop.Web.csproj", "env": { "Shop__ApiKey": "made-up-key-123" } } } }""");

        _config = new UserConfig { Roots = [_temp.PathTo("code")] };
        _config.Protected.Add(new ProtectedHostConfig { Name = "shop-prod", Path = _temp.PathTo("prod"), Note = "Hands off." });
        UserConfigLoader.Save(_config, _paths.UserConfigFile);

        Run(41, _temp.PathTo("code", "shop", "bin", "Debug", "net11.0", "Shop.Web.exe"));
        Run(42, _temp.PathTo("prod", "Shop.Web.exe"));
    }

    private void Run(int pid, string app)
    {
        _processes.Add(pid, app, Path.GetFileName(app));
        _killer.Running.Add(pid);
    }

    public async Task InitializeAsync()
    {
        _server = new DashboardServer(
            () => new HostWorkspace(_paths, _processes, _ports, new FakeCommandRunner(), _killer),
            workspace => new HostLifecycle(workspace, new NoSpawner(), new SelfCommand("orihosts", [])),
            port: 0);
        await _server.StartAsync();

        using HttpResponseMessage entry = await _client.GetAsync(_server.EntryLink);
        Assert.Equal(HttpStatusCode.Redirect, entry.StatusCode);
        string set = Assert.Single(entry.Headers.GetValues("Set-Cookie"));
        Assert.Contains("httponly", set, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", set, StringComparison.OrdinalIgnoreCase);
        _cookie = set.Split(';')[0];
    }

    public async Task DisposeAsync()
    {
        await _server.DisposeAsync();
        _client.Dispose();
        _temp.Dispose();
    }

    private HttpRequestMessage Request(
        HttpMethod method,
        string path,
        bool cookie = true,
        string? origin = "",
        bool header = true,
        string? body = null)
    {
        var request = new HttpRequestMessage(method, _server.Address + path);
        if (cookie) {
            request.Headers.Add("Cookie", _cookie);
        }

        if (method != HttpMethod.Get) {
            if (origin is not null) {
                request.Headers.Add("Origin", origin.Length == 0 ? _server.Address : origin);
            }

            if (header) {
                request.Headers.Add(DashboardSecurity.ActionHeader, "1");
            }

            request.Content = new StringContent(body ?? "{}", Encoding.UTF8, "application/json");
        }

        return request;
    }

    private async Task<(HttpStatusCode Status, string Body)> SendAsync(HttpRequestMessage request)
    {
        using (request) {
            using HttpResponseMessage response = await _client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
    }

    [Fact]
    public async Task The_entry_link_works_once_and_its_token_is_not_the_cookie()
    {
        string token = _server.EntryLink.Split("token=")[1];
        Assert.DoesNotContain(token, _cookie);

        // Found later in a history or a terminal, the link opens nothing.
        (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Get, $"/?token={token}", cookie: false));
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Contains("already used", body);

        HttpRequestMessage forged = Request(HttpMethod.Get, "/api/state", cookie: false);
        forged.Headers.Add("Cookie", _cookie.Split('=')[0] + "=" + token);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(forged)).Status);

        // The browser that used it may open it again: it is signed in already.
        Assert.Equal(HttpStatusCode.Redirect, (await SendAsync(Request(HttpMethod.Get, $"/?token={token}"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Request(HttpMethod.Get, "/api/state"))).Status);
    }

    [Fact]
    public async Task Nothing_is_served_without_the_cookie_from_the_entry_link()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(Request(HttpMethod.Get, "/", cookie: false))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(Request(HttpMethod.Get, "/api/state", cookie: false))).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(Request(HttpMethod.Get, "/?token=0000", cookie: false))).Status);
    }

    [Fact]
    public async Task A_request_that_names_another_machine_is_refused()
    {
        HttpRequestMessage request = Request(HttpMethod.Get, "/api/state");
        request.Headers.Host = $"dashboard.example:{_server.Port}";

        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(request)).Status);
    }

    [Fact]
    public async Task The_page_is_served_with_a_policy_that_allows_only_its_own_files()
    {
        using HttpResponseMessage response = await _client.SendAsync(Request(HttpMethod.Get, "/"));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.StartsWith("default-src 'self'", Assert.Single(response.Headers.GetValues("Content-Security-Policy")));
        string page = await response.Content.ReadAsStringAsync();
        Assert.Contains("/app.js", page);
        // Nothing fetched from elsewhere: no script, image or stylesheet from another site. A link to the docs is fine.
        Assert.DoesNotMatch("""src="https?://""", page);
        Assert.DoesNotMatch("""<link[^>]+href="https?://""", page);
        Assert.Contains("""href="https://oribits.github.io/ori-hosts/" target="_blank" rel="noreferrer""", page);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Request(HttpMethod.Get, "/app.js"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Request(HttpMethod.Get, "/app.css"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Request(HttpMethod.Get, "/theme.js"))).Status);
    }

    [Fact]
    public async Task The_state_lists_hosts_projects_and_repositories()
    {
        (HttpStatusCode status, string? body) = await SendAsync(Request(HttpMethod.Get, "/api/state"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"name\":\"shop\"", body);
        Assert.Contains("\"name\":\"shop-prod\"", body);
        Assert.Contains("\"key\":\"web\"", body);
        Assert.Contains("\"allowForce\":false", body);
    }

    [Fact]
    public async Task A_host_started_and_not_up_yet_is_listed_as_pending()
    {
        // acme, started by orihosts: its supervisor (90) and the dotnet run under it (91), which still builds.
        _temp.CreateFolder(Path.Combine("code", "acme", ".git"));
        string project = _temp.WriteProject(Path.Combine("code", "acme"), "Acme.Api", "http://localhost:7901");
        _processes.Add(90, _temp.PathTo("tools", "orihosts.exe"));
        _processes.Add(91, _temp.PathTo("sdk", "dotnet.exe"), $"dotnet run --project {project}", parent: 90);
        _killer.Running.UnionWith([90, 91]);
        new RunStateStore(_paths.StateDir).Save(new RunState {
            Id = RunStateStore.IdFor("acme"),
            Name = "acme",
            Project = project,
            WorkingDirectory = Path.GetDirectoryName(project)!,
            Log = Path.Combine(_paths.LogDir, "acme.log"),
            ErrorLog = Path.Combine(_paths.LogDir, "acme.err.log"),
            SupervisorPid = 90,
            ChildPid = 91,
        });

        (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Get, "/api/hosts"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"pid\":91,", body);
        Assert.Contains("\"status\":\"building\"", body);
        Assert.Contains("\"pending\":true", body);
        Assert.DoesNotContain("\"watch\"", body);   // a dotnet run has no watch phase
    }

    [Fact]
    public async Task A_host_started_from_the_page_that_ends_at_once_is_reported_under_activity()
    {
        // NoSpawner's supervisor (pid 1) is not running: the host has ended before it started.
        string project = _temp.WriteProject(Path.Combine("code", "shop", "admin"), "Shop.Admin", "http://localhost:7821");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(Request(HttpMethod.Post, "/api/catalog/scan"))).Status);
        string body = $$"""{ "name": {{System.Text.Json.JsonSerializer.Serialize(project)}} }""";
        Assert.Equal(HttpStatusCode.Accepted, (await SendAsync(Request(HttpMethod.Post, "/api/hosts/start", body: body))).Status);

        string state = "";
        for (int i = 0; i < 50 && !state.Contains("without starting", StringComparison.Ordinal); i++) {
            await Task.Delay(100);
            state = (await SendAsync(Request(HttpMethod.Get, "/api/state"))).Body;
        }

        Assert.Contains("\"level\":\"error\",\"message\":\"shop/Shop.Admin stopped after", state);
    }

    [Fact]
    public async Task Changes_need_a_post_from_the_dashboard_s_own_page()
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(Request(HttpMethod.Post, "/api/hosts/41/stop", header: false))).Status);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendAsync(Request(HttpMethod.Post, "/api/hosts/41/stop", origin: "http://dashboard.example"))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(Request(HttpMethod.Post, "/api/hosts/41/stop", origin: null))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(Request(HttpMethod.Put, "/api/hosts/41/stop"))).Status);
        Assert.Empty(_killer.Killed);

        (HttpStatusCode status, string? body) = await SendAsync(Request(HttpMethod.Post, "/api/hosts/41/stop"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Stopped shop", body);
        Assert.Contains(41, _killer.Killed);
    }

    [Fact]
    public async Task A_protected_host_is_left_alone_unless_the_user_config_allows_it()
    {
        (HttpStatusCode status, string? body) = await SendAsync(
            Request(HttpMethod.Post, "/api/hosts/42/stop", body: """{ "force": true }"""));

        Assert.Equal(HttpStatusCode.Conflict, status);
        Assert.Contains("allowForce", body);
        Assert.Empty(_killer.Killed);

        _config.Dashboard.AllowForce = true;
        UserConfigLoader.Save(_config, _paths.UserConfigFile);

        Assert.Equal(
            HttpStatusCode.Conflict,
            (await SendAsync(Request(HttpMethod.Post, "/api/hosts/42/stop"))).Status);   // allowed, but not asked for
        Assert.Equal(
            HttpStatusCode.OK,
            (await SendAsync(Request(HttpMethod.Post, "/api/hosts/42/stop", body: """{ "force": true }"""))).Status);
        Assert.Contains(42, _killer.Killed);
    }

    [Fact]
    public async Task What_is_asked_for_and_not_there_is_an_answer_not_a_crash()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(Request(HttpMethod.Post, "/api/hosts/999/stop"))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await SendAsync(Request(HttpMethod.Post, "/api/hosts/start", body: "not json"))).Status);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsync(Request(HttpMethod.Post, "/api/hosts/start", body: """{ "name": "nothing-like-it" }"""))).Status);
    }

    [Fact]
    public async Task The_config_page_masks_what_looks_like_a_secret()
    {
        (HttpStatusCode status, string? body) = await SendAsync(Request(HttpMethod.Get, "/api/config"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Shop__ApiKey", body);
        Assert.DoesNotContain("made-up-key-123", body);
    }

    [Fact]
    public async Task The_ports_say_which_listeners_belong_to_dotnet()
    {
        _processes.Add(50, _temp.PathTo("tools", "sqlservr.exe"), "sqlservr.exe");
        _processes.Add(51, _temp.PathTo("sdk", "dotnet.exe"), "dotnet.exe");
        _ports.Open.Add(new Listener(41, 7811, "127.0.0.1"));
        _ports.Open.Add(new Listener(50, 1433, "127.0.0.1"));
        _ports.Open.Add(new Listener(51, 54321, "127.0.0.1"));

        (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Get, "/api/ports"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"port\":7811,\"address\":\"127.0.0.1\",\"pid\":41", body);
        Assert.Matches("\"port\":7811[^}]*\"dotNet\":true", body);
        Assert.Matches("\"port\":1433[^}]*\"dotNet\":false", body);
        Assert.Matches("\"port\":54321[^}]*\"dotNet\":true", body);
    }

    [Fact]
    public async Task The_doctor_counts_the_hosts_the_list_shows_and_says_how_many_run_elsewhere()
    {
        _temp.Write(Path.Combine("elsewhere", "Other.Web.runtimeconfig.json"), "{}");
        Run(43, _temp.PathTo("elsewhere", "Other.Web.exe"));
        _ports.Open.Add(new Listener(43, 7999, "127.0.0.1"));

        (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Get, "/api/doctor"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("2 running, 1 project in the catalog. 1 more outside the roots", body);
    }

    [Fact]
    public async Task The_other_pages_answer()
    {
        foreach (string? path in new[] {
            "/api/version",
            "/api/hosts",
            "/api/hosts/41",
            "/api/catalog",
            "/api/ports",
            "/api/doctor",
            "/api/logs?name=shop",
        }) {
            Assert.Equal(HttpStatusCode.OK, (await SendAsync(Request(HttpMethod.Get, path))).Status);
        }
    }

    [Fact]
    public async Task Stop_all_stops_every_host_but_the_protected_ones()
    {
        (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Post, "/api/hosts/stop-all"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("Stopped 1 host.", body);
        Assert.Contains("Kept 1 protected host.", body);
        Assert.Contains(41, _killer.Killed);
        Assert.DoesNotContain(42, _killer.Killed);
    }

    [Fact]
    public async Task A_project_page_tells_what_info_does_and_an_unknown_project_is_not_found()
    {
        (_, string catalog) = await SendAsync(Request(HttpMethod.Get, "/api/catalog"));
        string project = System.Text.Json.JsonElement.Parse(catalog)[0].GetProperty("project").GetString()!;

        (HttpStatusCode status, string body) =
            await SendAsync(Request(HttpMethod.Get, $"/api/projects?project={Uri.EscapeDataString(project)}"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"name\":\"shop\"", body);
        Assert.Contains("\"runningPids\":[41]", body);
        string nowhere = Uri.EscapeDataString(_temp.PathTo("nowhere.csproj"));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(Request(HttpMethod.Get, $"/api/projects?project={nowhere}"))).Status);
    }

    [Fact]
    public async Task Tidy_free_ports_and_build_answer()
    {
        (HttpStatusCode tidy, string said) = await SendAsync(Request(HttpMethod.Post, "/api/tidy"));
        Assert.Equal(HttpStatusCode.OK, tidy);
        Assert.Contains("No build server was running.", said);

        (HttpStatusCode free, string blocks) = await SendAsync(Request(HttpMethod.Get, "/api/ports/free"));
        Assert.Equal(HttpStatusCode.OK, free);
        Assert.Contains("\"applicationUrl\":\"https://localhost:", blocks);

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await SendAsync(Request(HttpMethod.Post, "/api/repos/build", body: """{ "file": "nowhere/orihosts.json" }"""))).Status);
    }

    [Fact]
    public async Task A_log_says_which_kinds_of_log_the_host_has()
    {
        (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Get, "/api/logs?name=shop"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"sources\":[", body);
    }

    [Fact]
    public async Task The_log_endpoints_return_lines_without_their_times()
    {
        Directory.CreateDirectory(_paths.LogDir);
        string stamp = LogLine.Stamp(DateTimeOffset.UtcNow);
        File.WriteAllLines(
            Path.Combine(_paths.LogDir, RunStateStore.IdFor("shop") + ".log"),
            [stamp + "orihosts: start shop", stamp + "info: Shop.Web started"]);

        (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Get, "/api/logs?name=shop"));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"lines\":[\"orihosts: start shop\",\"info: Shop.Web started\"]", body);
        Assert.DoesNotContain(stamp.Trim(), body);

        // The stream sends what is written after it began, without times as well.
        using HttpRequestMessage request = Request(HttpMethod.Get, "/api/logs/stream?name=shop");
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        Task<HttpResponseMessage> sending = _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        while (!sending.IsCompleted) {
            // The headers go out with the first line sent: write until one is.
            File.AppendAllLines(Path.Combine(_paths.LogDir, RunStateStore.IdFor("shop") + ".log"), [stamp + "info: a new line"]);
            await Task.WhenAny(sending, Task.Delay(300, limit.Token));
        }

        using HttpResponseMessage response = await sending;
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(limit.Token));
        string? line;
        do {
            line = await reader.ReadLineAsync(limit.Token);
        }
        while (line is not null && !line.StartsWith("data:", StringComparison.Ordinal));

        Assert.Equal("data: \"info: a new line\"", line);
    }

    [Fact]
    public async Task An_app_s_own_log_keeps_the_times_it_wrote()
    {
        _temp.Write(
            Path.Combine("code", "shop", "App_Data", "logs", "shop-20261205.log"),
            "2026-12-05T10:00:00.000Z info: Shop.Web started\n");

        (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Get, "/api/logs?name=shop&source=app"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Contains("\"lines\":[\"2026-12-05T10:00:00.000Z info: Shop.Web started\"]", body);
    }

    [Fact]
    public async Task The_log_of_a_host_the_catalog_names_otherwise_since_it_started_is_its_run_s_by_either_name()
    {
        // shop's app (41), started by path as Shop.Web under its supervisor (90) and dotnet run (91), before the
        // catalog named the project shop.
        string project = _temp.PathTo("code", "shop", "Shop.Web.csproj");
        _processes.Add(90, _temp.PathTo("tools", "orihosts.exe"));
        _processes.Add(91, _temp.PathTo("sdk", "dotnet.exe"), $"dotnet run --project {project}", parent: 90);
        _processes.Add(41, _temp.PathTo("code", "shop", "bin", "Debug", "net11.0", "Shop.Web.exe"), "Shop.Web.exe", parent: 91);
        _killer.Running.UnionWith([90, 91]);
        string id = RunStateStore.IdFor("Shop.Web");
        string log = Path.Combine(_paths.LogDir, id + ".log");
        new RunStateStore(_paths.StateDir).Save(new RunState {
            Id = id,
            Name = "Shop.Web",
            Project = project,
            WorkingDirectory = Path.GetDirectoryName(project)!,
            Log = log,
            ErrorLog = Path.Combine(_paths.LogDir, id + ".err.log"),
            SupervisorPid = 90,
            ChildPid = 91,
        });
        Directory.CreateDirectory(_paths.LogDir);
        File.WriteAllLines(log, [LogLine.Stamp(DateTimeOffset.UtcNow) + "info: Shop.Web started"]);
        string file = System.Text.Json.JsonSerializer.Serialize(log);

        foreach (string name in new[] { "Shop.Web", "shop" }) {
            (HttpStatusCode status, string body) = await SendAsync(Request(HttpMethod.Get, $"/api/logs?name={Uri.EscapeDataString(name)}"));
            Assert.Equal(HttpStatusCode.OK, status);
            Assert.Contains($"\"file\":{file}", body);
            Assert.Contains("\"lines\":[\"info: Shop.Web started\"]", body);
        }

        // The project page lists it too.
        (_, string page) = await SendAsync(Request(HttpMethod.Get, $"/api/projects?project={Uri.EscapeDataString(project)}"));
        Assert.Contains($"\"path\":{file}", page);
    }

    private sealed class NoSpawner : IDetachedSpawner
    {
        public int Spawn(string file, IReadOnlyList<string> arguments, string workingDirectory, bool userEnvironment) => 1;
    }
}
