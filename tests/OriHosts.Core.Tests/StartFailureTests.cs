using OriHosts.Lifecycle;
using OriHosts.Logs;

namespace OriHosts.Core.Tests;

public sealed class StartFailureTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Log(string name, params string[] lines) =>
        _temp.Write(name, string.Concat(lines.Select(line => LogLine.Stamp(DateTimeOffset.UtcNow) + line + "\n")));

    [Fact]
    public void An_sdk_that_global_json_asks_for_and_is_not_installed_is_named_with_the_file()
    {
        string[] muxer = [
            "The command could not be loaded, possibly because:",
            "  * You intended to execute a .NET SDK command:",
            "      A compatible .NET SDK was not found.",
            "",
            "Requested SDK version: 9.0.100",
            @"global.json file: D:\code\shop\global.json",
            "",
            "Install the [9.0.100] .NET SDK or update [D:\\code\\shop\\global.json] to match an installed SDK.",
        ];
        string errors = Log("shop.err.log", muxer);

        StartFailure failure = StartFailure.Read(Log("shop.log", ["orihosts: start shop", .. muxer]), errors, -2147450725);

        Assert.Equal(@"the .NET SDK 9.0.100 that D:\code\shop\global.json asks for is not installed", failure.Reason);
        Assert.Equal("0x8000809B", failure.ExitCode);
        Assert.Equal(errors, failure.Log);
        Assert.Equal(muxer, failure.Lines);
    }

    [Fact]
    public void A_build_error_or_an_unhandled_exception_is_the_reason()
    {
        StartFailure built = StartFailure.Read(
            Log(
                "built.log",
                "orihosts: start shop",
                @"D:\code\shop\Program.cs(3,1): error CS1002: ; expected [D:\code\shop\Shop.Web.csproj]"),
            null,
            1);
        Assert.StartsWith(StartFailure.DidNotBuild + @"D:\code\shop\Program.cs(3,1): error CS1002: ; expected", built.Reason);
        Assert.Equal("1", built.ExitCode);

        StartFailure thrown = StartFailure.Read(
            Log("thrown.log", "orihosts: start shop"),
            Log(
                "thrown.err.log",
                "Unhandled exception. System.IO.IOException: Failed to bind to address http://127.0.0.1:7811.",
                "   at Kestrel"),
            null);
        Assert.Equal("Unhandled exception. System.IO.IOException: Failed to bind to address http://127.0.0.1:7811", thrown.Reason);
        Assert.Null(thrown.ExitCode);
    }

    [Fact]
    public void Logs_that_say_nothing_give_no_reason_and_secrets_stay_masked()
    {
        StartFailure quiet = StartFailure.Read(Log("quiet.log", "orihosts: start shop", "Shop__ApiKey=made-up-key-123"), null, 0);

        Assert.Null(quiet.Reason);
        Assert.DoesNotContain(quiet.Lines, line => line.Contains("made-up-key-123", StringComparison.Ordinal));
        Assert.Empty(StartFailure.Read(null, _temp.PathTo("missing.err.log"), null).Lines);
    }
}
