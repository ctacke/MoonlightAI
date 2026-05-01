using Microsoft.Extensions.Logging;
using MoonlightAI.Core.Models.Analysis;

namespace MoonlightAI.Core.Analysis;

/// <summary>
/// A source method that has no corresponding tests in the test project.
/// </summary>
public record UncoveredMethod(MethodInfo Method, ClassInfo Class, string FilePath);

public interface ICoverageAnalyzer
{
    /// <summary>
    /// Returns public methods in the source directory that do not appear to be tested in the test project.
    /// Uses static text analysis as a heuristic: a method is considered tested if the test project files
    /// contain a test method name starting with "{MethodName}_" or directly invoke the method.
    /// </summary>
    Task<IEnumerable<UncoveredMethod>> GetUntestedMethodsAsync(
        string sourceDirectory,
        string testProjectDirectory,
        CancellationToken cancellationToken = default);
}

public class CoverageAnalyzer : ICoverageAnalyzer
{
    private readonly ICodeAnalyzer _codeAnalyzer;
    private readonly ILogger<CoverageAnalyzer> _logger;

    // Methods inherited from object or property accessors — skip these
    private static readonly HashSet<string> SkippedMethodNames = new(StringComparer.Ordinal)
    {
        "ToString", "GetHashCode", "Equals", "GetType", "MemberwiseClone",
        "Finalize", "ReferenceEquals"
    };

    public CoverageAnalyzer(ICodeAnalyzer codeAnalyzer, ILogger<CoverageAnalyzer> logger)
    {
        _codeAnalyzer = codeAnalyzer ?? throw new ArgumentNullException(nameof(codeAnalyzer));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<IEnumerable<UncoveredMethod>> GetUntestedMethodsAsync(
        string sourceDirectory,
        string testProjectDirectory,
        CancellationToken cancellationToken = default)
    {
        _logger.LogInformation("Scanning for untested methods in {SourceDir}", sourceDirectory);

        var testContent = await LoadTestContentAsync(testProjectDirectory, cancellationToken);
        var sourceFiles = await _codeAnalyzer.AnalyzeDirectoryAsync(sourceDirectory, cancellationToken);

        var untested = new List<UncoveredMethod>();

        foreach (var codeFile in sourceFiles.Where(f => f.ParsedSuccessfully))
        {
            foreach (var classInfo in codeFile.Classes.Where(c => c.Accessibility == "public"))
            {
                foreach (var method in classInfo.Methods)
                {
                    if (!ShouldTest(method))
                        continue;

                    if (!IsMethodTested(classInfo.Name, method.Name, testContent))
                        untested.Add(new UncoveredMethod(method, classInfo, codeFile.FilePath));
                }
            }
        }

        _logger.LogInformation("Found {Count} untested public methods", untested.Count);
        return untested;
    }

    private static bool ShouldTest(MethodInfo method)
    {
        if (method.Accessibility != "public")
            return false;
        if (method.Name.StartsWith("get_") || method.Name.StartsWith("set_"))
            return false;
        if (method.Name is ".ctor" or ".cctor")
            return false;
        if (SkippedMethodNames.Contains(method.Name))
            return false;
        return true;
    }

    private static bool IsMethodTested(string className, string methodName, string testContent)
    {
        if (string.IsNullOrEmpty(testContent))
            return false;

        // Convention: test method named MethodName_Something indicates coverage
        if (testContent.Contains($"{methodName}_"))
            return true;

        // Direct invocation pattern: .MethodName( found in a test class for this type
        if (testContent.Contains($"{className}Tests") && testContent.Contains($".{methodName}("))
            return true;

        return false;
    }

    private async Task<string> LoadTestContentAsync(string testProjectDirectory, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(testProjectDirectory))
            return string.Empty;

        var sb = new System.Text.StringBuilder();
        foreach (var file in Directory.GetFiles(testProjectDirectory, "*.cs", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            sb.Append(await File.ReadAllTextAsync(file, cancellationToken));
        }
        return sb.ToString();
    }
}
