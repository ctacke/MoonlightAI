using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Configuration;
using MoonlightAI.Core.Models;
using MoonlightAI.Core.Workloads;
using MoonlightAI.Core.Workloads.Runners;

namespace MoonlightAI.Core.Orchestration;

/// <summary>
/// Orchestrates autonomous unit test generation across all eligible types in a repository.
/// Handles clone/pull, type discovery, per-type branching, and PR creation.
/// </summary>
public class UnitTestOrchestrator
{
    private readonly ILogger<UnitTestOrchestrator> _logger;
    private readonly IGitManager _gitManager;
    private readonly ICodeAnalyzer _codeAnalyzer;
    private readonly UnitTestWorkloadRunner _runner;
    private readonly WorkloadConfiguration _workloadConfig;
    private readonly GitHubConfiguration _gitHubConfig;

    public UnitTestOrchestrator(
        ILogger<UnitTestOrchestrator> logger,
        IGitManager gitManager,
        ICodeAnalyzer codeAnalyzer,
        UnitTestWorkloadRunner runner,
        WorkloadConfiguration workloadConfig,
        GitHubConfiguration gitHubConfig)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _gitManager = gitManager ?? throw new ArgumentNullException(nameof(gitManager));
        _codeAnalyzer = codeAnalyzer ?? throw new ArgumentNullException(nameof(codeAnalyzer));
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _workloadConfig = workloadConfig ?? throw new ArgumentNullException(nameof(workloadConfig));
        _gitHubConfig = gitHubConfig ?? throw new ArgumentNullException(nameof(gitHubConfig));
    }

    public async Task<UnitTestBatchResult> ExecuteAsync(
        RepositoryConfiguration repoConfig,
        string? solutionPath = null,
        HashSet<string>? ignoreProjects = null,
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var batchResult = new UnitTestBatchResult();

        _logger.LogInformation("Starting unit test orchestration for {Url}", repoConfig.RepositoryUrl);

        // Step 1: Clone or pull
        progress?.Report("Cloning/pulling repository...");
        var repositoryPath = await _gitManager.CloneOrPullAsync(repoConfig, cancellationToken);
        _logger.LogInformation("Repository ready at {Path}", repositoryPath);

        var effectiveSolutionPath = solutionPath ?? _workloadConfig.SolutionPath;
        var effectiveIgnore = ignoreProjects ?? _workloadConfig.IgnoreProjects;

        // Step 2: Discover eligible source files (excluding test projects and obj/bin)
        progress?.Report("Discovering eligible source types...");
        var sourceFiles = DiscoverSourceFiles(repositoryPath, effectiveIgnore);

        _logger.LogInformation("Found {Count} source files to scan", sourceFiles.Count);

        // Step 3: Collect eligible types across all source files
        var eligibleTypes = new List<(string FilePath, string ProjectPath, string TypeName, string Namespace, string Framework)>();

        foreach (var filePath in sourceFiles)
        {
            if (cancellationToken.IsCancellationRequested) break;

            try
            {
                var codeFile = await _codeAnalyzer.AnalyzeFileAsync(filePath, cancellationToken);
                if (!codeFile.ParsedSuccessfully) continue;

                var projectPath = FindContainingProject(filePath, repositoryPath);
                if (projectPath == null) continue;

                // Skip test projects (names containing "Test")
                if (IsTestProject(projectPath, effectiveIgnore)) continue;

                var framework = ResolveTargetFramework(projectPath);

                foreach (var cls in codeFile.Classes.Where(c => c.Accessibility == "public" && !c.IsAbstract))
                {
                    if (ShouldSkipType(cls.Name)) continue;

                    // Optionally skip types that already have test files
                    if (_workloadConfig.UnitTests.SkipTypesWithExistingTests)
                    {
                        var testProjectPath = GetTestProjectPath(repositoryPath, projectPath);
                        var testClassName = $"{cls.Name}Tests.cs";
                        var testFilePath = Path.Combine(
                            Path.GetDirectoryName(testProjectPath) ?? repositoryPath,
                            testClassName);

                        if (File.Exists(testFilePath))
                        {
                            _logger.LogDebug("Skipping {TypeName} — test file already exists", cls.Name);
                            continue;
                        }
                    }

                    eligibleTypes.Add((
                        FilePath: Path.GetRelativePath(repositoryPath, filePath),
                        ProjectPath: Path.GetRelativePath(repositoryPath, projectPath),
                        TypeName: cls.Name,
                        Namespace: cls.Namespace,
                        Framework: framework
                    ));
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Error analysing file {FilePath}", filePath);
            }
        }

        // Respect batch size limit
        var maxTypes = _workloadConfig.UnitTests.MaxTypesPerRun;
        if (eligibleTypes.Count > maxTypes)
        {
            _logger.LogInformation("Limiting to {Max} types (found {Total})", maxTypes, eligibleTypes.Count);
            eligibleTypes = eligibleTypes.Take(maxTypes).ToList();
        }

        _logger.LogInformation("Processing {Count} eligible types", eligibleTypes.Count);
        progress?.Report($"Processing {eligibleTypes.Count} type(s)...");

        // Step 4: Process each type on its own branch
        for (int i = 0; i < eligibleTypes.Count; i++)
        {
            if (cancellationToken.IsCancellationRequested) break;

            var (relFilePath, relProjectPath, typeName, typeNamespace, framework) = eligibleTypes[i];
            progress?.Report($"[{i + 1}/{eligibleTypes.Count}] Generating tests for {typeName}...");

            try
            {
                // Always start from the default branch
                await _gitManager.CheckoutBranchAsync(repositoryPath, _gitHubConfig.DefaultBranch, cancellationToken);

                var workload = new UnitTestWorkload
                {
                    RepositoryUrl = repoConfig.RepositoryUrl,
                    SolutionPath = effectiveSolutionPath,
                    TargetTypeName = typeName,
                    SourceProjectPath = relProjectPath,
                    SourceFilePath = relFilePath,
                    TargetFramework = framework
                };

                var branchName = workload.GetBranchName();

                // Create per-type branch
                await _gitManager.CreateBranchAsync(repositoryPath, branchName, cancellationToken);

                // Run the test generator
                var result = await _runner.ExecuteAsync(workload, repositoryPath, cancellationToken);

                if (result.IsSuccess && result.ModifiedFiles.Any())
                {
                    // Commit
                    var commitMessage = result.CommitMessage
                        ?? $"Add unit tests for {typeName}\n\nGenerated by MoonlightAI";
                    await _gitManager.CommitChangesAsync(repositoryPath, commitMessage, null, cancellationToken);

                    // Push
                    await _gitManager.PushBranchAsync(repositoryPath, branchName, cancellationToken);

                    // Create PR
                    var prUrl = await _gitManager.CreatePullRequestAsync(
                        repoConfig,
                        branchName,
                        result.PullRequestTitle ?? $"[MoonlightAI] Add unit tests for {typeName}",
                        result.PullRequestBody ?? string.Empty,
                        cancellationToken);

                    batchResult.TypeResults.Add(new UnitTestTypeResult
                    {
                        TypeName = typeName,
                        BranchName = branchName,
                        PullRequestUrl = prUrl,
                        TestsGenerated = workload.Statistics.ItemsModified,
                        Success = true
                    });

                    _logger.LogInformation("Completed {TypeName}: {Url}", typeName, prUrl);
                }
                else
                {
                    batchResult.TypeResults.Add(new UnitTestTypeResult
                    {
                        TypeName = typeName,
                        BranchName = branchName,
                        Success = result.IsSuccess,
                        ErrorMessage = result.Summary
                    });
                }

                workload.Statistics.FilesProcessed = 1;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error processing type {TypeName}", typeName);
                batchResult.TypeResults.Add(new UnitTestTypeResult
                {
                    TypeName = typeName,
                    Success = false,
                    ErrorMessage = ex.Message
                });
            }
        }

        // Return to default branch when done
        try
        {
            await _gitManager.CheckoutBranchAsync(repositoryPath, _gitHubConfig.DefaultBranch, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not return to default branch after batch");
        }

        batchResult.Summary = BuildSummary(batchResult);
        _logger.LogInformation("Unit test batch complete: {Summary}", batchResult.Summary);

        return batchResult;
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private List<string> DiscoverSourceFiles(string repositoryPath, HashSet<string> ignoreProjects)
    {
        return Directory.GetFiles(repositoryPath, "*.cs", SearchOption.AllDirectories)
            .Where(f =>
                !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}") &&
                !f.EndsWith(".Designer.cs", StringComparison.OrdinalIgnoreCase) &&
                !f.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) &&
                !f.EndsWith(".g.i.cs", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private string? FindContainingProject(string csFilePath, string repositoryPath)
    {
        var dir = Path.GetDirectoryName(csFilePath);
        while (dir != null && dir.StartsWith(repositoryPath, StringComparison.OrdinalIgnoreCase))
        {
            var csproj = Directory.GetFiles(dir, "*.csproj").FirstOrDefault();
            if (csproj != null) return csproj;
            dir = Path.GetDirectoryName(dir);
        }
        return null;
    }

    private bool IsTestProject(string projectPath, HashSet<string> ignoreProjects)
    {
        var name = Path.GetFileName(projectPath);

        if (ignoreProjects.Contains(name)) return true;

        // Common test project naming conventions
        return name.Contains(".Tests.", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".Tests.csproj", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".Test.", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".Test.csproj", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".Spec.", StringComparison.OrdinalIgnoreCase);
    }

    private static bool ShouldSkipType(string typeName)
    {
        return typeName.StartsWith('<')              // compiler-generated
            || typeName.Contains("Program")          // entry points typically not unit-testable
            || typeName.EndsWith("Tests")            // already a test class
            || typeName.EndsWith("Test");
    }

    private static string ResolveTargetFramework(string projectPath)
    {
        try
        {
            var content = File.ReadAllText(projectPath);
            var match = System.Text.RegularExpressions.Regex.Match(
                content, @"<TargetFramework>([^<]+)</TargetFramework>");
            if (match.Success) return match.Groups[1].Value.Trim();

            // Multi-target: take the first
            var multiMatch = System.Text.RegularExpressions.Regex.Match(
                content, @"<TargetFrameworks>([^;]+)");
            if (multiMatch.Success) return multiMatch.Groups[1].Value.Trim();
        }
        catch { }
        return "net8.0";
    }

    private static string GetTestProjectPath(string repositoryPath, string sourceProjectPath)
    {
        var sourceProjectName = Path.GetFileNameWithoutExtension(sourceProjectPath);
        var testProjectName = $"{sourceProjectName}.Unit.Tests";
        return Path.Combine(repositoryPath, "Tests", testProjectName, $"{testProjectName}.csproj");
    }

    private static string BuildSummary(UnitTestBatchResult batch)
    {
        var succeeded = batch.TypeResults.Count(r => r.Success);
        var total = batch.TypeResults.Count;
        var tests = batch.TypeResults.Sum(r => r.TestsGenerated);
        return $"Processed {total} type(s): {succeeded} succeeded, {total - succeeded} failed. {tests} tests generated.";
    }
}

public class UnitTestBatchResult
{
    public List<UnitTestTypeResult> TypeResults { get; init; } = new();
    public string Summary { get; set; } = string.Empty;
}

public class UnitTestTypeResult
{
    public string TypeName { get; init; } = string.Empty;
    public string BranchName { get; init; } = string.Empty;
    public string? PullRequestUrl { get; init; }
    public int TestsGenerated { get; init; }
    public bool Success { get; init; }
    public string? ErrorMessage { get; init; }
}
