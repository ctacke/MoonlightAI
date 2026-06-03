using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MoonlightAI.CLI.UI;
using MoonlightAI.Core;
using MoonlightAI.Core.Analysis;
using MoonlightAI.Core.Build;
using MoonlightAI.Core.Configuration;
using MoonlightAI.Core.Containerization;
using MoonlightAI.Core.Data;
using MoonlightAI.Core.Git;
using MoonlightAI.Core.Models;
using MoonlightAI.Core.Orchestration;
using MoonlightAI.Core.Prompts;
using MoonlightAI.Core.Reporting;
using MoonlightAI.Core.Servers;
using MoonlightAI.Core.TestGeneration;
using MoonlightAI.Core.TestGeneration.Providers;
using MoonlightAI.Core.Workloads;
using MoonlightAI.Core.Workloads.Runners;

// Create appsettings.json with placeholder values if it doesn't exist
EnsureAppSettingsExists(Directory.GetCurrentDirectory());

// Build configuration
var configuration = new ConfigurationBuilder()
    .SetBasePath(Directory.GetCurrentDirectory())
    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
    .AddJsonFile($"appsettings.{Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT") ?? "Production"}.json", optional: true)
    .Build();

// Bind configurations
var aiServerConfig = new AIServerConfiguration();
configuration.GetSection(AIServerConfiguration.SectionName).Bind(aiServerConfig);

var gitHubConfig = new GitHubConfiguration();
configuration.GetSection(GitHubConfiguration.SectionName).Bind(gitHubConfig);

var repoConfig = new RepositoryConfigurations
{
    Repositories = configuration.GetSection("Repositories").Get<List<RepositoryConfiguration>>() ?? new List<RepositoryConfiguration>()
};

var containerConfig = new ContainerConfiguration();
configuration.GetSection(ContainerConfiguration.SectionName).Bind(containerConfig);

var workloadConfig = new WorkloadConfiguration();
configuration.GetSection(WorkloadConfiguration.SectionName).Bind(workloadConfig);

var databaseConfig = new DatabaseConfiguration();
configuration.GetSection(DatabaseConfiguration.SectionName).Bind(databaseConfig);

var promptConfig = new PromptConfiguration();
configuration.GetSection(PromptConfiguration.SectionName).Bind(promptConfig);

var testGenConfig = new TestGenerationModelConfiguration();
configuration.GetSection(TestGenerationModelConfiguration.SectionName).Bind(testGenConfig);

// Create Terminal UI
using var ui = new MoonlightTerminalUI(aiServerConfig, repoConfig, workloadConfig, containerConfig, databaseConfig);

// Overlay test-generation config from environment variable if set
if (string.IsNullOrWhiteSpace(testGenConfig.ApiKey))
{
    var envKey = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
    if (!string.IsNullOrWhiteSpace(envKey))
        testGenConfig.ApiKey = envKey;
}

// Configure services
var services = new ServiceCollection();

// Add logging with Terminal UI logger
services.AddLogging(builder =>
{
    builder.AddProvider(new TerminalUILoggerProvider(ui, LogLevel.Information));
    builder.SetMinimumLevel(LogLevel.Information);

    // Suppress Entity Framework SQL command logging
    builder.AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning);
});

// Register configurations
services.AddSingleton(aiServerConfig);
services.AddSingleton(gitHubConfig);
services.AddSingleton(repoConfig);
services.AddSingleton(containerConfig);
services.AddSingleton(workloadConfig);
services.AddSingleton(databaseConfig);
services.AddSingleton(promptConfig);
services.AddSingleton(testGenConfig);

// Register HttpClient and AI Server
services.AddHttpClient<IAIServer, CodeLlamaServer>();

// Register Container Manager
services.AddSingleton<IContainerManager, DockerContainerManager>();

// Register Workload Scheduler
services.AddSingleton<IWorkloadScheduler, WorkloadScheduler>();

// Register Build Validator
services.AddSingleton<IBuildValidator, DotNetBuildValidator>();

// Register Database
services.AddDbContext<MoonlightDbContext>(options =>
{
    options.UseSqlite($"Data Source={databaseConfig.DatabasePath}");
    if (databaseConfig.EnableDetailedLogging)
    {
        options.EnableSensitiveDataLogging();
        options.EnableDetailedErrors();
    }
    else
    {
        // Suppress SQL command logging
        options.ConfigureWarnings(warnings => warnings.Ignore(Microsoft.EntityFrameworkCore.Diagnostics.RelationalEventId.CommandExecuted));
    }
});
services.AddScoped<IDataService, SQLiteDataService>();

