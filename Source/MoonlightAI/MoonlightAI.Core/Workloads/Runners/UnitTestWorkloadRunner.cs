using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Build;
using MoonlightAI.Core.Configuration;
using MoonlightAI.Core.Models.Analysis;
using MoonlightAI.Core.Prompts;
using MoonlightAI.Core.TestGeneration;

namespace MoonlightAI.Core.Workloads.Runners;

/// <summary>
/// Generates unit tests for a single source type using a cloud LLM provider.
/// Implements the incremental build/run/repair loop described in the unit-tests feature spec.
/// </summary>
public class UnitTestWorkloadRunner : IWorkloadRunner<UnitTestWorkload>
{
    private readonly ILogger<UnitTestWorkloadRunner> _logger;
    private readonly ITestGenerationModel _model;
    private readonly ITestProjectManager _testProjectManager;
    private readonly IBuildValidator _buildValidator;
    private readonly ITestRunner _testRunner;
    private readonly ICodeAnalyzer _codeAnalyzer;
    private readonly PromptService _promptService;
    private readonly WorkloadConfiguration _workloadConfig;
    private readonly TestGenerationModelConfiguration _modelConfig;

    private static readonly Regex MethodNamePattern = new(
        @"public\s+(?:async\s+)?(?:Task(?:<[^>]+>)?|void)\s+(\w+)\s*[<(]",
        RegexOptions.Compiled);

