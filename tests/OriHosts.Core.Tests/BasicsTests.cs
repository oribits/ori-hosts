using OriHosts.Discovery;
using OriHosts.Io;
using OriHosts.Naming;
using OriHosts.Net;
using OriHosts.Security;
using OriHosts.Tools;

namespace OriHosts.Core.Tests;

public class PathUtilTests
{
    [Theory]
    [InlineData(@"C:\Code\shop\src\App.dll", @"C:\Code\shop", true)]
    [InlineData(@"C:\Code\shop-old\App.dll", @"C:\Code\shop", false)]   // a sibling with the same prefix is not inside
    [InlineData(@"C:\Code\shop", @"C:\Code\shop", false)]
    [InlineData(@"C:\Code\shop\App.dll", @"C:\Code\shop\", true)]
    [InlineData(@"C:\Code\[draft]\x\App.dll", @"C:\Code\[draft]", true)]   // brackets are plain characters
    [InlineData(@"C:\Code\SHOP\App.dll", @"c:\code\shop", true)]
    public void IsUnder_compares_whole_folder_names(string path, string directory, bool expected)
    {
        if (!OperatingSystem.IsWindows()) {
            return;
        }

        Assert.Equal(expected, PathUtil.IsUnder(path, directory));
    }

    [Fact]
    public void FindRepoRoot_stops_at_the_folder_holding_git()
    {
        using var temp = new TempFolder();
        temp.CreateFolder(Path.Combine("repo", ".git"));
        string deep = temp.CreateFolder(Path.Combine("repo", "src", "App"));

        Assert.Equal(temp.PathTo("repo"), PathUtil.FindRepoRoot(deep));
    }
}

public class UrlPortsTests
{
    [Theory]
    [InlineData("https://localhost:7462", 7462)]
    [InlineData("http://*:5000", 5000)]
    [InlineData("http://+:5001/", 5001)]
    [InlineData("http://0.0.0.0:5002", 5002)]
    [InlineData("http://[::]:5003", 5003)]
    [InlineData("https://localhost", 443)]
    public void PortOf_reads_every_address_form(string url, int expected) =>
        Assert.Equal(expected, UrlPorts.PortOf(url));

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("ftp://localhost:21")]
    public void PortOf_is_null_for_what_is_not_http(string url) => Assert.Null(UrlPorts.PortOf(url));

    [Theory]
    [InlineData("https://localhost:7462", true)]
    [InlineData("http://127.0.0.1:5000", true)]
    [InlineData("http://*:5000", true)]
    [InlineData("https://example.test:443", false)]
    public void IsLoopback_accepts_only_this_machine(string url, bool expected) =>
        Assert.Equal(expected, UrlPorts.IsLoopback(url));

    [Fact]
    public void Split_separates_an_applicationUrl() =>
        Assert.Equal(["https://localhost:7462", "http://localhost:7461"], UrlPorts.Split("https://localhost:7462; http://localhost:7461"));
}

public class NameMatcherTests
{
    private static readonly string[] Names = ["shop", "shop-prod", "shop@fix-cart", "billing/Api", "billing/Web"];

    private static IReadOnlyList<string> Select(string name, params string[] known) =>
        NameMatcher.Select(Names, name, n => n, known);

    [Fact]
    public void Exact_match_wins_over_prefix() => Assert.Equal(["shop"], Select("shop"));

    [Fact]
    public void Prefix_then_substring() =>
        Assert.Equal(["billing/Api", "billing/Web"], Select("bill"));

    [Fact]
    public void Substring_when_nothing_starts_with_it() => Assert.Equal(["billing/Web"], Select("web"));

    [Fact]
    public void A_known_name_takes_its_worktree_copies_but_not_longer_names() =>
        Assert.Equal(["shop", "shop@fix-cart"], Select("shop", "shop", "shop-prod"));

