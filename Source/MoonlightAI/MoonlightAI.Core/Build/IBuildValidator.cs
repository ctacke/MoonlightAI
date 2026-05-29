using MoonlightAI.Core.Models;

namespace MoonlightAI.Core.Build;

/// <summary>
/// Validates code changes by building the solution and checking for errors.
/// </summary>
public interface IBuildValidator
{
    /// <summary>
    /// Builds a solution and returns the result with any errors or warnings.
    /// </summary>
    /// <param name="repositoryPath">Path to the repository root.</param>
    /// <param name="solutionPath">Relative path to the solution file from repository root.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Build result with success status and any errors.</returns>
    Task<BuildResult> BuildAsync(
        string repositoryPath,
        string solutionPath,
        CancellationToken cancellationToken = default);
}
