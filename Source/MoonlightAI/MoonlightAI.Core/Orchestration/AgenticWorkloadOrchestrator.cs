using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Agents;
using MoonlightAI.Core.Communication;
using MoonlightAI.Core.Configuration;
using MoonlightAI.Core.Containerization;
using MoonlightAI.Core.Data;
using MoonlightAI.Core.Data.Models;
using MoonlightAI.Core.Models;
using MoonlightAI.Core.Workloads;
using System.Text.Json;

namespace MoonlightAI.Core.Orchestration;

/// <summary>
/// Orchestrates workload execution using the agentic (multi-agent) architecture.
/// Uses senior/junior engineer agents to execute workloads and select the best result.
/// </summary>
/// <typeparam name="TWorkload">Type of workload to orchestrate.</typeparam>
public class AgenticWorkloadOrchestrator<TWorkload> where TWorkload : Workload, new()
{
    private readonly ILogger<AgenticWorkloadOrchestrator<TWorkload>> _logger;
    private readonly SeniorEngineerAgent<TWorkload> _seniorEngineer;
    private readonly IInterAgentCommsService _comms;
    private readonly IGitManager _gitManager;
    private readonly IContainerManager _containerManager;
    private readonly IWorkloadScheduler _workloadScheduler;
    private readonly ICodeAnalyzer _codeAnalyzer;
    private readonly WorkloadConfiguration _workloadConfig;
    private readonly IServiceProvider _serviceProvider;

    public AgenticWorkloadOrchestrator(
        ILogger<AgenticWorkloadOrchestrator<TWorkload>> logger,
        SeniorEngineerAgent<TWorkload> seniorEngineer,
        IInterAgentCommsService comms,
        IGitManager gitManager,
        IContainerManager containerManager,
        IWorkloadScheduler workloadScheduler,
        ICodeAnalyzer codeAnalyzer,
        WorkloadConfiguration workloadConfig,
        IServiceProvider serviceProvider)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _seniorEngineer = seniorEngineer ?? throw new ArgumentNullException(nameof(seniorEngineer));
        _comms = comms ?? throw new ArgumentNullException(nameof(comms));
        _gitManager = gitManager ?? throw new ArgumentNullException(nameof(gitManager));
        _containerManager = containerManager ?? throw new ArgumentNullException(nameof(containerManager));
        _workloadScheduler = workloadScheduler ?? throw new ArgumentNullException(nameof(workloadScheduler));
        _codeAnalyzer = codeAnalyzer ?? throw new ArgumentNullException(nameof(codeAnalyzer));
        _workloadConfig = workloadConfig ?? throw new ArgumentNullException(nameof(workloadConfig));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    /// <summary>
    /// Checks if a file needs work before invoking agentic orchestration.
    /// This avoids wasting resources by running multiple agents on files that don't need changes.
    /// </summary>
    private async Task<bool> FileNeedsWorkAsync(string repositoryPath, string filePath, CancellationToken ct)
    {
        try
        {
            var fullPath = Path.Combine(repositoryPath, filePath);
            var codeFile = await _codeAnalyzer.AnalyzeFileAsync(fullPath, ct);

            if (codeFile == null)
            {
                _logger.LogDebug("File {FilePath} could not be analyzed", filePath);
                return false;
            }

            // For CodeDoc workloads, check if there are undocumented members
            if (typeof(TWorkload).Name == "CodeDocWorkload")
            {
                var visibility = _workloadConfig.CodeDocumentation?.DocumentVisibility ?? "Public";
                var targetVisibility = visibility.ToLowerInvariant() == "all"
                    ? MemberVisibility.Public | MemberVisibility.Private | MemberVisibility.Protected |
                      MemberVisibility.Internal | MemberVisibility.ProtectedInternal | MemberVisibility.PrivateProtected
                    : MemberVisibility.Public;

                // Check each class for undocumented members
                foreach (var classInfo in codeFile.Classes)
                {
                    // Check methods
                    if (classInfo.Methods.Any(m => ShouldDocument(m.Accessibility, targetVisibility) && m.XmlDocumentation == null))
                        return true;

                    // Check properties
                    if (classInfo.Properties.Any(p => ShouldDocument(p.Accessibility, targetVisibility) && p.XmlDocumentation == null))
                        return true;

                    // Check fields (only constants and readonly)
                    if (classInfo.Fields.Any(f => ShouldDocument(f.Accessibility, targetVisibility) &&
                                                  f.XmlDocumentation == null &&
                                                  (f.IsConst || f.IsReadOnly)))
                        return true;

                    // Check events
                    if (classInfo.Events.Any(e => ShouldDocument(e.Accessibility, targetVisibility) && e.XmlDocumentation == null))
                        return true;
                }

                return false; // All members already documented
            }

            // For other workload types, assume work is needed
            // (CodeCleanup doesn't have a simple pre-check without running the full analysis)
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error checking if file {FilePath} needs work, will process it anyway", filePath);
            return true; // Process it anyway if we can't check
        }
    }

