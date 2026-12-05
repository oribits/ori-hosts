using OriHosts.Catalog;
using OriHosts.Config;
using OriHosts.Platform;
using OriHosts.Ports;

namespace OriHosts.Core.Tests;

public class CatalogScannerTests
{
    [Fact]
    public void Projects_with_launch_settings_are_found_and_named()
    {
        using var temp = new TempFolder();
        temp.CreateFolder(Path.Combine("shop", ".git"));
        temp.WriteProject(Path.Combine("shop", "src", "Shop.Web"), "Shop.Web", "https://localhost:7462;http://localhost:7461");
        temp.CreateFolder(Path.Combine("billing", ".git"));
        temp.WriteProject(Path.Combine("billing", "src", "Api"), "Api", "http://*:7471");
        temp.WriteProject(Path.Combine("billing", "src", "Web"), "Web", "http://localhost:7481");
        // No launch settings: a library, not a host.
        temp.Write(Path.Combine("shop", "src", "Shop.Core", "Shop.Core.csproj"), "<Project />");
        // Skipped folders are never entered.
        temp.WriteProject(Path.Combine("shop", "node_modules", "Tool"), "Tool", "http://localhost:9999");
        temp.WriteProject(Path.Combine("shop", ".hidden", "Tool"), "Tool", "http://localhost:9998");

        IReadOnlyList<CatalogEntry> entries = CatalogScanner.Scan(new UserConfig { Roots = [temp.Root] }).Entries;

        Assert.Equal(["billing/Api", "billing/Web", "shop"], entries.Select(e => e.Name));
        CatalogEntry shop = entries.Single(e => e.Name == "shop");
        Assert.Equal("net10.0", shop.Framework);
        Assert.Equal([7462, 7461], shop.Ports);
        LaunchProfile profile = Assert.Single(shop.Profiles);   // the IIS Express profile is left out
        Assert.Equal("Development", profile.Environment);
        Assert.Equal([7471], entries.Single(e => e.Name == "billing/Api").Ports);
    }

    [Fact]
    public void Protected_folders_are_not_scanned_but_their_siblings_are()
    {
        using var temp = new TempFolder();
        temp.WriteProject(Path.Combine("shop-prod", "app"), "Shop.Web", "https://localhost:7462");
        temp.CreateFolder(Path.Combine("shop-prod-notes", ".git"));
        temp.WriteProject("shop-prod-notes", "Notes", "http://localhost:7491");
        var config = new UserConfig { Roots = [temp.Root] };
        config.Protected.Add(new ProtectedHostConfig { Name = "shop-prod", Path = temp.PathTo("shop-prod") });

        IReadOnlyList<CatalogEntry> entries = CatalogScanner.Scan(config).Entries;

        Assert.Equal("shop-prod-notes", Assert.Single(entries).Name);
    }

    [Fact]
    public void Repositories_with_the_same_name_are_told_apart_by_their_path()
    {
        using var temp = new TempFolder();
        temp.CreateFolder(Path.Combine("acme", "shop", ".git"));
        temp.WriteProject(Path.Combine("acme", "shop", "src"), "Shop.Web", "http://localhost:7401");
        temp.CreateFolder(Path.Combine("globex", "shop", ".git"));
        temp.WriteProject(Path.Combine("globex", "shop", "src"), "Shop.Web", "http://localhost:7411");

        IReadOnlyList<CatalogEntry> entries = CatalogScanner.Scan(new UserConfig { Roots = [temp.Root] }).Entries;

        Assert.Equal(["acme/shop", "globex/shop"], entries.Select(e => e.Name));
    }

    [Fact]
    public void The_framework_can_come_from_Directory_Build_props()
    {
        using var temp = new TempFolder();
        temp.CreateFolder(Path.Combine("shop", ".git"));
        temp.Write(
            Path.Combine("shop", "Directory.Build.props"),
            "<Project><PropertyGroup><TargetFramework>net11.0</TargetFramework></PropertyGroup></Project>");
        temp.Write(Path.Combine("shop", "src", "Properties", "launchSettings.json"), """{ "profiles": {} }""");
        temp.Write(Path.Combine("shop", "src", "Shop.Web.csproj"), "<Project />");

        Assert.Equal("net11.0", Assert.Single(CatalogScanner.Scan(new UserConfig { Roots = [temp.Root] }).Entries).Framework);
    }

    [Fact]
    public void The_store_scans_once_and_reads_the_cache_after()
    {
        using var temp = new TempFolder();
        temp.CreateFolder(Path.Combine("code", "shop", ".git"));
        temp.WriteProject(Path.Combine("code", "shop"), "Shop.Web", "http://localhost:7401");
        var config = new UserConfig { Roots = [temp.PathTo("code")] };
        string file = temp.PathTo("cache", "catalog.json");

        Assert.Null(new CatalogStore(file).Peek(config));
        Assert.Single(new CatalogStore(file).Get(config).Entries);

        temp.CreateFolder(Path.Combine("code", "billing", ".git"));
        temp.WriteProject(Path.Combine("code", "billing"), "Api", "http://localhost:7411");
        Assert.Single(new CatalogStore(file).Get(config).Entries);        // still the cache
        Assert.Equal(2, new CatalogStore(file).Refresh(config).Entries.Count);
    }

