using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MoonlightAI.Core.Build;

public interface ITestRunner
{
    Task<TestRunResult> RunTestsAsync(string testProjectPath, string? filter, CancellationToken cancellationToken = default);
}

public class TestRunResult
{
    public bool AllPassed { get; init; }
    public List<TestFailure> Failures { get; init; } = new();
    public string RawOutput { get; init; } = string.Empty;
}

public class TestFailure
{
    public string TestName { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// Runs dotnet tests and parses pass/fail results.
/// </summary>
public class DotNetTestRunner : ITestRunner
{
    private readonly ILogger<DotNetTestRunner> _logger;

    public DotNetTestRunner(ILogger<DotNetTestRunner> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<TestRunResult> RunTestsAsync(string testProjectPath, string? filter, CancellationToken cancellationToken = default)
    {
        var args = $"test \"{testProjectPath}\" --no-build --logger \"console;verbosity=normal\"";
        if (!string.IsNullOrWhiteSpace(filter))
            args += $" --filter \"{filter}\"";

        _logger.LogInformation("Running: dotnet {Args}", args);

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = startInfo };
        var outputBuilder = new System.Text.StringBuilder();

        process.OutputDataReceived += (_, e) => { if (e.Data != null) outputBuilder.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) outputBuilder.AppendLine(e.Data); };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(cancellationToken);

        var output = outputBuilder.ToString();
        var failures = ParseFailures(output);

        _logger.LogInformation("Test run complete: ExitCode={ExitCode}, Failures={Count}", process.ExitCode, failures.Count);

        return new TestRunResult
        {
            AllPassed = process.ExitCode == 0 && !failures.Any(),
            Failures = failures,
            RawOutput = output
        };
    }

    private static List<TestFailure> ParseFailures(string output)
    {
        var failures = new List<TestFailure>();
        var lines = output.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();

            // xUnit/dotnet test output: lines starting with "Failed <TestMethodName>" (not the summary line)
            if (!trimmed.StartsWith("Failed ") || trimmed.Contains("Failed:") || trimmed.Contains("Failed!"))
                continue;

            var testName = trimmed["Failed ".Length..].Trim();
            var messageLines = new List<string>();

            for (int j = i + 1; j < lines.Length && j < i + 40; j++)
            {
                var next = lines[j].TrimStart();
                if (next.StartsWith("Failed ") || next.StartsWith("Passed ") ||
                    next.Contains("Failed:") || next.Contains("Total:"))
                    break;
                if (!string.IsNullOrWhiteSpace(next))
                    messageLines.Add(next);
            }

            failures.Add(new TestFailure
            {
                TestName = testName,
                Message = string.Join("\n", messageLines)
            });
        }

        return failures;
    }
}
