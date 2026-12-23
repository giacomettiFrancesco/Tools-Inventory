using System.Globalization;
using System.Text;

namespace ToolsInventory.Jobs;

/// <summary>
/// What a run says goes to the console and to a file for each day, beside the logs of the site: the scheduler of Windows
/// keeps nothing. A file that cannot be written never stops the work.
/// </summary>
public sealed class JobsLog(string directory, TimeProvider time) : TextWriter
{
    private const int RetentionDays = 30;

    public override Encoding Encoding => Encoding.UTF8;

    public override void WriteLine(string? value)
    {
        Console.WriteLine(value);
        var now = time.GetLocalNow();
        try
        {
            File.AppendAllText(
                Path.Combine(directory, string.Create(CultureInfo.InvariantCulture, $"jobs-{now:yyyyMMdd}.log")),
                string.Create(CultureInfo.InvariantCulture, $"{now:yyyy-MM-dd HH:mm:ss zzz} {value}{Environment.NewLine}"));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"log: {error.Message}");
        }
    }

    public override Task WriteLineAsync(string? value)
    {
        WriteLine(value);
        return Task.CompletedTask;
    }

    /// <summary>Removes the files of this log older than a month.</summary>
    public void Clean()
    {
        try
        {
            var limit = time.GetUtcNow().UtcDateTime.AddDays(-RetentionDays);
            foreach (var file in new DirectoryInfo(directory).EnumerateFiles("jobs-*.log").Where(f => f.LastWriteTimeUtc < limit))
            {
                file.Delete();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"log: {error.Message}");
        }
    }
}