// Register Reporting
services.AddScoped<IReporter, ModelComparisonReporter>();

// Register Core Services
services.AddSingleton<WorkloadOrchestrator>();
services.AddSingleton<IGitManager, GitManager>();
services.AddSingleton<RepositoryManager>();
services.AddSingleton<ICodeAnalyzer, RoslynCodeAnalyzer>();
services.AddSingleton<PromptService>();
services.AddSingleton<CodeDocSanitizer>();

// Register Workload Runners
services.AddSingleton<CodeDocWorkloadRunner>();
services.AddSingleton<CodeCleanupWorkloadRunner>();
services.AddSingleton<UnitTestWorkloadRunner>();

// Register Test Generation services
services.AddHttpClient<ITestGenerationModel, ClaudeTestGenerationModel>();
services.AddSingleton<ITestProjectManager, TestProjectManager>();
services.AddSingleton<ITestRunner, DotNetTestRunner>();
services.AddSingleton<UnitTestOrchestrator>();

// Build service provider
var serviceProvider = services.BuildServiceProvider();

// Cancellation token holder for workload cancellation
var cancellationHolder = new WorkloadCancellationHolder();

// Initialize database
try
{
    using (var scope = serviceProvider.CreateScope())
    {
        var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
        await dataService.InitializeAsync();

        ui.AppendLog("Database initialized successfully");

        // Load initial model statistics for the configured model
        var modelComparison = await dataService.GetModelComparisonAsync();
        if (modelComparison.TryGetValue(aiServerConfig.ModelName, out var modelStats))
        {
            ui.UpdateModelStatistics(modelStats);
        }
    }
}
catch (Exception ex)
{
    ui.AppendLog($"ERROR: Failed to initialize database: {ex.Message}");
    ui.AppendLog("Press Ctrl+C to exit");
    ui.Run();
    return 1;
}

// Handle commands from UI
ui.CommandEntered += async (sender, command) =>
{
    await HandleCommandAsync(command, ui, serviceProvider, repoConfig, cancellationHolder);
};

// Show welcome message
ui.AppendLog("═══════════════════════════════════════════════════════════════");
ui.AppendLog("  MoonlightAI - Your AI-Powered Code Assistant");
ui.AppendLog("═══════════════════════════════════════════════════════════════");
ui.AppendLog("");
ui.AppendLog("Available Commands:");
ui.AppendLog("  run doc      - Run code documentation workload");
ui.AppendLog("  run cleanup  - Run code cleanup workload");
ui.AppendLog("  run tests    - Run unit test generation workload");
ui.AppendLog("  config repo      - Set the target repository");
ui.AppendLog("  config solution  - Set solution path (or click Solution in header)");
ui.AppendLog("  stop             - Stop current workload (saves completed work)");
ui.AppendLog("  report       - View model comparison report");
ui.AppendLog("  stats        - Show current statistics");
ui.AppendLog("  batch X      - Set batch size to X files");
ui.AppendLog("  clear        - Clear log output");
ui.AppendLog("  exit         - Exit application");
ui.AppendLog("");
ui.AppendLog("Type a command and press Enter to execute.");
ui.AppendLog("═══════════════════════════════════════════════════════════════");

// Run the Terminal UI
ui.Run();

return 0;