    /// <summary>A repository with a project at its root, and a worktree copy of it with a project the main checkout lacks.</summary>
    private static UserConfig Worktree(TempFolder temp)
    {
        temp.CreateFolder(Path.Combine("code", "shop", ".git"));
        temp.WriteProject(Path.Combine("code", "shop"), "Shop.Web", "http://localhost:7401");
        temp.Write(Path.Combine("code", "shop", ".claude", "worktrees", "fix-cart", ".git"), "gitdir: elsewhere");
        temp.WriteProject(Path.Combine("code", "shop", ".claude", "worktrees", "fix-cart"), "Shop.Web", "http://localhost:7421");
        temp.WriteProject(
            Path.Combine("code", "shop", ".claude", "worktrees", "fix-cart", "src", "Shop.Admin"),
            "Shop.Admin",
            "http://localhost:7431");
        return new UserConfig { Roots = [temp.PathTo("code")] };
    }

    [Fact]
    public void Inside_a_worktree_its_copies_are_in_the_catalog()
    {
        using var temp = new TempFolder();
        UserConfig config = Worktree(temp);
        string file = temp.PathTo("cache", "catalog.json");

        IReadOnlyList<CatalogEntry> inside =
            new CatalogStore(file, temp.PathTo("code", "shop", ".claude", "worktrees", "fix-cart")).Get(config).Entries;
        IReadOnlyList<CatalogEntry> outside = new CatalogStore(file, temp.PathTo("code", "shop")).Get(config).Entries;

        Assert.Equal(["shop", "shop@fix-cart"], inside.Select(e => e.Name));   // only what the main checkout has
        CatalogEntry copy = inside[1];
        Assert.Equal("fix-cart", copy.Worktree);
        Assert.Equal(temp.PathTo("code", "shop", ".claude", "worktrees", "fix-cart"), copy.Repo);
        Assert.Equal([7421], copy.Ports);
        Assert.Equal(["shop"], outside.Select(e => e.Name));
    }

    [Fact]
    public void Worktree_entries_never_reach_the_cache()
    {
        using var temp = new TempFolder();
        UserConfig config = Worktree(temp);
        string file = temp.PathTo("cache", "catalog.json");

        var store = new CatalogStore(file, temp.PathTo("code", "shop", ".claude", "worktrees", "fix-cart"));
        Assert.Equal(2, store.Refresh(config).Entries.Count);

        Assert.DoesNotContain("fix-cart", File.ReadAllText(file));
        Assert.Equal("shop", Assert.Single(new CatalogStore(file).Get(config).Entries).Name);
    }

    [Fact]
    public void A_worktree_project_the_main_checkout_lacks_is_named_like_the_main_checkout_would()
    {
        using var temp = new TempFolder();
        UserConfig config = Worktree(temp);
        CatalogEntry main = ProjectReader.Read(temp.PathTo("code", "shop", "Shop.Web.csproj")) with { Name = "shop" };
        CatalogEntry admin = ProjectReader.Read(
            temp.PathTo("code", "shop", ".claude", "worktrees", "fix-cart", "src", "Shop.Admin", "Shop.Admin.csproj"));

        Assert.Equal("shop/Shop.Admin@fix-cart", CatalogScanner.WorktreeName(admin, [main]));
        Assert.Equal(["shop", "shop/Shop.Admin@fix-cart"], CatalogScanner.Name([main, admin], config.Roots).Select(e => e.Name));
    }
}

public class PortAllocatorTests
{
    private static CatalogEntry Claiming(params int[] ports) => new() {
        Project = "X",
        ProjectFile = @"C:\Code\x\X.csproj",
        ProjectDir = @"C:\Code\x",
        Repo = @"C:\Code\x",
        RepoName = "x",
        Ports = ports,
    };

    [Fact]
    public void The_first_block_nobody_uses_is_offered()
    {
        var config = new UserConfig();
        config.Protected.Add(new ProtectedHostConfig { Name = "p", Ports = [7461] });
        config.Instances.Add(new InstanceConfig { Name = "i", Ports = [7472] });
        Listener[] listeners = [new(100, 7405, "127.0.0.1"), new(101, 7419, "::1")];

        IReadOnlyList<PortBlock> blocks = PortAllocator.FindFree(config, listeners, [Claiming(7422, 7441, 7452)], count: 2);

        Assert.Equal([7430, 7480], blocks.Select(b => b.First));
        Assert.Equal(7431, blocks[0].Http);
        Assert.Equal(7432, blocks[0].Https);
        Assert.Equal("https://localhost:7432;http://localhost:7431", blocks[0].ApplicationUrl);
    }

    [Fact]
    public void From_is_rounded_down_to_its_block() =>
        Assert.Equal(7500, PortAllocator.FindFree(new UserConfig(), [], [], from: 7507)[0].First);
}
