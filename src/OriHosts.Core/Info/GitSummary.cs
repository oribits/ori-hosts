using OriHosts.Tools;

namespace OriHosts.Info;

/// <summary>Where a repository stands: its branch, how many files are uncommitted, and its last commit.</summary>
public sealed record GitSummary(string Branch, int Changes, string Last)
{
    public static GitSummary? Read(string repo, ICommandRunner runner)
    {
        string git = Path.Combine(repo, ".git");
        if (!Directory.Exists(git) && !File.Exists(git)) {
            return null;
        }

        var timeout = TimeSpan.FromSeconds(10);
        CommandResult branch = runner.Run("git", ["-C", repo, "rev-parse", "--abbrev-ref", "HEAD"], timeout: timeout);
        if (!branch.Succeeded) {
            return null;
        }

        CommandResult status = runner.Run("git", ["-C", repo, "status", "--porcelain"], timeout: timeout);
        CommandResult last = runner.Run("git", ["-C", repo, "log", "-1", "--format=%h %s (%cr)"], timeout: timeout);
        return new GitSummary(branch.Output.Trim(), status.Lines.Count, last.Output.Trim());
    }
}
