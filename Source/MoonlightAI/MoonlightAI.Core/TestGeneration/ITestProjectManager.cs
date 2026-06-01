namespace MoonlightAI.Core.TestGeneration;

public interface ITestProjectManager
{
    string GetTestProjectPath(string repositoryPath, string sourceProjectPath);
    string GetTestClassName(string typeName);

    Task<string> EnsureTestProjectAsync(
        string repositoryPath,
        string sourceProjectPath,
        string targetFramework,
        string? solutionPath,
        CancellationToken cancellationToken = default);

    Task<string> EnsureTestClassFileAsync(
        string testProjectPath,
        string typeName,
        string sourceNamespace,
        CancellationToken cancellationToken = default);
}