// Command handler
static async Task HandleCommandAsync(string command, MoonlightTerminalUI ui, ServiceProvider serviceProvider, RepositoryConfigurations repoConfig, WorkloadCancellationHolder cancellationHolder)
{
    var cmd = command.Trim().ToLowerInvariant();

    try
    {
        // Handle 'config' command with subcommands
        if (cmd.StartsWith("config "))
        {
            var parts = command.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                ui.AppendLog("ERROR: 'config' requires a subcommand. Usage: config repo");
                return;
            }

            switch (parts[1].ToLowerInvariant())
            {
                case "repo":
                    HandleConfigRepo(ui, repoConfig);
                    break;

                case "solution":
                    HandleConfigSolution(ui, serviceProvider, repoConfig);
                    break;

                default:
                    ui.AppendLog($"ERROR: Unknown config target '{parts[1]}'. Available: repo, solution");
                    break;
            }
            return;
        }

        // Handle 'run' command with subcommands
        if (cmd.StartsWith("run "))
        {
            var parts = command.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2)
            {
                ui.AppendLog("ERROR: 'run' requires a workload type. Usage: run <doc|cleanup>");
                return;
            }

            var workloadType = parts[1].ToLowerInvariant();

            if (cancellationHolder.CancellationTokenSource != null)
            {
                ui.AppendLog("ERROR: A workload is already running. Use 'stop' to cancel it first.");
                return;
            }

            cancellationHolder.CancellationTokenSource = new CancellationTokenSource();

            switch (workloadType)
            {
                case "doc":
                case "documentation":
                    await ExecuteDocumentationWorkloadAsync(ui, serviceProvider, repoConfig, cancellationHolder.CancellationTokenSource.Token);
                    break;

                case "cleanup":
                case "clean":
                    await ExecuteCleanupWorkloadAsync(ui, serviceProvider, repoConfig, cancellationHolder.CancellationTokenSource.Token);
                    break;

                case "tests":
                case "test":
                case "unittests":
                    await ExecuteUnitTestWorkloadAsync(ui, serviceProvider, repoConfig, cancellationHolder.CancellationTokenSource.Token);
                    break;

                default:
                    ui.AppendLog($"ERROR: Unknown workload type '{workloadType}'. Available: doc, cleanup, tests");
                    break;
            }

            cancellationHolder.CancellationTokenSource?.Dispose();
            cancellationHolder.CancellationTokenSource = null;
            return;
        }

        switch (cmd)
        {
            case "stop":
                if (cancellationHolder.CancellationTokenSource == null)
                {
                    ui.AppendLog("No workload is currently running.");
                }
                else
                {
                    ui.AppendLog("Requesting workload cancellation...");
                    ui.AppendLog("Completing current file and saving progress...");
                    cancellationHolder.CancellationTokenSource.Cancel();
                }
                break;

            case "report":
                await DisplayComparisonReportAsync(ui, serviceProvider);
                break;

            case "stats":
                await DisplayStatisticsAsync(ui, serviceProvider);
                break;

            case "clear":
                // Clear log - this is a bit tricky with Terminal.Gui, so we'll just add a separator
                ui.AppendLog("");
                ui.AppendLog("═══════════════════════════════════════════════════════════════");
                ui.AppendLog("");
                break;

            case "exit":
            case "quit":
                ui.AppendLog("Shutting down MoonlightAI...");
                ui.Stop();
                break;

            case "help":
            case "?":
                ui.AppendLog("");
                ui.AppendLog("Available Commands:");
                ui.AppendLog("  run doc      - Run code documentation workload");
                ui.AppendLog("  run cleanup  - Run code cleanup workload");
                ui.AppendLog("  run tests    - Run unit test generation workload (requires ANTHROPIC_API_KEY)");
                ui.AppendLog("  config repo      - Set the target repository (URL or local path)");
                ui.AppendLog("  config solution  - Set solution path (or click Solution in header)");
                ui.AppendLog("  stop             - Stop current workload (saves completed work)");
                ui.AppendLog("  report       - View model comparison report");
                ui.AppendLog("  stats        - Show current statistics");
                ui.AppendLog("  batch X      - Set batch size to X files");
                ui.AppendLog("  clear        - Clear log output");
                ui.AppendLog("  exit         - Exit application");
                ui.AppendLog("");
                break;

            default:
                // Check if it's a batch command
                if (cmd.StartsWith("batch "))
                {
                    var parts = command.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length == 2 && int.TryParse(parts[1], out int newBatchSize))
                    {
                        if (newBatchSize > 0)
                        {
                            var workloadConfig = serviceProvider.GetRequiredService<WorkloadConfiguration>();
                            workloadConfig.BatchSize = newBatchSize;
                            ui.AppendLog($"Batch size updated to {newBatchSize} files.");
                            ui.UpdateStatus();
                        }
                        else
                        {
                            ui.AppendLog("ERROR: Batch size must be greater than 0.");
                        }
                    }
                    else
                    {
                        ui.AppendLog("ERROR: Invalid batch command. Usage: batch <number>");
                    }
                }
                else
                {
                    ui.AppendLog($"Unknown command: '{command}'. Type 'help' for available commands.");
                }
                break;
        }
    }
    catch (Exception ex)
    {
        ui.AppendLog($"ERROR: {ex.Message}");
    }
}

