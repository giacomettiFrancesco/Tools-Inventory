using ToolsInventory.Setup;
using Xunit;

namespace ToolsInventory.Tests.Setup;

public class SystemToolTests
{
    private const string Busy = "ERROR ( hresult:80070020, message:Command execution failed. The process cannot access the file because it is being used by another process. )";

    [Theory]
    [Trait("Req", "FR-070")]
    [InlineData(3, Busy, 0, 4, 3)] // Free after a while: as if nothing had happened.
    [InlineData(1_000, Busy, 32, 15, 14)] // Never free: it gives up, and says why.
    [InlineData(1_000, "ERROR ( message:Cannot find SITE object )", 32, 1, 0)] // Another mistake does not get better by waiting.
    public void A_configuration_of_iis_in_use_is_waited_for(int refusals, string message, int exitCode, int attempts, int waits)
    {
        var (tried, waited) = (0, 0);
        var result = SystemTool.WhenFree(() => ++tried <= refusals ? (32, message) : (0, ""), () => waited++);
        Assert.Equal((exitCode, attempts, waits), (result.ExitCode, tried, waited));
        Assert.Equal(exitCode == 0 ? "" : message, result.Output);
    }
}
