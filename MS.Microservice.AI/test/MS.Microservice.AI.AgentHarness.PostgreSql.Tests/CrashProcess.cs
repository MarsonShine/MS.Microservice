using System.Diagnostics;
using Xunit;

namespace MS.Microservice.AI.AgentHarness.PostgreSql.Tests;

internal static class CrashProcess
{
    internal const string ChildKey = "AGENT_HARNESS_TEST_CRASH_REQUEST";

    internal static async Task RunAsync(string id, string testName)
    {
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        info.ArgumentList.Add("vstest");
        info.ArgumentList.Add(typeof(CrashProcess).Assembly.Location);
        info.ArgumentList.Add("--Tests:" + testName);
        info.Environment.Add(ChildKey, id);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var errors = process.StandardError.ReadToEndAsync();
        try
        {
            await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(60));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }

        await Task.WhenAll(output, errors);
        Assert.NotEqual(0, process.ExitCode);
    }
}