static async Task ExecuteDocumentationWorkloadAsync(MoonlightTerminalUI ui, ServiceProvider serviceProvider, RepositoryConfigurations repoConfig, CancellationToken cancellationToken)
{
    ui.SetStatus("Running workload... (type 'stop' to cancel)");
    ui.AppendLog("Starting code documentation workload...");

    // Get initial statistics
    int initialRunCount = 0;
    int initialFileCount = 0;
    using (var scope = serviceProvider.CreateScope())
    {
        var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
        var allRuns = await dataService.GetAllRunsAsync();
        initialRunCount = allRuns.Count;
        initialFileCount = allRuns.Sum(r => r.FilesSuccessful + r.FilesFailed);
    }

    var orchestrator = serviceProvider.GetRequiredService<WorkloadOrchestrator>();

    // Track progress during execution
    int filesProcessedThisRun = 0;
    int batchTotal = 0;
    var progressCallback = new Progress<int>(async value =>
    {
        // Negative value indicates batch total (sent at start)
        if (value < 0)
        {
            batchTotal = -value;
            ui.UpdateBatchProgress(0, batchTotal);
        }
        else
        {
            // Positive value indicates files completed
            filesProcessedThisRun = value;
            ui.UpdateStatistics(initialRunCount + 1, initialFileCount + filesProcessedThisRun);
            ui.UpdateBatchProgress(filesProcessedThisRun, batchTotal);

            // Refresh model statistics from database after each file
            using (var scope = serviceProvider.CreateScope())
            {
                try
                {
                    var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
                    var modelComparison = await dataService.GetModelComparisonAsync();
                    var aiConfig = serviceProvider.GetRequiredService<AIServerConfiguration>();
                    if (modelComparison.TryGetValue(aiConfig.ModelName, out var modelStats))
                    {
                        ui.UpdateModelStatistics(modelStats);
                    }
                }
                catch (Exception ex)
                {
                    // Don't let database errors stop progress updates
                    ui.AppendLog($"Warning: Failed to refresh model statistics: {ex.Message}");
                }
            }
        }
    });

    try
    {
        // Get repository URL from configuration
        var repositoryUrl = repoConfig.Repositories.FirstOrDefault()?.RepositoryUrl;
        if (string.IsNullOrEmpty(repositoryUrl))
        {
            ui.AppendLog("ERROR: No repository configured in appsettings.json");
            ui.SetStatus("Idle");
            return;
        }

        // Execute code documentation for the repository with progress updates
        // Solution path and ignore projects come from workload configuration
        var result = await orchestrator.ExecuteCodeDocumentationAsync(
            repositoryUrl: repositoryUrl,
            solutionPath: null, // Uses configuration value
            ignoreProjects: null, // Uses configuration value
            progress: progressCallback,
            cancellationToken: cancellationToken);

        ui.AppendLog("");
        if (cancellationToken.IsCancellationRequested)
        {
            ui.AppendLog($"Workload STOPPED by user: {result.Summary}");
        }
        else
        {
            ui.AppendLog($"Workload completed: {result.Summary}");
        }

        if (!string.IsNullOrEmpty(result.PullRequestUrl))
        {
            ui.AppendLog($"Pull Request: {result.PullRequestUrl}");
        }
    }
    catch (OperationCanceledException)
    {
        ui.AppendLog("");
        ui.AppendLog("Workload cancelled. Completed files have been saved and committed.");
    }
    catch (Exception ex)
    {
        ui.AppendLog("");
        ui.AppendLog($"ERROR: {ex.Message}");
    }

    ui.SetStatus("Idle");
    ui.ClearBatchProgress();

    // Final statistics and model stats update from database
    using (var scope = serviceProvider.CreateScope())
    {
        var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
        var allRuns = await dataService.GetAllRunsAsync();
        var totalFiles = allRuns.Sum(r => r.FilesSuccessful + r.FilesFailed);
        ui.UpdateStatistics(allRuns.Count, totalFiles);

        // Refresh model statistics after run completes
        var modelComparison = await dataService.GetModelComparisonAsync();
        if (modelComparison.TryGetValue(serviceProvider.GetRequiredService<AIServerConfiguration>().ModelName, out var modelStats))
        {
            ui.UpdateModelStatistics(modelStats);
        }
    }
}

