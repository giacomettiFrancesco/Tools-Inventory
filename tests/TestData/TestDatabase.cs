namespace ToolsInventory.TestData;

/// <summary>
/// Where tests and benchmarks find SQL Server. The default is the local development instance; CI sets the variable.
/// Databases are created and dropped by the tests, always with the prefix below.
/// </summary>
public static class TestDatabase
{
    public const string NamePrefix = "TI_Test_";

    public static string ServerConnectionString =>
        Environment.GetEnvironmentVariable("TI_TEST_SQL")
        ?? @"Server=.\TIDEV1;Integrated Security=true;Encrypt=Mandatory;TrustServerCertificate=true";

    public static string NewName() => $"{NamePrefix}{Guid.NewGuid():N}";
}
