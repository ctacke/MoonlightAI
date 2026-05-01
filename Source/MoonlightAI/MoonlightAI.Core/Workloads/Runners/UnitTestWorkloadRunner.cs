using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Analysis;
using MoonlightAI.Core.Build;
using MoonlightAI.Core.Configuration;
using MoonlightAI.Core.Prompts;

namespace MoonlightAI.Core.Workloads.Runners;

/// <summary>
/// Workload runner that generates xUnit tests for untested public methods, verifies they compile and pass,
/// and iterates with AI-assisted fixes if they don't.
/// </summary>
public class UnitTestWorkloadRunner : IWorkloadRunner<UnitTestWorkload>
{
    private readonly ILogger<UnitTestWorkloadRunner> _logger;
    private readonly IAIServer _aiServer;
    private readonly IBuildValidator _buildValidator;
    private readonly ITestRunner _testRunner;
    private readonly ICoverageAnalyzer _coverageAnalyzer;
    private readonly WorkloadConfiguration _workloadConfig;
    private readonly PromptService _promptService;
    private readonly AIServerConfiguration _aiServerConfig;

    private static readonly Regex MethodNamePattern = new(
        @"public\s+(?:async\s+)?(?:Task(?:<[^>]+>)?|void|[\w<>\[\]]+)\s+(\w+)\s*[(<]",
        RegexOptions.Compiled);