static async Task ExecuteCleanupWorkloadAsync(MoonlightTerminalUI ui, ServiceProvider serviceProvider, RepositoryConfigurations repoConfig, CancellationToken cancellationToken)
{
    ui.SetStatus("Running cleanup workload... (type 'stop' to cancel)");
    ui.AppendLog("Starting code cleanup workload...");

    // Get initial statistics
    int initialRunCount = 0;
    int initialFileCount = 0;
    using (var scope = serviceProvider.CreateScope())
    {
        var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
        var allRuns = await dataService.GetAllRunsAsync();
        initialRunCount = allRuns.Count;
        initialFileCount = allRuns.Sum(r => r.FilesSuccessful + r.FilesFailed);
    }

    var orchestrator = serviceProvider.GetRequiredService<WorkloadOrchestrator>();

    // Track progress during execution
    int filesProcessedThisRun = 0;
    int batchTotal = 0;
    var progressCallback = new Progress<int>(async value =>
    {
        // Negative value indicates batch total (sent at start)
        if (value < 0)
        {
            batchTotal = -value;
            ui.UpdateBatchProgress(0, batchTotal);
        }
        else
        {
            // Positive value indicates files completed
            filesProcessedThisRun = value;
            ui.UpdateStatistics(initialRunCount + 1, initialFileCount + filesProcessedThisRun);
            ui.UpdateBatchProgress(filesProcessedThisRun, batchTotal);

            // Refresh model statistics from database after each file
            using (var scope = serviceProvider.CreateScope())
            {
                try
                {
                    var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
                    var modelComparison = await dataService.GetModelComparisonAsync();
                    var aiConfig = serviceProvider.GetRequiredService<AIServerConfiguration>();
                    if (modelComparison.TryGetValue(aiConfig.ModelName, out var modelStats))
                    {
                        ui.UpdateModelStatistics(modelStats);
                    }
                }
                catch (Exception ex)
                {
                    // Don't let database errors stop progress updates
                    ui.AppendLog($"Warning: Failed to refresh model statistics: {ex.Message}");
                }
            }
        }
    });

    try
    {
        // Get repository URL from configuration
        var repositoryUrl = repoConfig.Repositories.FirstOrDefault()?.RepositoryUrl;
        if (string.IsNullOrEmpty(repositoryUrl))
        {
            ui.AppendLog("ERROR: No repository configured in appsettings.json");
            ui.SetStatus("Idle");
            return;
        }

        // Execute code cleanup for the repository with progress updates
        // Solution path and ignore projects come from workload configuration
        var result = await orchestrator.ExecuteCodeCleanupAsync(
            repositoryUrl: repositoryUrl,
            solutionPath: null, // Uses configuration value
            ignoreProjects: null, // Uses configuration value
            progress: progressCallback,
            cancellationToken: cancellationToken);

        ui.AppendLog("");
        if (cancellationToken.IsCancellationRequested)
        {
            ui.AppendLog($"Workload STOPPED by user: {result.Summary}");
        }
        else
        {
            ui.AppendLog($"Workload completed: {result.Summary}");
        }

        if (!string.IsNullOrEmpty(result.PullRequestUrl))
        {
            ui.AppendLog($"Pull Request: {result.PullRequestUrl}");
        }
    }
    catch (OperationCanceledException)
    {
        ui.AppendLog("");
        ui.AppendLog("Workload cancelled. Completed files have been saved and committed.");
    }
    catch (Exception ex)
    {
        ui.AppendLog("");
        ui.AppendLog($"ERROR: {ex.Message}");
    }

    ui.SetStatus("Idle");
    ui.ClearBatchProgress();

    // Final statistics and model stats update from database
    using (var scope = serviceProvider.CreateScope())
    {
        var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
        var allRuns = await dataService.GetAllRunsAsync();
        var totalFiles = allRuns.Sum(r => r.FilesSuccessful + r.FilesFailed);
        ui.UpdateStatistics(allRuns.Count, totalFiles);

        // Refresh model statistics after run completes
        var modelComparison = await dataService.GetModelComparisonAsync();
        if (modelComparison.TryGetValue(serviceProvider.GetRequiredService<AIServerConfiguration>().ModelName, out var modelStats))
        {
            ui.UpdateModelStatistics(modelStats);
        }
    }
}

