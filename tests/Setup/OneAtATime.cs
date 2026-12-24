using System.Runtime.CompilerServices;

namespace ToolsInventory.Tests.Setup;

/// <summary>
/// These tests stop and start the web server of the whole machine: two runs at the same time, for example from two copies of the
/// repository, would make each other fail. The second one waits for the first.
/// </summary>
internal static class OneAtATime
{
    private static readonly TimeSpan Patience = TimeSpan.FromHours(1);
    private static FileStream? _held;

    [ModuleInitializer]
#pragma warning disable CA2255 // Before any test, whichever it is: this assembly is always the program.
    internal static void Wait()
#pragma warning restore CA2255
    {
        if (Installation.Package is null)
        {
            return; // Nothing will be installed.
        }

        var file = Path.Combine(Path.GetTempPath(), "TI-Test-one-at-a-time.lock");
        var limit = DateTime.UtcNow + Patience;
        while (_held is null)
        {
            try
            {
                // Windows gives it back when the program ends, however it ends.
                _held = new FileStream(file, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException) when (DateTime.UtcNow < limit)
            {
                Thread.Sleep(TimeSpan.FromSeconds(1));
            }
        }
    }
}
