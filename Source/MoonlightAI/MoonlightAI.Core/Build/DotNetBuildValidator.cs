using System.Diagnostics;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Models;

namespace MoonlightAI.Core.Build;

/// <summary>
/// Validates builds using the .NET CLI (dotnet build).
/// </summary>
public class DotNetBuildValidator : IBuildValidator
{
    private readonly ILogger<DotNetBuildValidator> _logger;

    // Regex pattern for MSBuild error/warning format:
    // filepath(line,col): error|warning CODE: message
    private static readonly Regex ErrorPattern = new Regex(
        @"^(?<file>.*?)\((?<line>\d+),(?<col>\d+)\):\s*error\s+(?<code>\w+):\s*(?<message>.*)$",
        RegexOptions.Compiled | RegexOptions.Multiline);

    private static readonly Regex WarningPattern = new Regex(
        @"^(?<file>.*?)\((?<line>\d+),(?<col>\d+)\):\s*warning\s+(?<code>\w+):\s*(?<message>.*)$",
        RegexOptions.Compiled | RegexOptions.Multiline);

    public DotNetBuildValidator(ILogger<DotNetBuildValidator> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <inheritdoc/>
    public async Task<BuildResult> BuildAsync(
        string repositoryPath,
        string solutionPath,
        CancellationToken cancellationToken = default)
    {
        var result = new BuildResult();
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var fullSolutionPath = Path.Combine(repositoryPath, solutionPath);

            if (!File.Exists(fullSolutionPath))
            {
                _logger.LogError("Solution file not found: {SolutionPath}", fullSolutionPath);
                result.Success = false;
                result.Errors.Add(new BuildError
                {
                    Message = $"Solution file not found: {fullSolutionPath}",
                    ErrorCode = "MOONLIGHT_MISSING_SOLUTION"
                });
                return result;
            }

            _logger.LogInformation("Building solution: {SolutionPath}", solutionPath);

            // Run dotnet build
            var startInfo = new ProcessStartInfo
            {
                FileName = "dotnet",
                Arguments = $"build \"{fullSolutionPath}\" --no-incremental",
                WorkingDirectory = repositoryPath,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            using var process = new Process { StartInfo = startInfo };
            var outputBuilder = new System.Text.StringBuilder();
            var errorBuilder = new System.Text.StringBuilder();

            process.OutputDataReceived += (sender, args) =>
            {
                if (args.Data != null)
                {
                    outputBuilder.AppendLine(args.Data);
                }
            };

            process.ErrorDataReceived += (sender, args) =>
            {
                if (args.Data != null)
                {
                    errorBuilder.AppendLine(args.Data);
                }
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            await process.WaitForExitAsync(cancellationToken);

            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;

            var output = outputBuilder.ToString();
            var errorOutput = errorBuilder.ToString();
            result.RawOutput = output + Environment.NewLine + errorOutput;

            // Parse errors and warnings
            result.Errors = ParseErrors(result.RawOutput, repositoryPath);
            result.Warnings = ParseWarnings(result.RawOutput, repositoryPath);

            // Build succeeded if exit code is 0 and no errors
            result.Success = process.ExitCode == 0 && !result.Errors.Any();

            if (result.Success)
            {
                _logger.LogInformation("Build succeeded in {Duration:F2} seconds", result.Duration.TotalSeconds);
            }
            else
            {
                _logger.LogWarning("Build failed with {ErrorCount} error(s) and {WarningCount} warning(s) in {Duration:F2} seconds",
                    result.Errors.Count, result.Warnings.Count, result.Duration.TotalSeconds);
            }

            return result;
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            result.Duration = stopwatch.Elapsed;
            result.Success = false;

            _logger.LogError(ex, "Exception during build execution");

            result.Errors.Add(new BuildError
            {
                Message = $"Build execution failed: {ex.Message}",
                ErrorCode = "MOONLIGHT_BUILD_EXCEPTION",
                FullText = ex.ToString()
            });

            return result;
        }
    }

    private List<BuildError> ParseErrors(string buildOutput, string repositoryPath)
    {
        var errors = new List<BuildError>();

        foreach (Match match in ErrorPattern.Matches(buildOutput))
        {
            var filePath = match.Groups["file"].Value;
            var relativePath = GetRelativePath(filePath, repositoryPath);

            errors.Add(new BuildError
            {
                FilePath = relativePath,
                LineNumber = int.TryParse(match.Groups["line"].Value, out var line) ? line : 0,
                ErrorCode = match.Groups["code"].Value,
                Message = match.Groups["message"].Value.Trim(),
                FullText = match.Value
            });
        }

        return errors;
    }

    private List<BuildWarning> ParseWarnings(string buildOutput, string repositoryPath)
    {
        var warnings = new List<BuildWarning>();

        foreach (Match match in WarningPattern.Matches(buildOutput))
        {
            var filePath = match.Groups["file"].Value;
            var relativePath = GetRelativePath(filePath, repositoryPath);

            warnings.Add(new BuildWarning
            {
                FilePath = relativePath,
                LineNumber = int.TryParse(match.Groups["line"].Value, out var line) ? line : 0,
                WarningCode = match.Groups["code"].Value,
                Message = match.Groups["message"].Value.Trim(),
                FullText = match.Value
            });
        }

        return warnings;
    }

    private string GetRelativePath(string filePath, string repositoryPath)
    {
        try
        {
            if (Path.IsPathRooted(filePath) && filePath.StartsWith(repositoryPath, StringComparison.OrdinalIgnoreCase))
            {
                return Path.GetRelativePath(repositoryPath, filePath);
            }
            return filePath;
        }
        catch
        {
            return filePath;
        }
    }
}
