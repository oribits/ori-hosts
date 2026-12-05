using System.ComponentModel;
using System.Text.Json.Serialization;

namespace OriHosts.Config;

/// <summary>The machine-wide settings: where to look, what to protect, which ports to hand out.</summary>
[Description("orihosts settings for this machine: where to look for projects, what to protect, which ports to hand out.")]
public sealed class UserConfig
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("$schema")]
    [Description("The JSON schema for this file, for completion and checking in the editor.")]
    public string? Schema { get; set; }

    [Description("The format version of this file. Always 1.")]
    public int Version { get; set; } = CurrentVersion;

    [Description("The folders that hold your repositories. 'orihosts scan' looks for projects under them.")]
    public List<string> Roots { get; set; } = [];

    [Description("Folder names the scan never enters.")]
    public List<string> SkipDirs { get; set; } = ["bin", "obj", "node_modules", "packages", "wwwroot", "App_Data", "TestResults"];

    /// <summary>Regular expressions; a process whose command line or app path matches one is not a host.</summary>
    [Description("Regular expressions: a process whose command line or program path matches one is not listed as a host.")]
    public List<string> Ignore { get; set; } = [];

    [Description("How 'orihosts newport' hands out blocks of ports.")]
    public PortsConfig Ports { get; set; } = new();

    [Description("How hosts are asked whether they are healthy.")]
    public HealthConfig Health { get; set; } = new();

    [Description("How hosts are started.")]
    public StartConfig Start { get; set; } = new();

    [Description("How hosts are stopped.")]
    public StopConfig Stop { get; set; } = new();

    [Description("When 'orihosts doctor' speaks up.")]
    public DoctorConfig Doctor { get; set; } = new();

    [Description("The local web dashboard.")]
    public DashboardConfig Dashboard { get; set; } = new();

    [Description("Hosts that are not stopped, started or cleaned without --force.")]
    public List<ProtectedHostConfig> Protected { get; set; } = [];

    [Description("Named copies of a project, recognised by the port they listen on.")]
    public List<InstanceConfig> Instances { get; set; } = [];
}

public sealed class PortsConfig
{
    [Description("The first port to hand out.")]
    public int From { get; set; } = 7400;

    [Description("How many ports each project gets.")]
    public int BlockSize { get; set; } = 10;

    [Description("Which port of a block is for http.")]
    public int HttpOffset { get; set; } = 1;

    [Description("Which port of a block is for https.")]
    public int HttpsOffset { get; set; } = 2;
}

public sealed class HealthConfig
{
    [Description("Milliseconds to wait for a host's answer before calling it slow.")]
    public int TimeoutMs { get; set; } = 1500;
}

public sealed class StartConfig
{
    [Description("Seconds 'orihosts start' waits for a host to answer.")]
    public int TimeoutSec { get; set; } = 240;

    /// <summary>"user": the signed-in user's environment (the default). "inherit": the caller's.</summary>
    [Description("\"user\" (the default): a host starts with the signed-in user's environment. " +
        "\"inherit\": with that of the terminal that started it.")]
    public string Environment { get; set; } = "user";
}

public sealed class StopConfig
{
    [Description("Seconds a host gets to finish after being asked to stop, before it is ended.")]
    public int GraceSec { get; set; } = 10;
}

public sealed class DoctorConfig
{
    [Description("A host up for this many days is pointed out.")]
    public int LongRunningDays { get; set; } = 3;

    [Description("Build servers holding more memory than this, in MB, are pointed out.")]
    public int BuildServerMemoryMb { get; set; } = 1500;

    [Description("A catalog older than this many days is pointed out.")]
    public int CatalogMaxAgeDays { get; set; } = 7;
}

public sealed class DashboardConfig
{
    [Description("The port the dashboard listens on, on this machine only.")]
    public int Port { get; set; } = 7390;

    [Description("Whether the dashboard may stop and start protected hosts. Off unless you turn it on.")]
    public bool AllowForce { get; set; }
}

/// <summary>A host the tool must not stop, start or clean without --force.</summary>
public sealed class ProtectedHostConfig
{
    [Description("The name to show and to type.")]
    public string Name { get; set; } = "";

    [Description("The folder the host runs from. Everything under it is protected, and the scan leaves it alone.")]
    public string? Path { get; set; }

    [Description("The ports it listens on; a process on one of them is this host.")]
    public List<int> Ports { get; set; } = [];

    [Description("Its addresses on this machine, to show and to check.")]
    public List<string> Urls { get; set; } = [];

    [Description("How 'orihosts start <name> --force' starts it.")]
    public ProtectedStartConfig? Start { get; set; }

    [Description("Checks that must pass before it starts. --force never lifts them.")]
    public List<GuardConfig> Guards { get; set; } = [];

    [Description("A line shown whenever the tool refuses to touch it.")]
    public string? Note { get; set; }
}

public sealed class ProtectedStartConfig
{
    [Description("The program to run, inside the host's folder.")]
    public string Exe { get; set; } = "";

    [Description("Environment variables to start it with.")]
    public Dictionary<string, string> Env { get; set; } = [];
}

/// <summary>A check that must pass before a protected host starts. "orchard-tenants" is the only type so far.</summary>
public sealed class GuardConfig
{
    [Description("The kind of check. \"orchard-tenants\": every Orchard Core tenant must be on the named database.")]
    public string Type { get; set; } = "";

    [Description("The database name the check expects.")]
    public string? Database { get; set; }

    [Description("The server the database must be on, as the connection string writes it. " +
        "Without it only the database's name is checked.")]
    public string? Server { get; set; }
}

/// <summary>A named copy of a project recognised by the port it listens on.</summary>
public sealed class InstanceConfig
{
    [Description("The name to show and to type.")]
    public string Name { get; set; } = "";

    [Description("The project folder the copy runs from.")]
    public string? Project { get; set; }

    [Description("The ports that tell this copy apart.")]
    public List<int> Ports { get; set; } = [];

    [Description("A line shown with the host.")]
    public string? Note { get; set; }
}