    public UnitTestWorkloadRunner(
        ILogger<UnitTestWorkloadRunner> logger,
        ITestGenerationModel model,
        ITestProjectManager testProjectManager,
        IBuildValidator buildValidator,
        ITestRunner testRunner,
        ICodeAnalyzer codeAnalyzer,
        PromptService promptService,
        WorkloadConfiguration workloadConfig,
        TestGenerationModelConfiguration modelConfig)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _testProjectManager = testProjectManager ?? throw new ArgumentNullException(nameof(testProjectManager));
        _buildValidator = buildValidator ?? throw new ArgumentNullException(nameof(buildValidator));
        _testRunner = testRunner ?? throw new ArgumentNullException(nameof(testRunner));
        _codeAnalyzer = codeAnalyzer ?? throw new ArgumentNullException(nameof(codeAnalyzer));
        _promptService = promptService ?? throw new ArgumentNullException(nameof(promptService));
        _workloadConfig = workloadConfig ?? throw new ArgumentNullException(nameof(workloadConfig));
        _modelConfig = modelConfig ?? throw new ArgumentNullException(nameof(modelConfig));
    }

    public async Task<WorkloadResult> ExecuteAsync(
        UnitTestWorkload workload,
        string repositoryPath,
        CancellationToken cancellationToken = default)
    {
        var result = new WorkloadResult { Workload = workload };

        try
        {
            workload.State = WorkloadState.Running;
            workload.Statistics.StartedAt = DateTime.UtcNow;

            _logger.LogInformation("Starting unit test generation for type {TypeName}", workload.TargetTypeName);

            // Resolve source file
            var fullSourceFilePath = Path.IsPathRooted(workload.SourceFilePath)
                ? workload.SourceFilePath
                : Path.Combine(repositoryPath, workload.SourceFilePath);

            if (!File.Exists(fullSourceFilePath))
                throw new FileNotFoundException($"Source file not found: {fullSourceFilePath}");

            // Analyse the source file and find the target type
            var codeFile = await _codeAnalyzer.AnalyzeFileAsync(fullSourceFilePath, cancellationToken);
            var targetClass = codeFile.Classes
                .FirstOrDefault(c => c.Name == workload.TargetTypeName
                    || string.Equals(c.Name, workload.TargetTypeName, StringComparison.OrdinalIgnoreCase));

            if (targetClass == null)
            {
                _logger.LogWarning("Type {TypeName} not found in {FilePath}", workload.TargetTypeName, workload.SourceFilePath);
                workload.State = WorkloadState.Completed;
                result.State = WorkloadState.Completed;
                result.Summary = $"Type {workload.TargetTypeName} not found in source file";
                return result;
            }

            // Ensure test project and test class exist
            var testProjectPath = await _testProjectManager.EnsureTestProjectAsync(
                repositoryPath,
                workload.SourceProjectPath,
                workload.TargetFramework,
                workload.SolutionPath,
                cancellationToken);

            var testFilePath = await _testProjectManager.EnsureTestClassFileAsync(
                testProjectPath,
                targetClass.Name,
                targetClass.Namespace,
                cancellationToken);

            // Load the full source class code once (used in all prompts)
            var sourceCode = await File.ReadAllTextAsync(fullSourceFilePath, cancellationToken);

            // Determine methods to test
            var methods = GetTestableMembers(targetClass);

            if (!methods.Any())
            {
                _logger.LogInformation("No testable public methods found in {TypeName}", targetClass.Name);
                workload.State = WorkloadState.Completed;
                result.State = WorkloadState.Completed;
                result.Summary = $"No testable public methods in {targetClass.Name}";
                return result;
            }

            _logger.LogInformation("Found {Count} testable members in {TypeName}", methods.Count, targetClass.Name);

            var testProjectDir = Path.GetDirectoryName(testProjectPath)!;
            var testProjectName = Path.GetFileNameWithoutExtension(testProjectPath);
            var testNamespace = testProjectName;

            // Generate and validate tests one at a time
            var testFocuses = new[] { "happy path", "null/invalid input", "edge case", "error handling", "boundary condition" };
            var focusIndex = 0;
            var testsGenerated = 0;
            var testsSkipped = 0;

            foreach (var member in methods)
            {
                if (cancellationToken.IsCancellationRequested) break;

                var methodSignature = BuildMethodSignature(member);
                var testFocus = testFocuses[focusIndex % testFocuses.Length];
                focusIndex++;

                _logger.LogInformation("Generating test for {Method} (focus: {Focus})", methodSignature, testFocus);

                var existingNames = await GetExistingTestNamesAsync(testFilePath, cancellationToken);

                var testMethodCode = await GenerateTestMethodAsync(
                    methodSignature,
                    sourceCode,
                    existingNames,
                    testNamespace,
                    testFocus,
                    cancellationToken);

                if (string.IsNullOrWhiteSpace(testMethodCode))
                {
                    _logger.LogWarning("LLM returned empty response for {Method}", methodSignature);
                    workload.Statistics.ErrorCount++;
                    continue;
                }

                workload.Statistics.AIApiCalls++;

                var testMethodName = ExtractMethodName(testMethodCode);
                if (string.IsNullOrEmpty(testMethodName))
                {
                    _logger.LogWarning("Could not determine test method name from generated code");
                    workload.Statistics.ErrorCount++;
                    continue;
                }

                // Add test to file
                await AddTestToFileAsync(testFilePath, testMethodCode, cancellationToken);

                // Build
                var buildResult = await _buildValidator.BuildAsync(
                    repositoryPath,
                    workload.SolutionPath,
                    cancellationToken);

                bool testPassed = false;

                if (buildResult.Success)
                {
                    // Run only this test
                    var runResult = await _testRunner.RunTestsAsync(
                        testProjectPath,
                        filter: testMethodName,
                        cancellationToken);

                    testPassed = runResult.AllPassed;

                    if (!testPassed)
                        testPassed = await RepairTestAsync(
                            testFilePath,
                            testProjectPath,
                            testMethodName,
                            sourceCode,
                            workload,
                            repositoryPath,
                            runResult.RawOutput,
                            cancellationToken);
                }
                else
                {
                    // Build errors — attempt repair
                    var errorSummary = string.Join("\n", buildResult.Errors.Select(e => $"Line {e.LineNumber}: {e.ErrorCode} {e.Message}"));
                    testPassed = await RepairTestAsync(
                        testFilePath,
                        testProjectPath,
                        testMethodName,
                        sourceCode,
                        workload,
                        repositoryPath,
                        errorSummary,
                        cancellationToken);
                }

                if (testPassed)
                {
                    _logger.LogInformation("Test {Name} passed", testMethodName);
                    testsGenerated++;
                    workload.Statistics.ItemsModified++;
                }
                else
                {
                    _logger.LogWarning("Test {Name} could not be repaired — marking as skipped", testMethodName);
                    await MarkTestAsSkippedAsync(testFilePath, testMethodName, cancellationToken);
                    testsSkipped++;
                    workload.Statistics.ErrorCount++;
                }
            }

            workload.Statistics.FilesProcessed = 1;

            // Collect all modified/created files relative to repo root
            result.ModifiedFiles.Add(Path.GetRelativePath(repositoryPath, testFilePath));
            result.ModifiedFiles.Add(Path.GetRelativePath(repositoryPath, testProjectPath));

            // Final validation — run all tests for this type
            if (testsGenerated > 0)
            {
                _logger.LogInformation("Running final validation for all tests in {TestClass}",
                    _testProjectManager.GetTestClassName(targetClass.Name));

                var finalBuild = await _buildValidator.BuildAsync(repositoryPath, workload.SolutionPath, cancellationToken);
                if (finalBuild.Success)
                {
                    var finalRun = await _testRunner.RunTestsAsync(testProjectPath, filter: null, cancellationToken);
                    if (!finalRun.AllPassed)
                    {
                        _logger.LogWarning("Final test run has {Count} failures", finalRun.Failures.Count);
                        workload.Statistics.BuildFailures++;
                    }
                }
            }

            workload.State = WorkloadState.Completed;
            workload.Statistics.CompletedAt = DateTime.UtcNow;
            result.State = WorkloadState.Completed;
            result.Summary = $"Generated {testsGenerated} test(s) for {targetClass.Name}, {testsSkipped} skipped";
            result.CommitMessage = BuildCommitMessage(targetClass.Name, testsGenerated, testsSkipped);
            result.PullRequestTitle = $"[MoonlightAI] Add unit tests for {targetClass.Name}";
            result.PullRequestBody = BuildPrBody(workload, targetClass.Name, testsGenerated, testsSkipped);

            _logger.LogInformation("Unit test generation complete: {Summary}", result.Summary);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Fatal error in unit test workload for {TypeName}", workload.TargetTypeName);
            workload.State = WorkloadState.Failed;
            workload.Statistics.CompletedAt = DateTime.UtcNow;
            workload.Statistics.ErrorCount++;
            workload.Statistics.Errors.Add(ex.Message);
            result.State = WorkloadState.Failed;
            result.Summary = $"Workload failed: {ex.Message}";
        }

        return result;
    }

    // -------------------------------------------------------------------------
    // Private helpers
    // -------------------------------------------------------------------------

    private static List<MethodInfo> GetTestableMembers(ClassInfo classInfo)
    {
        return classInfo.Methods
            .Where(m => m.Accessibility == "public"
                && !m.Name.StartsWith('<')         // exclude compiler-generated
                && m.Name != ".ctor")              // constructors handled separately
            .ToList();
    }

    private static string BuildMethodSignature(MethodInfo method)
    {
        var paramList = string.Join(", ", method.Parameters.Select(p => $"{p.Type} {p.Name}"));
        var asyncMark = method.IsAsync ? "async " : "";
        return $"{method.Accessibility} {asyncMark}{method.ReturnType} {method.Name}({paramList})";
    }

    private async Task<string> GenerateTestMethodAsync(
        string methodSignature,
        string classCode,
        IReadOnlyList<string> existingTestNames,
        string testNamespace,
        string testFocus,
        CancellationToken cancellationToken)
    {
        var systemPrompt = _promptService.GetPrompt("unittests", "generate-system", _modelConfig.ModelName);
        var userPrompt = _promptService.GetPrompt("unittests", "generate-user", _modelConfig.ModelName,
            new Dictionary<string, string>
            {
                ["methodSignature"] = methodSignature,
                ["classCode"] = classCode,
                ["existingTestNames"] = existingTestNames.Any()
                    ? string.Join("\n", existingTestNames)
                    : "(none yet)",
                ["testNamespace"] = testNamespace,
                ["testFocus"] = testFocus
            });

        var response = await _model.GenerateAsync(new TestGenerationRequest
        {
            SystemPrompt = systemPrompt,
            UserPrompt = userPrompt,
            Temperature = _modelConfig.Temperature,
            MaxTokens = _modelConfig.MaxTokens
        }, cancellationToken);

        if (!response.IsSuccess)
        {
            _logger.LogWarning("Test generation failed: {Error}", response.ErrorMessage);
            return string.Empty;
        }

        return ExtractMethodCode(response.Content);
    }

    private async Task<bool> RepairTestAsync(
        string testFilePath,
        string testProjectPath,
        string testMethodName,
        string classCode,
        UnitTestWorkload workload,
        string repositoryPath,
        string errorOutput,
        CancellationToken cancellationToken)
    {
        var maxAttempts = _workloadConfig.UnitTests.MaxRepairAttempts;

        for (int attempt = 1; attempt <= maxAttempts; attempt++)
        {
            _logger.LogInformation("Repair attempt {Attempt}/{Max} for {MethodName}", attempt, maxAttempts, testMethodName);
            workload.Statistics.BuildRetries++;

            var currentMethodCode = await ExtractMethodFromFileAsync(testFilePath, testMethodName, cancellationToken);
            if (string.IsNullOrEmpty(currentMethodCode))
            {
                _logger.LogWarning("Could not extract method {MethodName} for repair", testMethodName);
                return false;
            }

            var systemPrompt = _promptService.GetPrompt("unittests", "repair-system", _modelConfig.ModelName);
            var userPrompt = _promptService.GetPrompt("unittests", "repair-user", _modelConfig.ModelName,
                new Dictionary<string, string>
                {
                    ["methodName"] = testMethodName,
                    ["methodCode"] = currentMethodCode,
                    ["classCode"] = classCode,
                    ["errors"] = errorOutput
                });

            var response = await _model.GenerateAsync(new TestGenerationRequest
            {
                SystemPrompt = systemPrompt,
                UserPrompt = userPrompt,
                Temperature = _modelConfig.Temperature,
                MaxTokens = _modelConfig.MaxTokens
            }, cancellationToken);

            workload.Statistics.AIApiCalls++;

            if (!response.IsSuccess || string.IsNullOrWhiteSpace(response.Content))
                continue;

            var repairedCode = ExtractMethodCode(response.Content);
            if (string.IsNullOrEmpty(repairedCode))
                continue;

            // Replace the old method in the file
            await ReplaceMethodInFileAsync(testFilePath, testMethodName, repairedCode, cancellationToken);

            var buildResult = await _buildValidator.BuildAsync(repositoryPath, workload.SolutionPath, cancellationToken);
            if (!buildResult.Success)
            {
                errorOutput = string.Join("\n", buildResult.Errors.Select(e => $"Line {e.LineNumber}: {e.ErrorCode} {e.Message}"));
                continue;
            }

            var runResult = await _testRunner.RunTestsAsync(testProjectPath, filter: testMethodName, cancellationToken);
            if (runResult.AllPassed)
                return true;

            errorOutput = runResult.RawOutput;
        }

        return false;
    }

    private async Task AddTestToFileAsync(string testFilePath, string testMethodCode, CancellationToken cancellationToken)
    {
        var content = await File.ReadAllTextAsync(testFilePath, cancellationToken);

        // Insert before the last closing brace of the class
        var lastBrace = content.LastIndexOf('}');
        if (lastBrace < 0)
        {
            _logger.LogWarning("Could not find closing brace in {Path}", testFilePath);
            return;
        }

        var indented = IndentLines(testMethodCode, "    ");
        var newContent = content[..lastBrace] + "\n" + indented + "\n}\n";

        await File.WriteAllTextAsync(testFilePath, newContent, cancellationToken);
    }

    private async Task ReplaceMethodInFileAsync(
        string testFilePath,
        string methodName,
        string newMethodCode,
        CancellationToken cancellationToken)
    {
        var content = await File.ReadAllTextAsync(testFilePath, cancellationToken);
        var tree = CSharpSyntaxTree.ParseText(content);
        var root = await tree.GetRootAsync(cancellationToken);

        var method = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m => m.Identifier.Text == methodName);

        if (method == null)
        {
            _logger.LogWarning("Method {MethodName} not found in {FilePath} for replacement", methodName, testFilePath);
            return;
        }

        // Preserve the leading whitespace/indentation of the original
        var originalSpan = method.FullSpan;
        var leadingWhitespace = method.GetLeadingTrivia()
            .Where(t => t.IsKind(SyntaxKind.WhitespaceTrivia))
            .LastOrDefault()
            .ToString();

        var indented = IndentLines(newMethodCode, leadingWhitespace.Length > 0 ? leadingWhitespace : "    ");
        var newContent = content[..originalSpan.Start] + "\n" + indented + content[originalSpan.End..];

        await File.WriteAllTextAsync(testFilePath, newContent, cancellationToken);
    }

    private async Task MarkTestAsSkippedAsync(string testFilePath, string testMethodName, CancellationToken cancellationToken)
    {
        var content = await File.ReadAllTextAsync(testFilePath, cancellationToken);

        // Replace [Fact] with [Fact(Skip = "Auto-repair failed")] for this method
        // Find the method and its [Fact] attribute
        var skipAttr = "[Fact(Skip = \"Auto-repair failed\")]";
        var factPattern = new Regex(@"\[Fact\](?=\s+public\s+(?:async\s+)?(?:Task|void)[^(]*" + Regex.Escape(testMethodName) + @"\s*[<(])");
        var updated = factPattern.Replace(content, skipAttr, 1);

        if (updated != content)
        {
            await File.WriteAllTextAsync(testFilePath, updated, cancellationToken);
        }
        else
        {
            _logger.LogWarning("Could not find [Fact] attribute for {MethodName} to mark as skipped", testMethodName);
        }
    }

    private async Task<IReadOnlyList<string>> GetExistingTestNamesAsync(
        string testFilePath,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(testFilePath))
            return Array.Empty<string>();

        var content = await File.ReadAllTextAsync(testFilePath, cancellationToken);
        var tree = CSharpSyntaxTree.ParseText(content);
        var root = await tree.GetRootAsync(cancellationToken);

        return root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Select(m => m.Identifier.Text)
            .ToList();
    }

    private async Task<string> ExtractMethodFromFileAsync(
        string testFilePath,
        string methodName,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(testFilePath))
            return string.Empty;

        var content = await File.ReadAllTextAsync(testFilePath, cancellationToken);
        var tree = CSharpSyntaxTree.ParseText(content);
        var root = await tree.GetRootAsync(cancellationToken);

        var method = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .FirstOrDefault(m => m.Identifier.Text == methodName);

        return method?.ToFullString().Trim() ?? string.Empty;
    }

    private static string ExtractMethodCode(string llmResponse)
    {
        var trimmed = llmResponse.Trim();

        // Strip leading/trailing markdown code fences if present
        if (trimmed.StartsWith("```"))
        {
            var lines = trimmed.Split('\n').ToList();
            var start = 1; // skip the opening ```csharp line
            var end = lines.Count - 1;

            // Find the closing fence
            while (end > start && !lines[end].TrimStart().StartsWith("```"))
                end--;

            trimmed = string.Join('\n', lines.Skip(start).Take(end - start)).Trim();
        }

        // Verify it looks like a method (has a method declaration pattern)
        if (MethodNamePattern.IsMatch(trimmed))
            return trimmed;

        // Try to find the method inside a class body Claude may have wrapped it in
        var tree = CSharpSyntaxTree.ParseText($"public class X {{ {trimmed} }}");
        var root = tree.GetRoot();
        var method = root.DescendantNodes().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (method != null)
            return method.ToFullString().Trim();

        return trimmed;
    }

    private static string ExtractMethodName(string methodCode)
    {
        var match = MethodNamePattern.Match(methodCode);
        return match.Success ? match.Groups[1].Value : string.Empty;
    }

    private static string IndentLines(string code, string indent)
    {
        var lines = code.Split('\n');
        return string.Join('\n', lines.Select(l => l.Length > 0 ? indent + l : l));
    }

    private static string BuildCommitMessage(string typeName, int testsGenerated, int testsSkipped)
    {
        return $"Add unit tests for {typeName}\n\n" +
               $"Generated by MoonlightAI unit test workload\n" +
               $"- Tests generated: {testsGenerated}\n" +
               $"- Tests skipped (repair failed): {testsSkipped}\n\n" +
               $"🤖 Generated with [MoonlightAI](https://github.com/ctacke/MoonlightAI)\n\n" +
               $"Co-Authored-By: MoonlightAI <moonlight@example.com>";
    }

    private static string BuildPrBody(UnitTestWorkload workload, string typeName, int testsGenerated, int testsSkipped)
    {
        return $"## Summary\n\n" +
               $"This PR adds xUnit unit tests for `{typeName}`.\n\n" +
               $"## Statistics\n\n" +
               $"- **Type**: `{typeName}`\n" +
               $"- **Tests generated**: {testsGenerated}\n" +
               $"- **Tests skipped** (auto-repair failed): {testsSkipped}\n\n" +
               $"## Review Notes\n\n" +
               $"- Tests use xUnit, Moq, and FluentAssertions v7\n" +
               $"- Skipped tests are marked `[Fact(Skip = \"Auto-repair failed\")]` and may need manual attention\n\n" +
               $"🤖 Generated with [MoonlightAI](https://github.com/ctacke/MoonlightAI)";
    }
}
