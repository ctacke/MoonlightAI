namespace MoonlightAI.Core.Configuration;

public class UnitTestWorkloadConfiguration
{
    public int MaxRepairAttempts { get; set; } = 5;
    public int MaxTypesPerRun { get; set; } = 10;
    public bool SkipTypesWithExistingTests { get; set; } = true;
}