    [Fact]
    public void A_known_name_takes_what_belongs_to_it()
    {
        (string Name, string? Owner)[] hosts = [("shop-test", "shop"), ("billing/Api", "billing/Api")];
        IReadOnlyList<(string Name, string? Owner)> found = NameMatcher.Select(hosts, "shop", h => h.Name, ["shop"], h => h.Owner);
        Assert.Equal("shop-test", Assert.Single(found).Name);
    }

    [Fact]
    public void Nothing_matches_nothing() => Assert.Empty(Select("payroll"));
}

public class RedactorTests
{
    // Every value below is made up.
    [Theory]
    [InlineData("app.exe --password hunter2 --port 5000", "hunter2")]
    [InlineData("app.exe --api-key=abc123def", "abc123def")]
    [InlineData("dotnet App.dll --connection \"Server=.;Database=Shop;Password=p@ss;\"", "p@ss")]
    [InlineData("Server=.;Database=Shop;User Id=sa;Pwd=letmein;", "letmein")]
    [InlineData("DefaultEndpointsProtocol=https;AccountName=acme;AccountKey=QUJDREVGRw==;", "QUJDREVGRw==")]
    [InlineData("set SHOP_API_TOKEN=tok_12345&& app.exe", "tok_12345")]
    [InlineData("Shop__ClientSecret=s3cr3t app.exe", "s3cr3t")]
    [InlineData("git clone https://builder:pa55word@example.test/repo.git", "pa55word")]
    [InlineData("Authorization: Bearer abcdefghijklmnop1234", "abcdefghijklmnop1234")]
    [InlineData("Authorization: Bearer abcd1234", "abcd1234")]
    [InlineData("""{ "user": "sa", "password": "hunter2!", "port": 5000 }""", "hunter2!")]
    [InlineData("""{"ConnectionString":"Server=.;Database=Shop;User Id=sa"}""", "User Id=sa")]
    [InlineData("Shop__Credential=cr3dent1al app.exe", "cr3dent1al")]
    [InlineData("token eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.c2lnbmF0dXJl here", "eyJhbGciOiJIUzI1NiJ9")]
    public void Secrets_are_masked(string text, string secret)
    {
        string redacted = Redactor.Redact(text).Value;

        Assert.DoesNotContain(secret, redacted);
        Assert.Contains(Redactor.Mask, redacted);
    }