static async Task ExecuteUnitTestWorkloadAsync(MoonlightTerminalUI ui, ServiceProvider serviceProvider, RepositoryConfigurations repoConfig, CancellationToken cancellationToken)
{
    ui.SetStatus("Running unit test generation... (type 'stop' to cancel)");
    ui.AppendLog("Starting unit test generation workload...");

    var orchestrator = serviceProvider.GetRequiredService<UnitTestOrchestrator>();
    var testGenConfig = serviceProvider.GetRequiredService<TestGenerationModelConfiguration>();

    if (string.IsNullOrWhiteSpace(testGenConfig.ApiKey))
    {
        ui.AppendLog("ERROR: No API key configured for test generation.");
        ui.AppendLog("Set 'TestGeneration.ApiKey' in appsettings.json or the ANTHROPIC_API_KEY environment variable.");
        ui.SetStatus("Idle");
        return;
    }

    var repositoryUrl = repoConfig.Repositories.FirstOrDefault()?.RepositoryUrl;
    if (string.IsNullOrEmpty(repositoryUrl))
    {
        ui.AppendLog("ERROR: No repository configured in appsettings.json");
        ui.SetStatus("Idle");
        return;
    }

    var repoConfiguration = repoConfig.Repositories.First();

    var progress = new Progress<string>(msg => ui.AppendLog($"  {msg}"));

    try
    {
        var result = await orchestrator.ExecuteAsync(
            repoConfiguration,
            solutionPath: null,
            ignoreProjects: null,
            progress: progress,
            cancellationToken: cancellationToken);

        ui.AppendLog("");
        ui.AppendLog($"Unit test generation complete: {result.Summary}");

        foreach (var typeResult in result.TypeResults.Where(r => r.Success && r.PullRequestUrl != null))
        {
            ui.AppendLog($"  PR for {typeResult.TypeName}: {typeResult.PullRequestUrl}");
        }

        var failed = result.TypeResults.Where(r => !r.Success).ToList();
        if (failed.Any())
        {
            ui.AppendLog($"  Failed types: {string.Join(", ", failed.Select(r => r.TypeName))}");
        }
    }
    catch (OperationCanceledException)
    {
        ui.AppendLog("");
        ui.AppendLog("Unit test generation cancelled.");
    }
    catch (Exception ex)
    {
        ui.AppendLog("");
        ui.AppendLog($"ERROR: {ex.Message}");
    }

    ui.SetStatus("Idle");
}

static async Task DisplayComparisonReportAsync(MoonlightTerminalUI ui, ServiceProvider serviceProvider)
{
    ui.AppendLog("");
    ui.AppendLog("═══════════════════════════════════════════════════════════════");
    ui.AppendLog("              Model Comparison Report");
    ui.AppendLog("═══════════════════════════════════════════════════════════════");

    using (var scope = serviceProvider.CreateScope())
    {
        var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
        var comparison = await dataService.GetModelComparisonAsync();

        if (!comparison.Any())
        {
            ui.AppendLog("No workload runs found in database.");
            ui.AppendLog("Run a workload first to see comparison data.");
            return;
        }

        var sortedModels = comparison.Values.OrderByDescending(m => m.SuccessRate).ToList();

        ui.AppendLog("");
        ui.AppendLog($"{"Model",-30} {"Runs",6} {"Success",8} {"Files",7} {"Failures",9} {"SanitFix",9}");
        ui.AppendLog(new string('-', 80));

        foreach (var model in sortedModels)
        {
            var line = $"{model.ModelName,-30} " +
                      $"{model.TotalRuns,6} " +
                      $"{model.SuccessRate,7:F1}% " +
                      $"{model.TotalFilesProcessed,7} " +
                      $"{model.TotalBuildFailures,9} " +
                      $"{model.AverageSanitizationFixesPerItem,9:F2}";

            ui.AppendLog(line);
        }

        ui.AppendLog("");
        ui.AppendLog("Legend: SanitFix = Avg sanitization fixes per item (hallucinations)");
    }

    ui.AppendLog("═══════════════════════════════════════════════════════════════");
    ui.AppendLog("");
}

static async Task DisplayStatisticsAsync(MoonlightTerminalUI ui, ServiceProvider serviceProvider)
{
    using (var scope = serviceProvider.CreateScope())
    {
        var dataService = scope.ServiceProvider.GetRequiredService<IDataService>();
        var allRuns = await dataService.GetAllRunsAsync();

        ui.AppendLog("");
        ui.AppendLog("═══════════════════════════════════════════════════════════════");
        ui.AppendLog("              Current Statistics");
        ui.AppendLog("═══════════════════════════════════════════════════════════════");
        ui.AppendLog($"Total Runs: {allRuns.Count}");
        ui.AppendLog($"Successful Runs: {allRuns.Count(r => r.Success)}");
        ui.AppendLog($"Failed Runs: {allRuns.Count(r => !r.Success)}");
        ui.AppendLog($"Total Files Processed: {allRuns.Sum(r => r.FilesSuccessful + r.FilesFailed)}");
        ui.AppendLog($"Total Sanitization Fixes: {allRuns.Sum(r => r.TotalSanitizationFixes)}");
        ui.AppendLog("═══════════════════════════════════════════════════════════════");
        ui.AppendLog("");
    }
}

