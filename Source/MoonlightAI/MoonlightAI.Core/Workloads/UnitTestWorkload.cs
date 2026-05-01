namespace MoonlightAI.Core.Workloads;

/// <summary>
/// Workload for generating unit tests for untested public methods in a source project.
/// </summary>
public class UnitTestWorkload : Workload
{
    /// <inheritdoc/>
    public override string WorkloadType => "unit-tests";

    /// <summary>
    /// Path to the solution file (.sln/.slnx), relative to repository root. Used for build validation.
    /// </summary>
    public string SolutionPath { get; set; } = string.Empty;

    /// <summary>
    /// Directory of the source project to scan, relative to repository root.
    /// </summary>
    public string SourceProjectDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Directory of the test project where tests will be written, relative to repository root.
    /// </summary>
    public string TestProjectDirectory { get; set; } = string.Empty;

    /// <summary>
    /// Path to the test project .csproj file, relative to repository root. Used to run tests.
    /// </summary>
    public string TestProjectPath { get; set; } = string.Empty;

    /// <summary>
    /// Root namespace for generated test classes.
    /// </summary>
    public string TestProjectNamespace { get; set; } = string.Empty;
}
