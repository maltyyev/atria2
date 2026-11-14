namespace Tests.Infrastructure;

internal static class InfrastructureTestSuite
{
    public static void Run(string resourceRoot)
    {
        Console.WriteLine(Tests.Infrastructure.Persistence.FileSaveStoreTests.Run(resourceRoot));
        Console.WriteLine(Tests.Infrastructure.Persistence.InfrastructurePersistenceTests.Run(resourceRoot));
        Console.WriteLine(Tests.Infrastructure.Persistence.AutosaveTests.Run(resourceRoot));
        Console.WriteLine(Tests.Infrastructure.Persistence.SaveRecoveryTests.Run(resourceRoot));
    }
}
