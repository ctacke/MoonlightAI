namespace MoonlightAI.Core.TestGeneration;

public interface ITestGenerationModel
{
    string ProviderName { get; }
    Task<ITestGenerationResponse> GenerateAsync(ITestGenerationRequest request, CancellationToken cancellationToken = default);
    Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default);
}