    /// <summary>
    /// Determines if a member should be documented based on its accessibility and the target visibility.
    /// </summary>
    private bool ShouldDocument(string accessibility, MemberVisibility visibility)
    {
        return accessibility.ToLowerInvariant() switch
        {
            "public" => visibility.HasFlag(MemberVisibility.Public),
            "private" => visibility.HasFlag(MemberVisibility.Private),
            "protected" => visibility.HasFlag(MemberVisibility.Protected),
            "internal" => visibility.HasFlag(MemberVisibility.Internal),
            "protected internal" => visibility.HasFlag(MemberVisibility.ProtectedInternal),
            "private protected" => visibility.HasFlag(MemberVisibility.PrivateProtected),
            _ => false
        };
    }

    /// <summary>
    /// Executes a batch of workloads using the agentic architecture.
    /// </summary>
    /// <param name="repositoryUrl">Repository URL to process.</param>
    /// <param name="solutionPath">Path to solution file.</param>
    /// <param name="ignoreProjects">Set of project names to ignore.</param>
    /// <param name="progress">Progress reporter for UI updates.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Batch workload result with summary of all operations.</returns>
    public async Task<BatchWorkloadResult> ExecuteBatchAsync(
        string repositoryUrl,
        string? solutionPath = null,
        HashSet<string>? ignoreProjects = null,
        IProgress<int>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var results = new List<WorkloadResult>();
        var batchResult = new BatchWorkloadResult { WorkloadResults = results };

        // Use configuration values if parameters not provided
        var effectiveSolutionPath = solutionPath ?? _workloadConfig.SolutionPath;
        var effectiveIgnoreProjects = ignoreProjects ?? _workloadConfig.IgnoreProjects;

        _logger.LogInformation("Starting AGENTIC workload orchestration for repository {RepositoryUrl}", repositoryUrl);
        _logger.LogInformation("Using solution path: {SolutionPath}", effectiveSolutionPath);

        // Variables for database tracking and workload execution
        WorkloadRunRecord? runRecord = null;
        IServiceScope? scope = null;
        IDataService? dataService = null;
        List<string> allFilesToProcess = new();
        List<string> filesToProcess = new();
        string branchName = string.Empty;

        try
        {
            // Start database tracking
            scope = _serviceProvider.CreateScope();
            dataService = scope.ServiceProvider.GetRequiredService<IDataService>();

            var configJson = JsonSerializer.Serialize(new
            {
                AgenticMode = true,
                BatchSize = _workloadConfig.BatchSize,
                ValidateBuilds = _workloadConfig.ValidateBuilds,
                MaxBuildRetries = _workloadConfig.MaxBuildRetries
            });

            var workloadType = typeof(TWorkload).Name.Replace("Workload", "");
            runRecord = await dataService.StartRunAsync(
                workloadType: $"Agentic{workloadType}",
                repositoryUrl: repositoryUrl,
                branchName: $"moonlight/{DateTime.UtcNow:yyyy-MM-dd-HHmmss}-agentic-{workloadType.ToLower()}",
                modelName: "Multi-Agent",
                serverUrl: "Agentic",
                configurationJson: configJson,
                cancellationToken: cancellationToken);

            _logger.LogInformation("Started database tracking for run {RunId}", runRecord.RunId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to start database tracking, continuing without it");
        }

        try
        {
            // Step 0: Ensure container is running
            _logger.LogInformation("Step 0: Ensuring AI container is running...");
            var containerReady = await _containerManager.EnsureContainerRunningAsync(cancellationToken);
            if (!containerReady)
            {
                _logger.LogError("AI container is not running and could not be started");
                batchResult.Success = false;
                batchResult.Summary = "AI container is not running";
                return batchResult;
            }

            // Step 1: Clone/pull repository
            _logger.LogInformation("Step 1: Preparing repository...");
            var repoConfig = new RepositoryConfiguration { RepositoryUrl = repositoryUrl };
            var repositoryPath = await _gitManager.CloneOrPullAsync(repoConfig, cancellationToken);

            // Step 2: Get files to process
            _logger.LogInformation("Step 2: Finding files needing work...");

            // Determine workload type string from TWorkload
            var tempWorkload = new TWorkload();
            var workloadTypeString = tempWorkload.WorkloadType;

            allFilesToProcess = await _workloadScheduler.SelectFilesForWorkloadAsync(
                repositoryPath,
                repoConfig,
                workloadTypeString,
                effectiveIgnoreProjects,
                cancellationToken);

            if (!allFilesToProcess.Any())
            {
                _logger.LogInformation("No files found needing work");
                batchResult.Success = true;
                batchResult.Summary = "No files found needing work";
                return batchResult;
            }

            _logger.LogInformation("Found {Count} files needing work", allFilesToProcess.Count);

            // Report target batch size for progress tracking
            _logger.LogInformation("Target: {BatchSize} modified files from {TotalCount} available files",
                _workloadConfig.BatchSize, allFilesToProcess.Count);

            // Report initial progress (negative number = total batch size)
            progress?.Report(-_workloadConfig.BatchSize);

            // Update database with file counts
            if (runRecord != null && dataService != null)
            {
                runRecord.TotalFilesDiscovered = allFilesToProcess.Count;
                runRecord.FilesSelected = 0; // Will be updated as we process
                await dataService.UpdateRunAsync(runRecord, cancellationToken);
            }

            // Step 3: Create git branch
            _logger.LogInformation("Step 3: Creating git branch...");
            branchName = runRecord?.BranchName ?? $"moonlight/{DateTime.UtcNow:yyyy-MM-dd-HHmmss}-agentic";
            await _gitManager.CreateBranchAsync(repositoryPath, branchName, cancellationToken);

            // Step 4: Execute workloads using agentic architecture
            _logger.LogInformation("Step 4: Processing files serially until {BatchSize} files are modified...", _workloadConfig.BatchSize);
            var allModifiedFiles = new List<string>();
            var successfulWorkloads = 0;

            // Process files until we reach batch size of MODIFIED files (not just evaluated files)
            int fileIndex = 0;
            while (fileIndex < allFilesToProcess.Count &&
                   results.Count(r => r.IsSuccess && r.ModifiedFiles.Any()) < _workloadConfig.BatchSize)
            {
                var filePath = allFilesToProcess[fileIndex];
                fileIndex++;

                // Check for cancellation before processing each file
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning("Workload cancelled before processing file {FilePath}", filePath);
                    break;
                }

                // Pre-check: Does this file actually need work?
                // This avoids wasting resources running multiple agents on files that don't need changes
                var needsWork = await FileNeedsWorkAsync(repositoryPath, filePath, cancellationToken);
                if (!needsWork)
                {
                    _logger.LogInformation("File {FilePath} does not need work - skipping agentic orchestration", filePath);
                    continue; // Skip to next file without counting as success
                }

                try
                {
                    // Create workload for this file
                    var workload = new TWorkload
                    {
                        RepositoryUrl = repositoryUrl
                    };

                    // Set FilePath and SolutionPath via reflection (these properties exist on CodeDocWorkload and CodeCleanupWorkload)
                    var filePathProp = typeof(TWorkload).GetProperty("FilePath");
                    filePathProp?.SetValue(workload, filePath);

                    var solutionPathProp = typeof(TWorkload).GetProperty("SolutionPath");
                    solutionPathProp?.SetValue(workload, effectiveSolutionPath);

                    var currentModifiedCount = results.Count(r => r.IsSuccess && r.ModifiedFiles.Any());
                    _logger.LogInformation("Processing file {FilePath} (evaluated: {Evaluated}, modified: {Modified}/{Target}) with multi-agent orchestration",
                        filePath, fileIndex, currentModifiedCount, _workloadConfig.BatchSize);

                    // Execute via senior engineer (orchestrates multiple juniors, selects best result)
                    var agentResult = await _seniorEngineer.OrchestrateWorkloadAsync(
                        workload,
                        repositoryPath,
                        runRecord?.Id ?? Guid.NewGuid(),
                        cancellationToken);

                    // Use the best result selected by the senior engineer
                    var result = agentResult.WorkloadResult;
                    result.BranchName = branchName;
                    results.Add(result);

                    if (result.IsSuccess && result.ModifiedFiles.Any())
                    {
                        allModifiedFiles.AddRange(result.ModifiedFiles);
                        successfulWorkloads++;
                    }

                    // Track agent result in database
                    if (dataService != null && runRecord != null)
                    {
                        try
                        {
                            // Create file result record
                            var fileResult = new FileResultRecord
                            {
                                ResultId = Guid.NewGuid(),
                                WorkloadRunId = runRecord.Id,
                                FilePath = filePath,
                                StartTime = result.Workload.Statistics.StartedAt ?? DateTime.UtcNow,
                                EndTime = result.Workload.Statistics.CompletedAt,
                                Success = result.IsSuccess,
                                WasModified = result.ModifiedFiles.Any(),
                                BuildPassed = result.Statistics?.BuildFailures == 0,
                                ErrorMessage = result.IsSuccess ? null : result.Summary
                            };
                            await dataService.AddFileResultAsync(fileResult, cancellationToken);

                            // Track this agent result
                            var agentResultRecord = new AgentResultRecord
                            {
                                Id = Guid.NewGuid(),
                                FileResultId = fileResult.Id,
                                JuniorEngineerName = agentResult.JuniorEngineerName,
                                ModelName = agentResult.ModelName,
                                WasSelected = true, // This is the winner
                                EvaluationScore = agentResult.EvaluationScore,
                                EvaluationReason = agentResult.EvaluationReason,
                                TotalTokens = agentResult.Metrics.TotalTokens,
                                BuildFailures = agentResult.Metrics.BuildFailures,
                                SanitizationFixes = agentResult.Metrics.SanitizationFixes,
                                Duration = agentResult.Metrics.Duration ?? TimeSpan.Zero
                            };
                            await dataService.AddAgentResultAsync(agentResultRecord, cancellationToken);
                        }
                        catch (Exception dbEx)
                        {
                            _logger.LogWarning(dbEx, "Failed to track agent result in database");
                        }
                    }

                    // Update database after each file completes
                    if (runRecord != null && dataService != null)
                    {
                        try
                        {
                            runRecord.FilesSelected = fileIndex; // Track number of files evaluated
                            runRecord.FilesSuccessful = results.Count(r => r.IsSuccess && r.ModifiedFiles.Any());
                            runRecord.FilesFailed = results.Count(r => !r.IsSuccess);
                            runRecord.FilesSkipped = results.Count(r => r.IsSuccess && !r.ModifiedFiles.Any());
                            runRecord.TotalBuildFailures = results.Sum(r => r.Statistics?.BuildFailures ?? 0);
                            runRecord.TotalBuildRetries = results.Sum(r => r.Statistics?.BuildRetries ?? 0);
                            runRecord.TotalPromptTokens = results.Sum(r => r.Statistics?.TotalPromptTokens ?? 0);
                            runRecord.TotalResponseTokens = results.Sum(r => r.Statistics?.TotalResponseTokens ?? 0);
                            runRecord.TotalItemsDocumented = results.Sum(r => r.Statistics?.ItemsModified ?? 0);
                            runRecord.TotalSanitizationFixes = results.Sum(r => r.Statistics?.TotalSanitizationFixes ?? 0);

                            await dataService.UpdateRunAsync(runRecord, cancellationToken);
                        }
                        catch (Exception dbEx)
                        {
                            _logger.LogWarning(dbEx, "Failed to update database after file completion");
                        }
                    }

                    // Report progress (only count modified files)
                    var modifiedCount = results.Count(r => r.IsSuccess && r.ModifiedFiles.Any());
                    progress?.Report(modifiedCount);
                }
                catch (Exception ex)
                {
                    _logger.LogError(ex, "Error executing agentic workload for file {FilePath}", filePath);

                    var failedWorkload = new TWorkload();
                    var filePathProp = typeof(TWorkload).GetProperty("FilePath");
                    filePathProp?.SetValue(failedWorkload, filePath);

                    results.Add(new WorkloadResult
                    {
                        Workload = failedWorkload,
                        State = WorkloadState.Failed,
                        Summary = $"Agentic workload execution failed: {ex.Message}"
                    });

                    // Report progress
                    var modifiedCount = results.Count(r => r.IsSuccess && r.ModifiedFiles.Any());
                    progress?.Report(modifiedCount);
                }

                // Check for cancellation after each file
                if (cancellationToken.IsCancellationRequested)
                {
                    _logger.LogWarning("Workload cancellation requested. Processed {Processed}/{Total} files. Saving completed work...",
                        fileIndex + 1, filesToProcess.Count);
                    break;
                }
            }

            // Step 5: Commit all changes if any workloads succeeded
            if (allModifiedFiles.Any())
            {
                _logger.LogInformation("Step 5: Committing {Count} modified files from {SuccessCount} workloads",
                    allModifiedFiles.Distinct().Count(), successfulWorkloads);

                var workloadType = typeof(TWorkload).Name.Replace("Workload", "");
                var commitMessage = $"Agentic {workloadType} - {DateTime.UtcNow:yyyy-MM-dd}\n\n" +
                                    $"Processed {successfulWorkloads} file(s) using multi-agent orchestration\n" +
                                    $"Modified {allModifiedFiles.Distinct().Count()} file(s)";

                await _gitManager.CommitChangesAsync(repositoryPath, commitMessage, allModifiedFiles.Distinct(), cancellationToken);

                _logger.LogInformation("Step 6: Pushing branch...");
                await _gitManager.PushBranchAsync(repositoryPath, branchName, cancellationToken);

                _logger.LogInformation("Step 7: Creating pull request...");
                try
                {
                    var prRepoConfig = new RepositoryConfiguration { RepositoryUrl = repositoryUrl };
                    var prTitle = $"[MoonlightAI Agentic] {workloadType} - {DateTime.UtcNow:yyyy-MM-dd}";
                    var prBody = $"Automated {workloadType.ToLower()} by MoonlightAI using multi-agent architecture\n\n" +
                                $"**Files processed:** {successfulWorkloads} (evaluated {results.Count} files)\n" +
                                $"**Total changes:** {allModifiedFiles.Distinct().Count()} file(s)\n" +
                                $"**Architecture:** Multi-agent (senior engineer + junior engineers)\n";

                    var prUrl = await _gitManager.CreatePullRequestAsync(prRepoConfig, branchName, prTitle, prBody, cancellationToken);
                    batchResult.PullRequestUrl = prUrl;

                    if (runRecord != null && dataService != null)
                    {
                        runRecord.PullRequestUrl = prUrl;
                        await dataService.UpdateRunAsync(runRecord, cancellationToken);
                    }

                    _logger.LogInformation("Pull request created: {PrUrl}", prUrl);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to create pull request");
                }
            }
            else
            {
                _logger.LogInformation("No files were modified, skipping commit and PR creation");
            }

            // Final database update
            if (runRecord != null && dataService != null)
            {
                try
                {
                    runRecord.EndTime = DateTime.UtcNow;
                    runRecord.Success = results.Any(r => r.IsSuccess && r.ModifiedFiles.Any());
                    await dataService.UpdateRunAsync(runRecord, cancellationToken);
                }
                catch (Exception dbEx)
                {
                    _logger.LogWarning(dbEx, "Failed final database update");
                }
            }

            batchResult.Success = results.Any(r => r.IsSuccess && r.ModifiedFiles.Any());
            batchResult.Summary = $"Agentic orchestration completed: {successfulWorkloads} files successfully processed";

            _logger.LogInformation("Agentic workload orchestration completed. Success: {Success}", batchResult.Success);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation("Agentic workload cancelled by user");
            batchResult.Success = false;
            batchResult.Summary = "Cancelled by user";
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error during agentic workload orchestration");
            batchResult.Success = false;
            batchResult.Summary = $"Error: {ex.Message}";
        }
        finally
        {
            // Cleanup
            scope?.Dispose();

            // Cleanup container if configured
            try
            {
                await _containerManager.CleanupContainerAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to cleanup container");
            }
        }

        return batchResult;
    }
}
