using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace MoonlightAI.Core.TestGeneration;

public class TestProjectManager : ITestProjectManager
{
    private readonly ILogger<TestProjectManager> _logger;

    public TestProjectManager(ILogger<TestProjectManager> logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string GetTestProjectPath(string repositoryPath, string sourceProjectPath)
    {
        var sourceProjectName = Path.GetFileNameWithoutExtension(sourceProjectPath);
        var testProjectName = $"{sourceProjectName}.Unit.Tests";
        return Path.Combine(repositoryPath, "Tests", testProjectName, $"{testProjectName}.csproj");
    }

    public string GetTestClassName(string typeName) => $"{typeName}Tests";

    public async Task<string> EnsureTestProjectAsync(
        string repositoryPath,
        string sourceProjectPath,
        string targetFramework,
        string? solutionPath,
        CancellationToken cancellationToken = default)
    {
        var testProjectFilePath = GetTestProjectPath(repositoryPath, sourceProjectPath);
        var testProjectDir = Path.GetDirectoryName(testProjectFilePath)!;

        if (File.Exists(testProjectFilePath))
        {
            _logger.LogInformation("Test project already exists: {Path}", testProjectFilePath);
            return testProjectFilePath;
        }

        _logger.LogInformation("Creating test project: {Path}", testProjectFilePath);
        Directory.CreateDirectory(testProjectDir);

        // Calculate relative path from test project to source project
        var fullSourceProjectPath = Path.IsPathRooted(sourceProjectPath)
            ? sourceProjectPath
            : Path.Combine(repositoryPath, sourceProjectPath);
        var relativeSourcePath = Path.GetRelativePath(testProjectDir, fullSourceProjectPath);

        var csproj = BuildCsprojContent(targetFramework, relativeSourcePath);
        await File.WriteAllTextAsync(testProjectFilePath, csproj, cancellationToken);

        // Add to solution if path provided
        if (!string.IsNullOrWhiteSpace(solutionPath))
        {
            var fullSolutionPath = Path.IsPathRooted(solutionPath)
                ? solutionPath
                : Path.Combine(repositoryPath, solutionPath);

            if (File.Exists(fullSolutionPath))
            {
                await RunDotnetCommandAsync(
                    $"sln \"{fullSolutionPath}\" add \"{testProjectFilePath}\"",
                    repositoryPath,
                    cancellationToken);
            }
        }

        // Restore packages
        await RunDotnetCommandAsync($"restore \"{testProjectFilePath}\"", repositoryPath, cancellationToken);

        return testProjectFilePath;
    }

    public async Task<string> EnsureTestClassFileAsync(
        string testProjectPath,
        string typeName,
        string sourceNamespace,
        CancellationToken cancellationToken = default)
    {
        var testProjectDir = Path.GetDirectoryName(testProjectPath)!;
        var testProjectName = Path.GetFileNameWithoutExtension(testProjectPath);
        var testClassName = GetTestClassName(typeName);
        var testFilePath = Path.Combine(testProjectDir, $"{testClassName}.cs");

        if (File.Exists(testFilePath))
        {
            _logger.LogInformation("Test class file already exists: {Path}", testFilePath);
            return testFilePath;
        }

        _logger.LogInformation("Creating test class: {Path}", testFilePath);

        // Use string.Join to avoid raw-string-literal brace escaping issues
        var lines = new[]
        {
            $"using {sourceNamespace};",
            "using Moq;",
            "using FluentAssertions;",
            "",
            $"namespace {testProjectName};",
            "",
            $"public class {testClassName}",
            "{",
            "}",
            ""
        };

        await File.WriteAllTextAsync(testFilePath, string.Join(Environment.NewLine, lines), cancellationToken);
        return testFilePath;
    }

    private static string BuildCsprojContent(string targetFramework, string relativeSourceProjectPath)
    {
        // Normalize path separators for csproj (Windows uses backslash)
        var normalizedPath = relativeSourceProjectPath.Replace('/', Path.DirectorySeparatorChar);

        return $"""
            <Project Sdk="Microsoft.NET.Sdk">

              <PropertyGroup>
                <TargetFramework>{targetFramework}</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <IsPackable>false</IsPackable>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="xunit" Version="2.9.2" />
                <PackageReference Include="xunit.runner.visualstudio" Version="2.8.2" />
                <PackageReference Include="Microsoft.NET.Test.Sdk" Version="17.12.0" />
                <PackageReference Include="Moq" Version="4.20.72" />
                <PackageReference Include="FluentAssertions" Version="7.0.0" />
              </ItemGroup>

              <ItemGroup>
                <ProjectReference Include="{normalizedPath}" />
              </ItemGroup>

              <ItemGroup>
                <Using Include="Xunit" />
              </ItemGroup>

            </Project>
            """;
    }

    private async Task RunDotnetCommandAsync(string arguments, string workingDirectory, CancellationToken cancellationToken)
    {
        _logger.LogInformation("Running: dotnet {Arguments}", arguments);

        var startInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = arguments,
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        using var process = new Process { StartInfo = startInfo };
        var output = new System.Text.StringBuilder();

        process.OutputDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null) output.AppendLine(e.Data); };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(cancellationToken);

        if (process.ExitCode != 0)
        {
            _logger.LogWarning("dotnet {Arguments} exited with {ExitCode}: {Output}",
                arguments, process.ExitCode, output);
        }
    }
}