    [Theory]
    [InlineData(@"dotnet run --project C:\Code\Acme\shop\src\Shop.Web\Shop.Web.csproj --launch-profile https")]
    [InlineData(@"""C:\Program Files\dotnet\dotnet.exe"" C:\Code\Acme\shop\bin\Debug\net11.0\Shop.Web.dll --urls http://localhost:5000")]
    [InlineData("Server=.;Database=ShopDev;Trusted_Connection=True;")]
    [InlineData("""{ "name": "shop", "tokens": 5, "path": "C:\\Code" }""")]
    public void Ordinary_text_is_left_alone(string text) => Assert.Equal(text, Redactor.Redact(text).Value);

    [Fact]
    public void Null_becomes_empty() => Assert.Equal("", Redactor.Redact(null).Value);

    [Theory]
    [InlineData("Shop__ApiKey", true)]
    [InlineData("SHOP_API_TOKEN", true)]
    [InlineData("ConnectionStrings__Default", true)]
    [InlineData("ASPNETCORE_ENVIRONMENT", false)]
    [InlineData("Shop__Greeting", false)]
    public void Secret_names_are_recognised(string name, bool expected) =>
        Assert.Equal(expected, Redactor.IsSecretName(name));
}

public class BuildDiagnosticsTests
{
    [Fact]
    public void A_compiler_error_gives_its_file_line_column_code_and_project()
    {
        BuildDiagnostic error = Assert.Single(BuildDiagnostics.Parse(
            [@"D:\x\Shop.Web\Program.cs(12,34): error CS1002: ; expected [D:\x\Shop.Web\Shop.Web.csproj]"]));

        Assert.Equal(
            new BuildDiagnostic(@"D:\x\Shop.Web\Program.cs", 12, 34, "error", "CS1002", "; expected", @"D:\x\Shop.Web\Shop.Web.csproj"),
            error);
        Assert.Equal(@"D:\x\Shop.Web\Program.cs(12,34): error CS1002: ; expected [D:\x\Shop.Web\Shop.Web.csproj]", error.ToString());
    }

    [Fact]
    public void A_position_with_a_line_only_has_no_column()
    {
        BuildDiagnostic error = Assert.Single(BuildDiagnostics.Parse(
            [@"  1>D:\x\Shop.Web\Pages\Index.cshtml(7): error RZ1006: The code block is missing a closing ""}"" character."]));

        Assert.Equal(@"D:\x\Shop.Web\Pages\Index.cshtml", error.File);
        Assert.Equal(7, error.Line);
        Assert.Null(error.Column);
        Assert.Equal("RZ1006", error.Code);
        Assert.Null(error.Project);
    }

    [Fact]
    public void A_tool_s_own_error_has_no_file()
    {
        BuildDiagnostic error = Assert.Single(BuildDiagnostics.Parse(["MSBUILD : error MSB1009: Project file does not exist."]));

        Assert.Equal(new BuildDiagnostic(null, null, null, "error", "MSB1009", "Project file does not exist.", null), error);
    }

    [Fact]
    public void A_diagnostic_repeated_in_the_summary_is_given_once_in_first_seen_order()
    {
        string[] lines = [
            @"D:\x\Shop.Web\Program.cs(3,1): error CS0246: The type 'Acme' could not be found [D:\x\Shop.Web\Shop.Web.csproj]",
            @"D:\x\Shop.Web\Cart.cs(9,5): error CS1002: ; expected [D:\x\Shop.Web\Shop.Web.csproj]",
            "",
            "Build FAILED.",
            "",
            @"    D:\x\Shop.Web\Program.cs(3,1): error CS0246: The type 'Acme' could not be found [D:\x\Shop.Web\Shop.Web.csproj]",
            @"    D:\x\Shop.Web\Cart.cs(9,5): error CS1002: ; expected [D:\x\Shop.Web\Shop.Web.csproj]",
            "    0 Warning(s)",
            "    2 Error(s)",
        ];

        Assert.Equal(["CS0246", "CS1002"], BuildDiagnostics.Parse(lines).Select(d => d.Code));
    }

    [Fact]
    public void Warnings_are_told_apart_from_errors()
    {
        string[] lines = [
            @"D:\x\Shop.Web\Cart.cs(4,13): warning CS0168: The variable 'e' is declared but never used [D:\x\Shop.Web\Shop.Web.csproj]",
            @"D:\x\Shop.Web\Cart.cs(9,5): error CS1002: ; expected [D:\x\Shop.Web\Shop.Web.csproj]",
        ];

        Assert.Equal(["warning", "error"], BuildDiagnostics.Parse(lines).Select(d => d.Severity));
        Assert.Equal("CS1002", Assert.Single(BuildDiagnostics.Errors(lines)).Code);
    }

    [Theory]
    [InlineData("Build succeeded.")]
    [InlineData("    2 Error(s)")]
    [InlineData("  Shop.Web -> D:\\x\\Shop.Web\\bin\\Debug\\net11.0\\Shop.Web.dll")]
    [InlineData("info: Shop.Web[0] the error: nothing went wrong")]
    [InlineData("The log said: error CS1002: but it is a sentence")]
    [InlineData("")]
    public void Lines_that_are_no_diagnostic_are_ignored(string line) => Assert.Empty(BuildDiagnostics.Parse([line]));

    [Fact]
    public void A_message_in_brackets_that_names_no_project_keeps_them()
    {
        BuildDiagnostic error =
            Assert.Single(BuildDiagnostics.Parse([@"D:\x\Cart.cs(1,2): error CS0246: The type [Basket] was not found"]));

        Assert.Equal(("The type [Basket] was not found", null), (error.Message, error.Project));
    }

    [Fact]
    public void Long_lines_of_white_space_and_hostile_lines_are_read_in_a_moment()
    {
        // Each of these took from seconds to hours with the pattern before: 2,000 spaces alone took 12 seconds.
        string[] lines = [
            new string(' ', 50_000),
            new string('\t', 50_000),
            string.Concat(Enumerable.Repeat(" \t", 25_000)),
            new string(' ', 50_000) + "x:",
            new string(' ', 50_000) + "a: error X1: " + new string(' ', 50_000) + "y",
            string.Concat(Enumerable.Repeat(": ", 500_000)),
            new string('x', 1_000_000),
            "a(1,2): error CS1: " + string.Concat(Enumerable.Repeat(" [x", 50_000)) + "]",
        ];
        var clock = System.Diagnostics.Stopwatch.StartNew();

        foreach (string line in lines) {
            BuildDiagnostics.Parse([line]);
        }

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2), $"it took {clock.Elapsed}");
    }
}

public class WorktreeLocationTests
{
    [Theory]
    [InlineData(@"C:\Code\shop\.claude\worktrees\fix-cart\src\Shop.Web")]
    [InlineData(@"C:\Code\shop\.Claude\Worktrees\fix-cart\src\Shop.Web")]
    [InlineData(@"C:\Code\shop\.CLAUDE\WORKTREES\fix-cart\src\Shop.Web")]
    public void A_worktree_path_is_read_whatever_its_case(string path)
    {
        Assert.True(WorktreeLocation.TryParse(path, out string repo, out string tree, out string rest));
        Assert.Equal((@"C:\Code\shop", "fix-cart", @"src\Shop.Web"), (repo, tree, rest));
    }
}

/// <summary>A test that needs the local deny-list. Without the file it is reported as skipped, not as passed.</summary>
public sealed class DenyListFactAttribute : FactAttribute
{
    public const string FileName = "fixture-denylist.local.txt";

    public DenyListFactAttribute()
    {
        if (Root() is not { } root || !File.Exists(Path.Combine(root.FullName, "tests", FileName))) {
            Skip = $"skipped: no deny-list (tests/{FileName} is not on this machine), so nothing was checked.";
        }
    }

    public static DirectoryInfo? Root()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "OriHosts.slnx"))) {
            root = root.Parent;
        }

        return root;
    }
}

public class HygieneTests
{
    /// <summary>
    /// Nothing committed may name a real project, client, path or database. The words to look for are themselves
    /// private, so they live in a git-ignored file, one per line; without that file the test is skipped and says so.
    /// </summary>
    [DenyListFact]
    public void Committed_files_hold_none_of_the_words_on_the_local_deny_list()
    {
        DirectoryInfo? root = DenyListFactAttribute.Root();
        Assert.NotNull(root);
        string list = Path.Combine(root.FullName, "tests", DenyListFactAttribute.FileName);

        var words = File.ReadAllLines(list).Select(l => l.Trim()).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList();
        string[] skipped = ["bin", "obj", ".git", ".vs", "artifacts", "legacy", "node_modules"];
        var found = new List<string>();
        var folders = new Stack<string>([root.FullName]);
        while (folders.Count > 0) {
            string folder = folders.Pop();
            foreach (string? sub in Directory.GetDirectories(folder)
                .Where(d => !skipped.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))) {
                folders.Push(sub);
            }

            foreach (string? file in Directory.GetFiles(folder).Where(f => !f.EndsWith(".local.txt", StringComparison.OrdinalIgnoreCase))) {
                string text = File.ReadAllText(file);
                found.AddRange(words
                    .Where(w => text.Contains(w, StringComparison.OrdinalIgnoreCase))
                    .Select(_ => Path.GetRelativePath(root.FullName, file)));
            }
        }

        // The files are named; the words are not, so a failure does not print them.
        Assert.True(found.Count == 0, $"Words from the deny-list are in: {string.Join(", ", found.Distinct())}");
    }
}
