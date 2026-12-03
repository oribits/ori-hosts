using OriHosts.Config;

namespace OriHosts.Core.Tests;

public class UserConfigLoaderTests
{
    [Fact]
    public void A_missing_file_gives_the_defaults()
    {
        using var temp = new TempFolder();

        UserConfig config = UserConfigLoader.Load(temp.PathTo("config.json"));

        Assert.Empty(config.Roots);
        Assert.Equal(7400, config.Ports.From);
        Assert.Equal(1500, config.Health.TimeoutMs);
        Assert.Contains("bin", config.SkipDirs);
    }

    [Fact]
    public void Comments_trailing_commas_and_schema_are_accepted()
    {
        UserConfig config = UserConfigLoader.Parse(
            """
            {
              "$schema": "./orihosts.user.schema.json",
              "version": 1,
              // where the code lives
              "roots": [ "C:\\Code", ],
              "protected": [
                { "name": "shop-prod", "path": "C:\\Code\\Acme\\shop-prod", "ports": [ 7461, 7462 ],
                  "urls": [ "https://localhost:7462" ],
                  "guards": [ { "type": "orchard-tenants", "database": "SHOP_PROD" } ] }
              ],
            }
            """,
            "test");

        Assert.Equal([@"C:\Code"], config.Roots);
        Assert.Equal("SHOP_PROD", Assert.Single(Assert.Single(config.Protected).Guards).Database);
    }

    [Fact]
    public void An_unknown_key_is_an_error_that_says_where()
    {
        ConfigException error = Assert.Throws<ConfigException>(() => UserConfigLoader.Parse(
            """
            {
              "version": 1,
              "rots": [ "C:\\Code" ]
            }
            """,
            "config.json"));

        Assert.Contains("config.json", error.Message);
        Assert.Contains("line 3", error.Message);
        Assert.Contains("rots", error.Message);
    }

    [Theory]
    [InlineData("""{ "version": 2 }""", "newer")]
    [InlineData("""{ "ignore": [ "(" ] }""", "regular expression")]
    [InlineData("""{ "protected": [ { "name": "a", "path": "C:\\x", "urls": [ "https://example.test" ] } ] }""", "not a localhost address")]
    [InlineData("""{ "protected": [ { "name": "a" } ] }""", "path or ports")]
    [InlineData("""{ "protected": [ { "name": "a", "path": "C:\\x", "guards": [ { "type": "magic" } ] } ] }""", "unknown guard type")]
    [InlineData(
        """{ "protected": [ { "name": "a", "path": "C:\\x" } ], "instances": [ { "name": "a", "ports": [ 1 ] } ] }""",
        "used twice")]
    [InlineData("""{ "instances": [ { "name": "a" } ] }""", "at least one port")]
    public void Invalid_settings_are_refused(string json, string expected)
    {
        ConfigException error = Assert.Throws<ConfigException>(() => UserConfigLoader.Parse(json, "test"));

        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void What_is_saved_loads_back_the_same()
    {
        using var temp = new TempFolder();
        string file = temp.PathTo("config", "config.json");
        var config = new UserConfig { Roots = [@"C:\Code"] };
        config.Instances.Add(new InstanceConfig { Name = "shop-test", Ports = [7472] });

        UserConfigLoader.Save(config, file);
        UserConfig loaded = UserConfigLoader.Load(file);

        Assert.Equal(config.Roots, loaded.Roots);
        Assert.Equal("shop-test", Assert.Single(loaded.Instances).Name);
    }
}

public class HostsJsonImporterTests
{
    private const string Old =
        """
        {
          "$comment": "made-up example of the PowerShell module's file",
          "roots": [ "C:\\Code" ],
          "skipDirs": [ "bin", "obj" ],
          "ignore": [ "testhost" ],
          "protected": [
            { "name": "shop-prod", "path": "C:\\Code\\Acme\\shop-prod", "ports": [ 7461, 7462 ],
              "urls": [ "https://localhost:7462" ],
              "start": { "exe": "Shop.Web.exe", "env": { "ASPNETCORE_ENVIRONMENT": "Production" } },
              "database": "SHOP_PROD", "note": "Deployed by a script." }
          ],
          "instances": [ { "name": "shop-test", "project": "C:\\Code\\Acme\\shop\\src\\Shop.Web", "ports": [ 7472 ], "note": "Throwaway." } ],
          "healthTimeoutMs": 2000,
          "startTimeoutSec": 300
        }
        """;

    [Fact]
    public void Every_old_key_lands_in_the_new_config()
    {
        UserConfig config = HostsJsonImporter.Import(Old, "hosts.json");

        Assert.Equal([@"C:\Code"], config.Roots);
        Assert.Equal(["bin", "obj"], config.SkipDirs);
        Assert.Equal(["testhost"], config.Ignore);
        Assert.Equal(2000, config.Health.TimeoutMs);
        Assert.Equal(300, config.Start.TimeoutSec);

        ProtectedHostConfig guarded = Assert.Single(config.Protected);
        Assert.Equal("Shop.Web.exe", guarded.Start!.Exe);
        Assert.Equal("Production", guarded.Start.Env["ASPNETCORE_ENVIRONMENT"]);
        Assert.Equal("Deployed by a script.", guarded.Note);
        GuardConfig guard = Assert.Single(guarded.Guards);
        Assert.Equal(UserConfigLoader.OrchardTenantsGuard, guard.Type);
        Assert.Equal("SHOP_PROD", guard.Database);

        Assert.Equal([7472], Assert.Single(config.Instances).Ports);
    }

    [Fact]
    public void The_imported_config_survives_a_save_and_load()
    {
        UserConfig config = HostsJsonImporter.Import(Old, "hosts.json");

        UserConfig loaded = UserConfigLoader.Parse(UserConfigLoader.Serialize(config), "round trip");

        Assert.Equal("shop-prod", Assert.Single(loaded.Protected).Name);
    }

    [Fact]
    public void An_unknown_old_key_is_reported() =>
        Assert.Contains(
            "surprise",
            Assert.Throws<ConfigException>(() => HostsJsonImporter.Import("""{ "surprise": 1 }""", "hosts.json")).Message);
}
