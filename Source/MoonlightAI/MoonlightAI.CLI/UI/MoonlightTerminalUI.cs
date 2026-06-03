using MoonlightAI.Core.Configuration;
using MoonlightAI.Core.Data;
using MoonlightAI.Core.Models;
using Terminal.Gui;

namespace MoonlightAI.CLI.UI;

/// <summary>
/// Terminal UI for MoonlightAI with split-panel layout.
/// Top: Configuration and statistics
/// Middle: Scrolling workload log output
/// Bottom: Command input
/// </summary>
public class MoonlightTerminalUI : IDisposable
{
    private readonly FrameView _statusFrame;
    private readonly Label _statusLabel;
    private readonly FrameView _logFrame;
    private readonly TextView _logView;
    private readonly FrameView _inputFrame;
    private readonly TextField _inputField;
    private readonly Window _mainWindow;

    private readonly AIServerConfiguration _aiConfig;
    private readonly RepositoryConfigurations _repoConfig;
    private readonly WorkloadConfiguration _workloadConfig;
    private readonly ContainerConfiguration _containerConfig;
    private readonly DatabaseConfiguration _databaseConfig;

    // Statistics
    private int _totalRuns = 0;
    private int _filesProcessed = 0;
    private string _currentStatus = "Idle";
    private int _batchCurrent = 0;
    private int _batchTotal = 0;
    private ModelStatistics? _currentModelStats = null;

    public event EventHandler<string>? CommandEntered;

    public MoonlightTerminalUI(
        AIServerConfiguration aiConfig,
        RepositoryConfigurations repoConfig,
        WorkloadConfiguration workloadConfig,
        ContainerConfiguration containerConfig,
        DatabaseConfiguration databaseConfig)
    {
        _aiConfig = aiConfig;
        _repoConfig = repoConfig;
        _workloadConfig = workloadConfig;
        _containerConfig = containerConfig;
        _databaseConfig = databaseConfig;

        // Initialize Terminal.Gui
        Application.Init();

        // Create main window
        _mainWindow = new Window("MoonlightAI - Your AI-Powered Code Assistant")
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        // Top panel: Status and configuration (fixed height) - split into two columns
        _statusFrame = new FrameView("Configuration & Statistics")
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = 10
        };

