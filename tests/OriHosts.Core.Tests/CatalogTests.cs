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
