namespace MoonlightAI.Core.Configuration;

public class UnitTestWorkloadConfiguration
{
    /// <summary>
    /// Path to the source project file (.csproj) to generate tests for, relative to repository root.
    /// </summary>
    public string SourceProjectPath { get; set; } = string.Empty;

    /// <summary>
    /// Path to the test project file (.csproj) where generated tests will be placed, relative to repository root.
    /// </summary>
    public string TestProjectPath { get; set; } = string.Empty;

    /// <summary>
    /// Root namespace to use for generated test classes.
    /// </summary>
    public string TestProjectNamespace { get; set; } = string.Empty;
}