        // Use a single label with formatted text for two-column layout
        _statusLabel = new Label("")
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill()
        };

        _statusFrame.Add(_statusLabel);

        // Clicking the Solution line (Y=4) in the config header triggers solution config
        _statusLabel.MouseClick += (e) =>
        {
            if (e.MouseEvent.Y == 4)
                CommandEntered?.Invoke(this, "config solution");
        };

        // Middle panel: Scrolling log output
        _logFrame = new FrameView("Workload Output")
        {
            X = 0,
            Y = Pos.Bottom(_statusFrame),
            Width = Dim.Fill(),
            Height = Dim.Fill() - 4 // Leave room for input at bottom
        };

        _logView = new TextView()
        {
            X = 0,
            Y = 0,
            Width = Dim.Fill(),
            Height = Dim.Fill(),
            ReadOnly = true,
            WordWrap = true
        };

        _logFrame.Add(_logView);

        // Bottom panel: Command input
        _inputFrame = new FrameView("Command")
        {
            X = 0,
            Y = Pos.Bottom(_logFrame),
            Width = Dim.Fill(),
            Height = 3
        };

        _inputField = new TextField("")
        {
            X = 1,
            Y = 0,
            Width = Dim.Fill(1),
            Height = 1
        };

        // Handle Enter key for command submission
        _inputField.KeyPress += (e) =>
        {
            if (e.KeyEvent.Key == Key.Enter)
            {
                var command = _inputField.Text?.ToString() ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(command))
                {
                    CommandEntered?.Invoke(this, command);
                    _inputField.Text = string.Empty;
                }
                e.Handled = true;
            }
        };

        _inputFrame.Add(_inputField);

        // Add all panels to main window
        _mainWindow.Add(_statusFrame, _logFrame, _inputFrame);

        // Add main window to application
        Application.Top.Add(_mainWindow);

        // Initial status update
        UpdateStatus();

        // Set focus to input field
        _inputField.SetFocus();
    }

    /// <summary>
    /// Shortens a file path for display by keeping start and end, replacing middle with "..."
    /// </summary>
    private string ShortenPath(string path, int maxLength)
    {
        if (string.IsNullOrEmpty(path) || path.Length <= maxLength)
            return path;

        // Try to show the important parts: drive/start and filename
        var fileName = Path.GetFileName(path);
        var dirPath = Path.GetDirectoryName(path) ?? "";

        // If filename itself is too long, truncate it
        if (fileName.Length > maxLength - 3)
        {
            return "..." + fileName.Substring(fileName.Length - (maxLength - 3));
        }

        // Calculate how much of the directory we can show
        var availableForDir = maxLength - fileName.Length - 4; // 4 for "...\"
        if (availableForDir > 0 && dirPath.Length > availableForDir)
        {
            return dirPath.Substring(0, availableForDir) + "..." + Path.DirectorySeparatorChar + fileName;
        }

        return path;
    }

    /// <summary>
    /// Updates the status panel with current configuration and statistics.
    /// </summary>
    public void UpdateStatus()
    {
        var repo = _repoConfig.Repositories.FirstOrDefault()?.RepositoryUrl ?? "Not configured";

        // Parse repository name from URL for cleaner display
        var repoName = repo;
        if (Uri.TryCreate(repo, UriKind.Absolute, out var uri))
        {
            // Extract owner/repo from github.com/owner/repo
            var segments = uri.AbsolutePath.Trim('/').Split('/');
            if (segments.Length >= 2)
            {
                repoName = $"{segments[segments.Length - 2]}/{segments[segments.Length - 1]}";
            }
        }

        var containerStatus = _containerConfig.UseLocalContainer
            ? $"{_containerConfig.ContainerName} (Auto)"
            : _aiConfig.ServerUrl;

        // Get shortened paths for display
        var modelsPath = _containerConfig.UseLocalContainer && !string.IsNullOrEmpty(_containerConfig.ModelsPath)
            ? ShortenPath(_containerConfig.ModelsPath, 30)
            : "N/A";
        var dbPath = ShortenPath(_databaseConfig.DatabasePath, 30);
        var solutionPath = !string.IsNullOrEmpty(_workloadConfig.SolutionPath)
            ? ShortenPath(_workloadConfig.SolutionPath, 35)
            : "Not configured";
        var ignoreProjects = _workloadConfig.IgnoreProjects.Count > 0
            ? $"{_workloadConfig.IgnoreProjects.Count} project(s)"
            : "None";

        // Left column: Configuration
        var leftColumn = $@"CONFIGURATION
Repository: {repoName}
Model: {_aiConfig.ModelName}
{(_containerConfig.UseLocalContainer ? "Container" : "Server")}: {containerStatus}
Solution: {solutionPath}
Ignore Projects: {ignoreProjects}
Batch Size: {_workloadConfig.BatchSize}
Database: {dbPath}";

        // Right column: Statistics
        var rightLines = new List<string>
        {
            "STATISTICS",
            $"Status: {_currentStatus}"
        };

        if (_batchTotal > 0)
        {
            rightLines.Add($"Batch: {_batchCurrent}/{_batchTotal} files");
        }

        if (_currentModelStats != null)
        {
            rightLines.Add($"Total Files: {_currentModelStats.TotalFilesProcessed}");
            rightLines.Add("");
            rightLines.Add("Model Performance:");
            rightLines.Add($"  Success: {_currentModelStats.SuccessRate:F1}%");
            rightLines.Add($"  Sanit Fix: {_currentModelStats.AverageSanitizationFixesPerItem:F2}/item");
            rightLines.Add($"  Build Fail: {_currentModelStats.TotalBuildFailures}");
            rightLines.Add($"  Retries: {_currentModelStats.TotalBuildRetries}");
        }

        // Combine into two columns
        var leftLines = leftColumn.Split('\n');
        var maxLines = Math.Max(leftLines.Length, rightLines.Count);
        var combinedText = new System.Text.StringBuilder();

        for (int i = 0; i < maxLines; i++)
        {
            var left = i < leftLines.Length ? leftLines[i] : "";
            var right = i < rightLines.Count ? rightLines[i] : "";

            // Pad left column to 50 characters
            combinedText.AppendLine($"{left,-50}  {right}");
        }

        Application.MainLoop.Invoke(() =>
        {
            _statusLabel.Text = combinedText.ToString();
        });
    }

    /// <summary>
    /// Appends a log message to the scrolling output.
    /// </summary>
    public void AppendLog(string message)
    {
        Application.MainLoop.Invoke(() =>
        {
            var currentText = _logView.Text?.ToString() ?? string.Empty;
            var timestamp = DateTime.Now.ToString("HH:mm:ss");
            var newText = currentText + $"[{timestamp}] {message}\n";

            _logView.Text = newText;

            // Auto-scroll to bottom
            _logView.MoveEnd();
        });
    }

    /// <summary>
    /// Updates the current status text.
    /// </summary>
    public void SetStatus(string status)
    {
        _currentStatus = status;
        UpdateStatus();
    }

    /// <summary>
    /// Updates the statistics.
    /// </summary>
    public void UpdateStatistics(int totalRuns, int filesProcessed)
    {
        _totalRuns = totalRuns;
        _filesProcessed = filesProcessed;
        UpdateStatus();
    }

    /// <summary>
    /// Updates the batch progress (current/total files in this batch).
    /// </summary>
    public void UpdateBatchProgress(int current, int total)
    {
        _batchCurrent = current;
        _batchTotal = total;
        UpdateStatus();
    }

    /// <summary>
    /// Clears the batch progress display.
    /// </summary>
    public void ClearBatchProgress()
    {
        _batchCurrent = 0;
        _batchTotal = 0;
        UpdateStatus();
    }

    /// <summary>
    /// Updates the current model statistics for display.
    /// </summary>
    public void UpdateModelStatistics(ModelStatistics? stats)
    {
        _currentModelStats = stats;
        UpdateStatus();
    }

    /// <summary>
    /// Shows a modal dialog that lets the user type or browse to a git repository.
    /// Returns the confirmed value, or null if the user cancelled.
    /// </summary>
    public string? ShowRepoConfigDialog(string currentValue)
    {
        string? result = null;

        // Fixed-width text field plus a small [..] browse button on the same row.
        // No separate browse-button row — that approach caused layout overlaps.
        const int dialogWidth = 70;
        const int fieldWidth = 58;
        const int browseX = fieldWidth + 2; // one gap after field

        var urlField = new TextField(currentValue) { X = 1, Y = 2, Width = fieldWidth };
        var statusLabel = new Label("") { X = 1, Y = 4, Width = dialogWidth - 4 };

        void OpenBrowser()
        {
            var chosen = ShowFolderBrowserDialog(urlField.Text?.ToString() ?? string.Empty);
            if (chosen != null)
            {
                urlField.Text = chosen;
                statusLabel.Text = "";
            }
        }

        // Double-click on the text field opens the folder browser directly
        urlField.MouseClick += (e) =>
        {
            if (e.MouseEvent.Flags.HasFlag(MouseFlags.Button1DoubleClicked))
            {
                e.Handled = true;
                OpenBrowser();
            }
        };

        // Small inline button on the same row as the text field
        var browseBtn = new Button("..") { X = browseX, Y = 2 };
        browseBtn.Clicked += () => OpenBrowser();

        var okBtn = new Button("OK", is_default: true);
        okBtn.Clicked += () =>
        {
            var value = urlField.Text?.ToString()?.Trim() ?? string.Empty;
            var error = ValidateRepoInput(value);
            if (error != null)
            {
                statusLabel.Text = error;
                return;
            }
            result = value;
            Application.RequestStop();
        };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();

        var dialog = new Dialog("Configure Repository", dialogWidth, 10, okBtn, cancelBtn);

        dialog.Add(
            new Label("Repository URL or local folder path:") { X = 1, Y = 1 },
            urlField,
            browseBtn,
            statusLabel
        );

        // Terminal.Gui v1 Dialog gives initial focus to its first button.
        // AddIdle runs on the next event-loop tick (after render) so SetFocus lands correctly.
        Application.MainLoop.AddIdle(() => { urlField.SetFocus(); return false; });

        Application.Run(dialog);

        return result;
    }

    /// <summary>
    /// File browser for .sln/.slnx files. Double-click a directory to navigate,
    /// double-click a solution file to select it.
    /// </summary>
    public string? ShowSolutionFileBrowserDialog(string startPath)
    {
        var currentPath = Directory.Exists(startPath)
            ? startPath
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string? result = null;
        var items = new List<string>();

        var pathLabel = new Label("") { X = 1, Y = 1, Width = Dim.Fill(2) };
        var fileLabel = new Label("") { X = 1, Y = 2, Width = Dim.Fill(2) };
        var dirList   = new ListView(items) { X = 1, Y = 4, Width = Dim.Fill(2), Height = Dim.Fill(3) };

        void Refresh()
        {
            items.Clear();
            fileLabel.Text = "";

            var isRoot = string.Equals(
                currentPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                Path.GetPathRoot(currentPath), StringComparison.OrdinalIgnoreCase);

            if (isRoot)
            {
                foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
                    items.Add($"[{d.RootDirectory.FullName}]");
            }
            else
            {
                items.Add("[ .. ]");
            }

            try
            {
                items.AddRange(
                    Directory.GetDirectories(currentPath)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .Select(p => Path.GetFileName(p) + Path.DirectorySeparatorChar));

                items.AddRange(
                    Directory.GetFiles(currentPath, "*.sln")
                        .Concat(Directory.GetFiles(currentPath, "*.slnx"))
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .Select(Path.GetFileName)!);
            }
            catch (UnauthorizedAccessException) { items.Add("(access denied)"); }

            dirList.SetSource(items);

            pathLabel.Text = currentPath.Length > 62
                ? "..." + currentPath[^59..]
                : currentPath;
        }

        dirList.SelectedItemChanged += (args) =>
        {
            var item = args.Value?.ToString() ?? string.Empty;
            fileLabel.Text = item.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                          || item.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase)
                ? $"Will select: {item}"
                : "";
        };

        dirList.OpenSelectedItem += (args) =>
        {
            var item = args.Value?.ToString() ?? string.Empty;

            if (item == "[ .. ]")
            {
                var parent = Directory.GetParent(currentPath)?.FullName;
                if (parent != null) { currentPath = parent; Refresh(); }
            }
            else if (item.StartsWith("[") && item.EndsWith("]"))
            {
                var drive = item[1..^1];
                if (Directory.Exists(drive)) { currentPath = drive; Refresh(); }
            }
            else if (item.EndsWith(Path.DirectorySeparatorChar.ToString()))
            {
                var sub = Path.Combine(currentPath, item.TrimEnd(Path.DirectorySeparatorChar));
                if (Directory.Exists(sub)) { currentPath = sub; Refresh(); }
            }
            else if (item.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                  || item.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
            {
                result = Path.Combine(currentPath, item);
                Application.RequestStop();
            }
        };

        var selectBtn = new Button("Select", is_default: true);
        selectBtn.Clicked += () =>
        {
            var idx = dirList.SelectedItem;
            if (idx >= 0 && idx < items.Count)
            {
                var item = items[idx];
                if (item.EndsWith(".sln", StringComparison.OrdinalIgnoreCase)
                 || item.EndsWith(".slnx", StringComparison.OrdinalIgnoreCase))
                {
                    result = Path.Combine(currentPath, item);
                    Application.RequestStop();
                    return;
                }
            }
            Application.RequestStop();
        };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();

        var dlg = new Dialog("Browse for Solution File (.sln / .slnx)", 70, 22, selectBtn, cancelBtn);
        dlg.Add(
            new Label("Path:") { X = 1, Y = 0 },
            pathLabel,
            fileLabel,
            new Label("Double-click a solution file to select, or a folder to navigate:") { X = 1, Y = 3 },
            dirList
        );

        Refresh();
        Application.Run(dlg);
        return result;
    }

    /// <summary>
    /// Custom folder browser built on ListView — avoids Terminal.Gui v1 OpenDialog issues on Windows.
    /// Double-click or Enter navigates into a folder. Select confirms the current path.
    /// </summary>
    private static string? ShowFolderBrowserDialog(string startPath)
    {
        var currentPath = Directory.Exists(startPath)
            ? startPath
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string? result = null;

        var pathLabel  = new Label("") { X = 1, Y = 1, Width = Dim.Fill(2) };
        var gitLabel   = new Label("") { X = 1, Y = 2, Width = Dim.Fill(2) };
        var dirList    = new ListView(new List<string>()) { X = 1, Y = 4, Width = Dim.Fill(2), Height = Dim.Fill(3) };

        void Refresh()
        {
            var items = new List<string>();

            // At a drive root on Windows there is no parent; offer all ready drives instead
            var isRoot = string.IsNullOrEmpty(Path.GetPathRoot(currentPath))
                ? false
                : string.Equals(currentPath.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                                Path.GetPathRoot(currentPath), StringComparison.OrdinalIgnoreCase);

            if (isRoot)
            {
                foreach (var d in DriveInfo.GetDrives().Where(d => d.IsReady))
                    items.Add($"[{d.RootDirectory.FullName}]");
            }
            else
            {
                items.Add("[ .. ]");
            }

            try
            {
                items.AddRange(
                    Directory.GetDirectories(currentPath)
                        .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                        .Select(p => Path.GetFileName(p) + Path.DirectorySeparatorChar));
            }
            catch (UnauthorizedAccessException)
            {
                items.Add("(access denied)");
            }

            dirList.SetSource(items);

            // Trim the displayed path to fit the label
            var display = currentPath.Length > 62
                ? "..." + currentPath[^59..]
                : currentPath;
            pathLabel.Text = display;

            var hasGit = Directory.Exists(Path.Combine(currentPath, ".git"));
            gitLabel.Text = hasGit ? "* Git repository found" : "";
        }

        dirList.OpenSelectedItem += (args) =>
        {
            var item = args.Value?.ToString() ?? string.Empty;

            if (item == "[ .. ]")
            {
                var parent = Directory.GetParent(currentPath)?.FullName;
                if (parent != null) currentPath = parent;
            }
            else if (item.StartsWith("[") && item.EndsWith("]"))
            {
                // Drive entry like [C:\]
                var drive = item[1..^1];
                if (Directory.Exists(drive)) currentPath = drive;
            }
            else
            {
                var sub = Path.Combine(currentPath, item.TrimEnd(Path.DirectorySeparatorChar));
                if (Directory.Exists(sub)) currentPath = sub;
            }

            Refresh();
        };

        var selectBtn = new Button("Select", is_default: true);
        selectBtn.Clicked += () => { result = currentPath; Application.RequestStop(); };

        var cancelBtn = new Button("Cancel");
        cancelBtn.Clicked += () => Application.RequestStop();

        var dlg = new Dialog("Browse for Repository Folder", 70, 22, selectBtn, cancelBtn);
        dlg.Add(
            new Label("Path:") { X = 1, Y = 0 },
            pathLabel,
            gitLabel,
            new Label("Double-click or Enter to navigate into a folder:") { X = 1, Y = 3 },
            dirList
        );

        Refresh();
        Application.Run(dlg);
        return result;
    }

    private static string? ValidateRepoInput(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "Please enter a URL or folder path.";

        // Remote URL — accept as-is (can't validate connectivity offline)
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("git@", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // Local path — must exist and contain a .git folder
        if (!Directory.Exists(value))
            return "Folder not found.";

        if (!Directory.Exists(Path.Combine(value, ".git")))
            return "Not a git repository (no .git folder).";

        return null;
    }

    /// <summary>
    /// Runs the Terminal.Gui application loop.
    /// </summary>
    public void Run()
    {
        Application.Run();
    }

    /// <summary>
    /// Stops the application.
    /// </summary>
    public void Stop()
    {
        Application.RequestStop();
    }

    public void Dispose()
    {
        Application.Shutdown();
    }
}
