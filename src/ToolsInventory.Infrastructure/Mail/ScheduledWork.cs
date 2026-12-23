using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.People;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Mail;

/// <summary>Some parts of a run have failed. Each one has already been reported.</summary>
public sealed class ScheduledWorkException(IReadOnlyList<string> parts) : Exception($"Failed: {string.Join(", ", parts)}.");

/// <summary>
/// What a run of the jobs does, every quarter of an hour (PROGETTAZIONE.md §8). The parts do not depend on each other:
/// one that fails does not stop the others, and the run is recorded as failed.
/// </summary>
/// <param name="runner">Holds the lock of the run.</param>
/// <param name="scopes">Each part has its own database context: the one of the runner is busy with the lock.</param>
/// <param name="time">Clock.</param>
/// <param name="output">For the log of the scheduler.</param>
public sealed class ScheduledWork(JobRunner runner, IServiceScopeFactory scopes, TimeProvider time, TextWriter output)
{
    /// <summary>Nobody wants a reminder at night (brief §5.4).</summary>
    private const int FirstHour = 7;

    private readonly List<string> _failed = [];

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var now = TimeZoneInfo.ConvertTime(time.GetUtcNow(), RomeClock.Zone);
        var today = DateOnly.FromDateTime(now.DateTime);
        _failed.Clear();
        await PartAsync("sync-people", async (services, token) =>
        {
            // Without a directory (development on another system) there is nobody to align with.
            if (services.GetService<IPeopleDirectory>() is null)
            {
                return null;
            }

            string? result = null;
            await OnceADayAsync("sync-people", async t =>
            {
                var aligned = await services.GetRequiredService<AlignPeople>().ExecuteAsync(t);
                result = $"{aligned.Checked} checked, {aligned.Changed} changed";
            }, token);
            return result;
        }, cancellationToken);

        if (now.Hour >= FirstHour)
        {
            await PartAsync("reminders", async (services, token) =>
            {
                string? result = null;
                await OnceADayAsync("reminders", async t => result = $"{await services.GetRequiredService<SendReminders>().ExecuteAsync(t)} messages", token);
                return result;
            }, cancellationToken);
            await PartAsync("weekly-summary", async (services, token) =>
                await services.GetRequiredService<SendWeeklySummary>().ExecuteAsync(token) is var count and > 0 ? $"{count} messages" : null, cancellationToken);
        }

        await PartAsync("send-mail", async (services, token) =>
        {
            var result = await services.GetRequiredService<DeliverMail>().ExecuteAsync(token);
            return result is { Sent: 0, NotSent: 0 } ? null : $"{result.Sent} sent, {result.NotSent} not sent. {result.Problem}".TrimEnd();
        }, cancellationToken);

        if (_failed.Count > 0)
        {
            throw new ScheduledWorkException([.. _failed]);
        }

        Task OnceADayAsync(string name, Func<CancellationToken, Task> work, CancellationToken token) =>
            runner.OnceADayAsync(name, today, RomeClock.Zone, work, token);
    }

    private async Task PartAsync(string name, Func<IServiceProvider, CancellationToken, Task<string?>> work, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            if (await work(scope.ServiceProvider, cancellationToken) is { } result)
            {
                await output.WriteLineAsync($"{name}: {result}");
            }
        }
        catch (WriteRefusedException error)
        {
            // Maintenance has started, or another server has become the active one, during the run.
            await output.WriteLineAsync($"{name}: {error.Message}");
        }
        catch (DirectoryUnavailableException error)
        {
            // Tried again at the next run; the panel already shows that the directory does not answer.
            await output.WriteLineAsync($"{name}: {error.Message}");
        }
#pragma warning disable CA1031 // The other parts must still have their chance; the failure is reported at the end.
        catch (Exception error) when (!cancellationToken.IsCancellationRequested)
#pragma warning restore CA1031
        {
            _failed.Add(name);
            await output.WriteLineAsync($"{name} failed: {error.Message}");
        }
    }
}