static void HandleConfigSolution(MoonlightTerminalUI ui, ServiceProvider serviceProvider, RepositoryConfigurations repoConfig)
{
    var workloadConfig = serviceProvider.GetRequiredService<WorkloadConfiguration>();
    var gitHubConfig   = serviceProvider.GetRequiredService<GitHubConfiguration>();

    // Start the browser at the repos working directory, falling back to home
    var startDir = Directory.Exists(gitHubConfig.WorkingDirectory)
        ? Path.GetFullPath(gitHubConfig.WorkingDirectory)
        : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

    var chosen = ui.ShowSolutionFileBrowserDialog(startDir);
    if (chosen == null)
    {
        ui.AppendLog("Solution configuration cancelled.");
        return;
    }

    // Walk up from the solution file to find the git root
    var gitRoot = FindGitRoot(Path.GetDirectoryName(chosen) ?? chosen);

    // Store path relative to git root (forward slashes for cross-platform portability)
    var solutionStorePath = gitRoot != null
        ? Path.GetRelativePath(gitRoot, chosen).Replace('\\', '/')
        : chosen;

    workloadConfig.SolutionPath = solutionStorePath;
    var saved = UpdateSolutionInAppSettings(solutionStorePath);

    // Auto-fill repository URL from git remote origin
    if (gitRoot != null)
    {
        var remoteUrl = ReadGitRemoteUrl(gitRoot);
        if (remoteUrl != null)
        {
            if (repoConfig.Repositories.Count > 0)
                repoConfig.Repositories[0].RepositoryUrl = remoteUrl;
            else
                repoConfig.Repositories.Add(new RepositoryConfiguration { RepositoryUrl = remoteUrl });

            UpdateRepoInAppSettings(remoteUrl);
            ui.AppendLog($"Repository auto-detected: {remoteUrl}");
        }
    }

    ui.UpdateStatus();
    ui.AppendLog(saved
        ? $"Solution set to: {solutionStorePath}"
        : $"Solution set to: {solutionStorePath} (note: could not save to appsettings.json)");
}

static string? FindGitRoot(string startDir)
{
    var dir = startDir;
    while (!string.IsNullOrEmpty(dir))
    {
        if (Directory.Exists(Path.Combine(dir, ".git")))
            return dir;
        var parent = Path.GetDirectoryName(dir);
        if (parent == dir) break;
        dir = parent!;
    }
    return null;
}