    public UnitTestWorkloadRunner(
        ILogger<UnitTestWorkloadRunner> logger,
        IAIServer aiServer,
        IBuildValidator buildValidator,
        ITestRunner testRunner,
        ICoverageAnalyzer coverageAnalyzer,
        WorkloadConfiguration workloadConfig,
        PromptService promptService,
        AIServerConfiguration aiServerConfig)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _aiServer = aiServer ?? throw new ArgumentNullException(nameof(aiServer));
        _buildValidator = buildValidator ?? throw new ArgumentNullException(nameof(buildValidator));
        _testRunner = testRunner ?? throw new ArgumentNullException(nameof(testRunner));
        _coverageAnalyzer = coverageAnalyzer ?? throw new ArgumentNullException(nameof(coverageAnalyzer));
        _workloadConfig = workloadConfig ?? throw new ArgumentNullException(nameof(workloadConfig));
        _promptService = promptService ?? throw new ArgumentNullException(nameof(promptService));
        _aiServerConfig = aiServerConfig ?? throw new ArgumentNullException(nameof(aiServerConfig));
    }

    /// <inheritdoc/>
    public async Task<WorkloadResult> ExecuteAsync(UnitTestWorkload workload, string repositoryPath, CancellationToken cancellationToken = default)
    {
        var result = new WorkloadResult { Workload = workload };

        try
        {
            workload.State = WorkloadState.Running;
            workload.Statistics.StartedAt = DateTime.UtcNow;

            if (string.IsNullOrWhiteSpace(workload.SourceProjectDirectory) ||
                string.IsNullOrWhiteSpace(workload.TestProjectDirectory))
            {
                throw new InvalidOperationException("SourceProjectDirectory and TestProjectDirectory are required");
            }

            var sourceDir = Path.Combine(repositoryPath, workload.SourceProjectDirectory);
            var testDir = Path.Combine(repositoryPath, workload.TestProjectDirectory);
            var testProjectPath = Path.Combine(repositoryPath, workload.TestProjectPath);

            _logger.LogInformation("Discovering untested methods in {SourceDir}", sourceDir);

            var untestedMethods = (await _coverageAnalyzer.GetUntestedMethodsAsync(sourceDir, testDir, cancellationToken)).ToList();

            if (!untestedMethods.Any())
            {
                _logger.LogInformation("No untested public methods found — nothing to do");
                workload.State = WorkloadState.Completed;
                workload.Statistics.CompletedAt = DateTime.UtcNow;
                result.State = WorkloadState.Completed;
                result.Summary = "No untested public methods found";
                result.CommitMessage = "No unit tests to generate";
                result.PullRequestTitle = "[MoonlightAI] Unit Tests";
                result.PullRequestBody = "No untested methods found.";
                return result;
            }

            _logger.LogInformation("Found {Total} untested methods, processing up to {Batch}", untestedMethods.Count, _workloadConfig.BatchSize);

            var modifiedFiles = new HashSet<string>();

            foreach (var uncovered in untestedMethods)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (workload.Statistics.ItemsModified >= _workloadConfig.BatchSize)
                    break;

                var testRelativePath = await ProcessMethodAsync(uncovered, workload, repositoryPath, testProjectPath, testDir, cancellationToken);

                if (testRelativePath != null)
                {
                    modifiedFiles.Add(testRelativePath);
                    workload.Statistics.ItemsModified++;
                }
            }

            workload.Statistics.FilesProcessed = modifiedFiles.Count;
            workload.State = WorkloadState.Completed;
            workload.Statistics.CompletedAt = DateTime.UtcNow;

            result.State = WorkloadState.Completed;
            result.Statistics = workload.Statistics;
            result.ModifiedFiles.AddRange(modifiedFiles);
            result.Summary = $"Generated {workload.Statistics.ItemsModified} unit test(s) across {modifiedFiles.Count} file(s), {workload.Statistics.ErrorCount} skipped";
            result.CommitMessage = BuildCommitMessage(workload);
            result.PullRequestTitle = $"[MoonlightAI] Add Unit Tests - {DateTime.UtcNow:yyyy-MM-dd}";
            result.PullRequestBody = BuildPRBody(workload, result);

            _logger.LogInformation("Unit test workload completed: {Summary}", result.Summary);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fatal error in unit test workload");
            workload.State = WorkloadState.Failed;
            workload.Statistics.CompletedAt = DateTime.UtcNow;
            workload.Statistics.ErrorCount++;
            workload.Statistics.Errors.Add(ex.Message);
            result.State = WorkloadState.Failed;
            result.Statistics = workload.Statistics;
            result.Summary = $"Workload failed: {ex.Message}";
        }

        return result;
    }

    private async Task<string?> ProcessMethodAsync(
        UncoveredMethod uncovered,
        UnitTestWorkload workload,
        string repositoryPath,
        string testProjectPath,
        string testProjectDirectory,
        CancellationToken cancellationToken)
    {
        var methodKey = $"{uncovered.Class.Name}.{uncovered.Method.Name}";
        _logger.LogInformation("Generating test for {MethodKey}", methodKey);

        try
        {
            var sourceLines = await File.ReadAllLinesAsync(uncovered.FilePath, cancellationToken);
            var classSource = BuildClassContext(sourceLines, uncovered.Method);
            var methodSignature = ExtractMethodSignature(sourceLines, uncovered.Method);

            var testClassName = $"{uncovered.Class.Name}Tests";
            var testFilePath = Path.Combine(testProjectDirectory, $"{testClassName}.cs");
            var testFileRelativePath = Path.GetRelativePath(repositoryPath, testFilePath);

            // Snapshot for rollback
            var originalContent = File.Exists(testFilePath)
                ? await File.ReadAllTextAsync(testFilePath, cancellationToken)
                : null;

            var sourceNamespace = ExtractNamespace(sourceLines);
            if (originalContent == null)
                await CreateTestClassFileAsync(testFilePath, testClassName, workload.TestProjectNamespace, sourceNamespace, cancellationToken);

            // Generate initial test
            var variables = new Dictionary<string, string>
            {
                ["methodName"] = uncovered.Method.Name,
                ["methodSignature"] = methodSignature,
                ["classSource"] = classSource,
                ["testNamespace"] = workload.TestProjectNamespace
            };
            var prompt = _promptService.GetPrompt("unittest", "method", _aiServerConfig.ModelName, variables);

            var (testMethodCode, aiStats) = await CallAIAsync(prompt, cancellationToken);
            AccumulateStats(workload.Statistics, aiStats);

            if (string.IsNullOrWhiteSpace(testMethodCode))
            {
                _logger.LogWarning("AI returned empty response for {MethodKey}", methodKey);
                workload.Statistics.ErrorCount++;
                workload.Statistics.Errors.Add($"Empty AI response: {methodKey}");
                await RestoreFileAsync(testFilePath, originalContent, cancellationToken);
                return null;
            }

            await InsertTestMethodAsync(testFilePath, testMethodCode, cancellationToken);
            var testMethodName = ExtractTestMethodName(testMethodCode);

            // Build + run loop
            for (int attempt = 1; attempt <= _workloadConfig.MaxBuildRetries + 1; attempt++)
            {
                // Build
                if (_workloadConfig.ValidateBuilds && !string.IsNullOrWhiteSpace(workload.SolutionPath))
                {
                    var buildResult = await _buildValidator.BuildAsync(repositoryPath, workload.SolutionPath, cancellationToken);

                    if (!buildResult.Success)
                    {
                        workload.Statistics.BuildRetries++;

                        if (attempt > _workloadConfig.MaxBuildRetries)
                        {
                            _logger.LogWarning("Build still failing after {Retries} attempts for {MethodKey}, reverting", _workloadConfig.MaxBuildRetries, methodKey);
                            workload.Statistics.BuildFailures++;
                            workload.Statistics.ErrorCount++;
                            workload.Statistics.Errors.Add($"Build failed after retries: {methodKey}");
                            await RestoreFileAsync(testFilePath, originalContent, cancellationToken);
                            return null;
                        }

                        _logger.LogInformation("Build failed attempt {Attempt}/{Max} for {MethodKey}, asking AI to fix", attempt, _workloadConfig.MaxBuildRetries, methodKey);

                        var errors = buildResult.Errors.Select(e => $"Line {e.LineNumber}: {e.ErrorCode} - {e.Message}").ToList();
                        var fixedCode = await GetAIFixAsync(CreateBuildFixPrompt(testMethodCode, errors), workload.Statistics, cancellationToken);

                        if (!string.IsNullOrWhiteSpace(fixedCode))
                        {
                            testMethodCode = fixedCode;
                            testMethodName = ExtractTestMethodName(testMethodCode);
                        }

                        await RestoreFileAsync(testFilePath, originalContent, cancellationToken);
                        if (originalContent == null)
                            await CreateTestClassFileAsync(testFilePath, testClassName, workload.TestProjectNamespace, sourceNamespace, cancellationToken);
                        await InsertTestMethodAsync(testFilePath, testMethodCode, cancellationToken);
                        continue;
                    }
                }

                // Run test
                if (string.IsNullOrWhiteSpace(testMethodName))
                {
                    // Can't filter to a specific test; accept on a passing build
                    _logger.LogWarning("Could not extract test method name from AI response for {MethodKey}; accepting on compile success", methodKey);
                    return testFileRelativePath;
                }

                var filter = $"FullyQualifiedName~{testMethodName}";
                var testResult = await _testRunner.RunTestsAsync(testProjectPath, filter, cancellationToken);

                if (testResult.AllPassed)
                {
                    _logger.LogInformation("Test {TestMethod} passed for {MethodKey}", testMethodName, methodKey);
                    return testFileRelativePath;
                }

                if (attempt > _workloadConfig.MaxBuildRetries)
                {
                    _logger.LogWarning("Test {TestMethod} still failing after {Retries} attempts for {MethodKey}, reverting", testMethodName, _workloadConfig.MaxBuildRetries, methodKey);
                    workload.Statistics.ErrorCount++;
                    workload.Statistics.Errors.Add($"Test failed after retries: {methodKey}");
                    await RestoreFileAsync(testFilePath, originalContent, cancellationToken);
                    return null;
                }

                _logger.LogInformation("Test failed attempt {Attempt}/{Max} for {MethodKey}, asking AI to fix", attempt, _workloadConfig.MaxBuildRetries, methodKey);

                var testFailures = testResult.Failures.Select(f => f.Message).ToList();
                var fixedTestCode = await GetAIFixAsync(CreateTestFixPrompt(testMethodCode, testFailures), workload.Statistics, cancellationToken);

                if (!string.IsNullOrWhiteSpace(fixedTestCode))
                {
                    testMethodCode = fixedTestCode;
                    testMethodName = ExtractTestMethodName(testMethodCode);
                }

                await RestoreFileAsync(testFilePath, originalContent, cancellationToken);
                if (originalContent == null)
                    await CreateTestClassFileAsync(testFilePath, testClassName, workload.TestProjectNamespace, sourceNamespace, cancellationToken);
                await InsertTestMethodAsync(testFilePath, testMethodCode, cancellationToken);
            }

            await RestoreFileAsync(testFilePath, originalContent, cancellationToken);
            return null;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing {MethodKey}", methodKey);
            workload.Statistics.ErrorCount++;
            workload.Statistics.Errors.Add($"{methodKey}: {ex.Message}");
            return null;
        }
    }

    private async Task<(string code, (int prompt, int response, TimeSpan duration, int calls) stats)> CallAIAsync(string prompt, CancellationToken ct)
    {
        var start = DateTime.UtcNow;
        var response = await _aiServer.SendPromptAsync(prompt, ct);
        var duration = DateTime.UtcNow - start;
        var code = response.Done ? ExtractTestMethodCode(response.Response ?? string.Empty) : string.Empty;
        return (code, (response.PromptEvalCount ?? 0, response.EvalCount ?? 0, duration, 1));
    }

    private async Task<string> GetAIFixAsync(string prompt, WorkloadStatistics stats, CancellationToken ct)
    {
        var (code, aiStats) = await CallAIAsync(prompt, ct);
        AccumulateStats(stats, aiStats);
        return code;
    }

    private static void AccumulateStats(WorkloadStatistics stats, (int prompt, int response, TimeSpan duration, int calls) aiStats)
    {
        stats.AIApiCalls += aiStats.calls;
        stats.TotalPromptTokens += aiStats.prompt;
        stats.TotalResponseTokens += aiStats.response;
        stats.TotalAIProcessingTime += aiStats.duration;
    }

    private static string ExtractMethodSignature(string[] sourceLines, Models.Analysis.MethodInfo method)
    {
        return string.Join(Environment.NewLine, sourceLines
            .Skip(method.FirstLineNumber - 1)
            .Take(method.LastLineNumber - method.FirstLineNumber + 1));
    }

    // Sends only the file header (usings, namespace, class declaration, fields/ctors) up to MaxContextLines.
    // Avoids overflowing small-context models like CodeLlama 13b (~4096 tokens).
    private static string BuildClassContext(string[] sourceLines, Models.Analysis.MethodInfo method)
    {
        const int MaxContextLines = 60;

        if (sourceLines.Length <= MaxContextLines)
            return string.Join(Environment.NewLine, sourceLines);

        var lines = new List<string>(sourceLines.Take(MaxContextLines))
        {
            "    // ... (remaining members omitted)",
            "}"
        };

        return string.Join(Environment.NewLine, lines);
    }

    private static async Task CreateTestClassFileAsync(string filePath, string testClassName, string testNamespace, string? sourceNamespace, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
        var usings = new StringBuilder("using Xunit;\n");
        if (!string.IsNullOrWhiteSpace(sourceNamespace) && sourceNamespace != testNamespace)
            usings.AppendLine($"using {sourceNamespace};");
        var content = $"{usings}\nnamespace {testNamespace};\n\npublic class {testClassName}\n{{\n}}\n";
        await File.WriteAllTextAsync(filePath, content, ct);
    }

    private static string? ExtractNamespace(string[] sourceLines)
    {
        foreach (var line in sourceLines)
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith("namespace "))
                return trimmed["namespace ".Length..].TrimEnd(';', ' ', '{').Trim();
        }
        return null;
    }

    private static async Task InsertTestMethodAsync(string filePath, string testMethodCode, CancellationToken ct)
    {
        var content = await File.ReadAllTextAsync(filePath, ct);
        var lines = content.Split('\n').ToList();

        // Find the last line that is just a closing brace — the class body end
        int insertAt = lines.Count;
        for (int i = lines.Count - 1; i >= 0; i--)
        {
            if (lines[i].Trim() == "}")
            {
                insertAt = i;
                break;
            }
        }

        var methodLines = new[] { "" }
            .Concat(testMethodCode
                .Split('\n')
                .Select(l => string.IsNullOrWhiteSpace(l) ? l : "    " + l.TrimStart()));

        lines.InsertRange(insertAt, methodLines);
        await File.WriteAllTextAsync(filePath, string.Join('\n', lines), ct);
    }

    private static async Task RestoreFileAsync(string filePath, string? originalContent, CancellationToken ct)
    {
        if (originalContent == null)
        {
            if (File.Exists(filePath))
                File.Delete(filePath);
        }
        else
        {
            await File.WriteAllTextAsync(filePath, originalContent, ct);
        }
    }

    private static string ExtractTestMethodCode(string response)
    {
        var trimmed = response.Trim();

        // Find the first code block anywhere in the response (model often prefixes explanation text)
        var codeBlockStart = trimmed.IndexOf("```", StringComparison.Ordinal);
        if (codeBlockStart >= 0)
        {
            var lines = trimmed[codeBlockStart..].Split('\n').ToList();
            var codeLines = new List<string>();
            bool inBlock = false;

            foreach (var line in lines)
            {
                if (line.Trim().StartsWith("```"))
                {
                    if (!inBlock) { inBlock = true; continue; }
                    break;
                }
                if (inBlock) codeLines.Add(line);
            }

            trimmed = string.Join('\n', codeLines).Trim();
        }
        else
        {
            // No code fence — find where C# code begins by looking for xUnit attributes or method declaration
            string[] codeStartMarkers = ["[Fact]", "[Theory]", "public void ", "public Task ", "public async Task "];
            var codeStart = codeStartMarkers
                .Select(m => trimmed.IndexOf(m, StringComparison.OrdinalIgnoreCase))
                .Where(i => i >= 0)
                .DefaultIfEmpty(-1)
                .Min();
            if (codeStart > 0)
                trimmed = trimmed[codeStart..];
        }

        // Drop any using statements the AI might have emitted
        var resultLines = trimmed
            .Split('\n')
            .SkipWhile(l => l.TrimStart().StartsWith("using ") || string.IsNullOrWhiteSpace(l))
            .ToList();

        var result = string.Join('\n', resultLines).Trim();

        // Reject Python output — return empty so the caller logs a warning and skips
        if (result.Contains("def test_") || result.Contains("import unittest") ||
            result.Contains("self.assert") || result.Contains("assertEqual("))
            return string.Empty;

        // Reject mocking frameworks — Moq/NSubstitute won't be in the test project's NuGet refs
        if (result.Contains("new Mock<") || result.Contains("Substitute.For<") ||
            result.Contains("A.Fake<") || result.Contains("using Moq") ||
            result.Contains("using NSubstitute") || result.Contains("using FakeItEasy"))
            return string.Empty;

        return result;
    }

    private static string ExtractTestMethodName(string testMethodCode)
    {
        var match = MethodNamePattern.Match(testMethodCode);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static string CreateBuildFixPrompt(string testMethodCode, List<string> errors)
    {
        var sb = new StringBuilder();
        sb.AppendLine("The following C# xUnit test method has compile errors. Fix all errors.");
        sb.AppendLine();
        sb.AppendLine("Test method:");
        sb.AppendLine("```csharp");
        sb.AppendLine(testMethodCode);
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("Compile errors:");
        foreach (var error in errors)
            sb.AppendLine($"  {error}");
        sb.AppendLine();
        sb.AppendLine("REQUIREMENTS:");
        sb.AppendLine("1. Output ONLY the corrected test method — no using statements, no class declaration");
        sb.AppendLine("2. Keep the exact same test method name");
        sb.AppendLine("3. Fix every compile error listed above");
        sb.AppendLine();
        sb.AppendLine("OUTPUT:");
        return sb.ToString();
    }

    private static string CreateTestFixPrompt(string testMethodCode, List<string> failures)
    {
        var sb = new StringBuilder();
        sb.AppendLine("The following C# xUnit test compiles but fails at runtime. Fix the failing assertions.");
        sb.AppendLine();
        sb.AppendLine("Test method:");
        sb.AppendLine("```csharp");
        sb.AppendLine(testMethodCode);
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("Failure output:");
        foreach (var f in failures)
            sb.AppendLine($"  {f}");
        sb.AppendLine();
        sb.AppendLine("REQUIREMENTS:");
        sb.AppendLine("1. Output ONLY the corrected test method — no using statements, no class declaration");
        sb.AppendLine("2. Keep the exact same test method name");
        sb.AppendLine("3. Correct the assertions so the test passes");
        sb.AppendLine();
        sb.AppendLine("OUTPUT:");
        return sb.ToString();
    }

    private static string BuildCommitMessage(UnitTestWorkload workload) =>
        $"Add unit tests - {DateTime.UtcNow:yyyy-MM-dd}\n\n" +
        $"Generated by MoonlightAI unit test workload\n" +
        $"- Tests generated: {workload.Statistics.ItemsModified}\n" +
        $"- Build retries: {workload.Statistics.BuildRetries}\n" +
        $"- Errors/skipped: {workload.Statistics.ErrorCount}\n\n" +
        $"Co-Authored-By: MoonlightAI <moonlight@example.com>";

    private static string BuildPRBody(UnitTestWorkload workload, WorkloadResult result) =>
        $"## Summary\n\n" +
        $"This PR adds xUnit unit tests generated by MoonlightAI for previously untested public methods.\n\n" +
        $"## Statistics\n\n" +
        $"- **Tests generated**: {result.Statistics.ItemsModified}\n" +
        $"- **Files modified**: {result.ModifiedFiles.Count}\n" +
        $"- **AI API calls**: {result.Statistics.AIApiCalls}\n" +
        $"- **Build retries**: {result.Statistics.BuildRetries}\n" +
        $"- **Skipped (failed after retries)**: {result.Statistics.ErrorCount}\n\n" +
        $"## Review Notes\n\n" +
        $"Please verify that each generated test accurately reflects the intended behavior of the method under test.\n\n" +
        $"🤖 Generated with [MoonlightAI](https://github.com/ctacke/MoonlightAI)";
}
