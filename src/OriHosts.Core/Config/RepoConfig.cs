using System.ComponentModel;
using System.Text.Json.Serialization;

namespace OriHosts.Config;

/// <summary>A repository's orihosts.json: its hosts, how they start, what they depend on.</summary>
[Description("The hosts of one repository for orihosts: how each starts, what it needs first, and how to tell it is healthy.")]
public sealed class RepoConfig
{
    public const string FileName = "orihosts.json";
    public const int CurrentVersion = 1;

    [JsonPropertyName("$schema")]
    [Description("The JSON schema for this file, for completion and checking in the editor.")]
    public string? Schema { get; set; }

    [Description("The format version of this file. Always 1.")]
    public int Version { get; set; } = CurrentVersion;

    [Description("Settings every host in this file starts from; a host's own settings win.")]
    public RepoDefaults? Defaults { get; set; }

    [Description("The hosts, by a short name of your choosing (letters, digits, '.', '_' and '-').")]
    public Dictionary<string, RepoHost> Hosts { get; set; } = [];

    [Description("Named sets of hosts to start or stop together with 'orihosts up <group>' and 'orihosts down <group>'.")]
    public Dictionary<string, List<string>> Groups { get; set; } = [];
}

public sealed class RepoDefaults
{
    [Description("Environment variables for every host. A value may use ${NAME} to take a variable from the environment orihosts runs in.")]
    public Dictionary<string, string> Env { get; set; } = [];

    [Description("How to tell a host is healthy, unless the host says otherwise.")]
    public RepoHealth? Health { get; set; }
}

public sealed class RepoHost
{
    [Description("The project file, or the folder holding it, relative to this file.")]
    public string Project { get; set; } = "";

    [Description("The launch profile to start with. Default: the first profile in launchSettings.json that runs the project.")]
    public string? Profile { get; set; }

    [Description("Start with 'dotnet watch' so the host rebuilds when its files change.")]
    public bool Watch { get; set; }

    [Description("Environment variables for this host, added to the defaults. " +
        "A value may use ${NAME} to take a variable from the environment orihosts runs in; keep secrets out of this file that way.")]
    public Dictionary<string, string> Env { get; set; } = [];

    [Description("How to tell this host is healthy.")]
    public RepoHealth? Health { get; set; }

    [Description("Hosts in this file that must be up before this one starts.")]
    public List<string> DependsOn { get; set; } = [];

    [Description("Entity Framework Core settings for 'orihosts ef'.")]
    public RepoEf? Ef { get; set; }
}

public sealed class RepoHealth
{
    public const string Http = "http";
    public const string Process = "process";

    [Description("\"http\" (the default): the host is healthy when it answers a request. " +
        "\"process\": it is healthy while its process runs; use this for workers that listen on no port.")]
    public string? Type { get; set; }

    [Description("The path to request, such as /health. Default: /")]
    public string? Path { get; set; }

    [Description("Milliseconds to wait for the answer. Default: health.timeoutMs in the user config.")]
    public int? TimeoutMs { get; set; }
}

public sealed class RepoEf
{
    [Description("The DbContext class to use when the project has several.")]
    public string? Context { get; set; }

    [Description("The project that holds the migrations, relative to this file, when it is not the host's own project.")]
    public string? MigrationsProject { get; set; }

    [Description("Checks that must pass before 'orihosts ef <host> update' touches a database.")]
    public RepoEfGuard? Guard { get; set; }
}

public sealed class RepoEfGuard
{
    [Description("The only database name the update may run against.")]
    public string? Database { get; set; }

    [Description("The server that database must be on, as 'dotnet ef dbcontext info' reports its data source. " +
        "Without it only the database's name is checked.")]
    public string? Server { get; set; }

    [Description("A file that must already exist, such as the database's .mdf: " +
        "orihosts never lets an update create a database by accident.")]
    public string? RequireFile { get; set; }
}