static string? ReadGitRemoteUrl(string gitRoot)
{
    var configPath = Path.Combine(gitRoot, ".git", "config");
    if (!File.Exists(configPath)) return null;

    try
    {
        var content = File.ReadAllText(configPath);
        var match = System.Text.RegularExpressions.Regex.Match(
            content,
            @"\[remote\s+""origin""\][^\[]*?url\s*=\s*([^\r\n]+)",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        return match.Success ? match.Groups[1].Value.Trim() : null;
    }
    catch { return null; }
}

static bool UpdateSolutionInAppSettings(string newSolutionPath)
{
    var path = Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json");
    if (!File.Exists(path)) return false;

    try
    {
        var content = File.ReadAllText(path);
        var doc = JsonNode.Parse(content)?.AsObject();
        if (doc == null) return false;

        if (doc["Workload"]?.AsObject() is { } workload)
            workload["SolutionPath"] = newSolutionPath;
        else
            doc["Workload"] = new JsonObject { ["SolutionPath"] = newSolutionPath };

        File.WriteAllText(path, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return true;
    }
    catch { return false; }
}

static void HandleConfigRepo(MoonlightTerminalUI ui, RepositoryConfigurations repoConfig)
{
    var current = repoConfig.Repositories.FirstOrDefault()?.RepositoryUrl ?? string.Empty;
    var newValue = ui.ShowRepoConfigDialog(current);

    if (newValue == null)
    {
        ui.AppendLog("Repository configuration cancelled.");
        return;
    }

    // Update in-memory config
    if (repoConfig.Repositories.Count > 0)
        repoConfig.Repositories[0].RepositoryUrl = newValue;
    else
        repoConfig.Repositories.Add(new RepositoryConfiguration { RepositoryUrl = newValue });

    // Persist to appsettings.json
    var saved = UpdateRepoInAppSettings(newValue);

    ui.UpdateStatus();
    ui.AppendLog(saved
        ? $"Repository set to: {newValue}"
        : $"Repository set to: {newValue} (warning: could not save to appsettings.json)");
}

static bool UpdateRepoInAppSettings(string newUrl)
{
    var path = Path.Combine(Directory.GetCurrentDirectory(), "appsettings.json");
    if (!File.Exists(path))
        return false;

    try
    {
        var content = File.ReadAllText(path);
        var doc = JsonNode.Parse(content)?.AsObject();
        if (doc == null) return false;

        var repos = doc["Repositories"]?.AsArray();
        if (repos == null)
        {
            repos = new JsonArray();
            doc["Repositories"] = repos;
        }

        if (repos.Count > 0)
        {
            repos[0]!.AsObject()["RepositoryUrl"] = newUrl;
        }
        else
        {
            repos.Add(new JsonObject { ["RepositoryUrl"] = newUrl });
        }

        File.WriteAllText(path, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return true;
    }
    catch
    {
        return false;
    }
}

static void EnsureAppSettingsExists(string directory)
{
    var path = Path.Combine(directory, "appsettings.json");
    if (File.Exists(path))
        return;

    Console.WriteLine($"appsettings.json not found — creating default at {path}");
    Console.WriteLine("Edit the file to configure your GitHub PAT, repository URLs, and API keys before running workloads.");

    const string defaultContent = """
        {
          "AIServer": {
            "ServerUrl": "http://localhost:11434",
            "ModelName": "codellama:13b-instruct",
            "TimeoutSeconds": 300
          },
          "Container": {
            "UseLocalContainer": false,
            "ImageName": "moonlight-llm-server",
            "ContainerName": "moonlight-llm-server",
            "HostPort": 11434,
            "ModelsPath": "./ollama-models",
            "AutoStart": true,
            "AutoStop": true,
            "PruneAfterStop": true
          },
          "Prompts": {
            "Directory": "./prompts",
            "EnableCustomPrompts": true
          },
          "GitHub": {
            "PersonalAccessToken": "your-github-pat-here",
            "DefaultBranch": "main",
            "WorkingDirectory": "./repositories",
            "UserName": "MoonlightAI",
            "UserEmail": "moonlight@example.com"
          },
          "Repositories": [
            {
              "RepositoryUrl": "https://github.com/MyOrg/MyRepo"
            }
          ],
          "Workload": {
            "BatchSize": 10,
            "ValidateBuilds": true,
            "MaxBuildRetries": 2,
            "RevertOnBuildFailure": true,
            "SolutionPath": "path/in/repo/to/solution.slnx",
            "IgnoreProjects": [],
            "CodeDocumentation": {
              "DocumentVisibility": "Public"
            },
            "CodeCleanup": {
              "Options": {
                "RemoveUnusedVariables": true,
                "RemoveUnusedUsings": true,
                "ConvertPublicFieldsToProperties": true,
                "ReorderPrivateFields": true,
                "ExtractMagicNumbers": false,
                "SimplifyBooleanExpressions": false,
                "RemoveRedundantCode": false,
                "SimplifyStringOperations": false,
                "UseExpressionBodiedMembers": false,
                "MaxOperationsPerRun": 1
              }
            },
            "UnitTests": {
              "MaxRepairAttempts": 5,
              "MaxTypesPerRun": 10,
              "SkipTypesWithExistingTests": true
            }
          },
          "TestGeneration": {
            "Provider": "claude",
            "ApiKey": "your-anthropic-api-key-here",
            "ModelName": "claude-sonnet-4-6",
            "Temperature": 0.3,
            "MaxTokens": 4096,
            "TimeoutSeconds": 120
          },
          "Database": {
            "DatabasePath": "./moonlight.db",
            "EnableDetailedLogging": false
          },
          "Logging": {
            "LogLevel": {
              "Default": "Information",
              "Microsoft": "Warning"
            }
          }
        }
        """;

    File.WriteAllText(path, defaultContent);
}

// Helper class to hold cancellation token source
internal class WorkloadCancellationHolder
{
    public CancellationTokenSource? CancellationTokenSource { get; set; }
}
