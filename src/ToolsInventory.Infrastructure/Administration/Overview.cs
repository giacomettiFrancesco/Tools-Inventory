using System.Globalization;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Administration;

/// <param name="Version">Version of the program.</param>
/// <param name="ConnectionString">Database in use, or null.</param>
/// <param name="Host">Settings written by Setup, or null in development.</param>
public sealed record OverviewOptions(string Version, string? ConnectionString, HostSettings? Host);

/// <summary>
/// Looks at every component when the page is opened, so a fault shows at once (FR-063). Each check has its own time
/// limit: a component that hangs is a component that does not work.
/// </summary>
public sealed class Overview(
    OverviewOptions options, IGroupDirectory directory, IInstallationMonitor monitor, IPanelSettings settings, IMailTransport transport, TimeProvider time) : IOverview
{
    private const int CertificateWarningDays = 30;
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(6);

    // Jobs run every 15 minutes (DEC-009).
    private static readonly TimeSpan JobsWarning = TimeSpan.FromMinutes(35);
    public static readonly TimeSpan JobsError = TimeSpan.FromHours(2);

    /// <summary>A message that has been waiting for so long is stuck.</summary>
    public static readonly TimeSpan MailError = TimeSpan.FromHours(2);

    public async Task<IReadOnlyList<ComponentHealth>> ExamineAsync(CancellationToken cancellationToken)
    {
        (string Name, Func<CancellationToken, Task<(HealthLevel, string)>> Check)[] checks =
        [
            ("Versione", _ => Task.FromResult((HealthLevel.Good, options.Version))),
            ("Database", DatabaseAsync),
            ("Server attivo", ActiveServerAsync),
            ("Processi pianificati", JobsAsync),
            ("Active Directory", DirectoryAsync),
            ("Server di posta", MailServerAsync),
            ("Coda delle mail", MailQueueAsync),
            ("Certificato del sito", _ => Task.FromResult(Certificate())),
            ("Eccezioni di sicurezza", _ => Task.FromResult(Exceptions())),
        ];
        return await Task.WhenAll(checks.Select(c => ExamineAsync(c.Name, c.Check, cancellationToken)));
    }

    private static async Task<ComponentHealth> ExamineAsync(
        string name, Func<CancellationToken, Task<(HealthLevel, string)>> check, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(CheckTimeout);
        try
        {
            var (level, detail) = await check(limit.Token).WaitAsync(CheckTimeout, cancellationToken);
            return new ComponentHealth(name, level, detail);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested
            && error is SqlException or InvalidOperationException or TimeoutException or OperationCanceledException or DirectoryUnavailableException)
        {
            return new ComponentHealth(name, HealthLevel.Error, "Non risponde.");
        }
    }

    private async Task<(HealthLevel, string)> DatabaseAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        // Size in MB of the data files. Express stops at 10 GB: the warning comes at 70% (brief §8.4).
        var size = (await db.Database.SqlQuery<int>($"SELECT CAST(SUM(CAST(size AS bigint)) / 128 AS int) AS Value FROM sys.database_files WHERE type = 0")
            .ToListAsync(cancellationToken))[0];
        var express = (await db.Database.SqlQuery<int>($"SELECT CAST(SERVERPROPERTY('EngineEdition') AS int) AS Value").ToListAsync(cancellationToken))[0] == 4;
        var text = string.Create(CultureInfo.GetCultureInfo("it-IT"), $"Risponde, {size:N0} MB.");
        return express && size > 7_168
            ? (HealthLevel.Warning, text + " L'edizione Express si ferma a 10 GB: prepara lo spostamento.")
            : (HealthLevel.Good, text);
    }

    private async Task<(HealthLevel, string)> ActiveServerAsync(CancellationToken cancellationToken)
    {
        monitor.Invalidate();
        var status = await monitor.GetAsync(cancellationToken);
        return !status.DatabaseAvailable ? (HealthLevel.Error, "Non verificabile senza database.")
            : !status.IsActiveServer ? (HealthLevel.Error, "Questo server non è quello attivo: non può scrivere.")
            : status.MaintenanceOn ? (HealthLevel.Warning, $"{Environment.MachineName}, in manutenzione.")
            : (HealthLevel.Good, Environment.MachineName);
    }

    private async Task<(HealthLevel, string)> JobsAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        // The parts of a run have rows of their own: they say nothing about the run.
        var last = await db.JobRuns.Where(r => r.Command == "run" && r.Succeeded == true).MaxAsync(r => r.EndedAt, cancellationToken);
        if (last is null)
        {
            return (HealthLevel.Error, "Nessuna esecuzione completata.");
        }

        var age = time.GetUtcNow().UtcDateTime - last.Value;
        var text = $"Ultima esecuzione {Math.Max(0, (int)age.TotalMinutes)} minuti fa.";
        return age > JobsError ? (HealthLevel.Error, text) : age > JobsWarning ? (HealthLevel.Warning, text) : (HealthLevel.Good, text);
    }

    private async Task<(HealthLevel, string)> DirectoryAsync(CancellationToken cancellationToken)
    {
        await directory.PingAsync(cancellationToken);
        return (HealthLevel.Good, "Risponde.");
    }

    private async Task<(HealthLevel, string)> MailServerAsync(CancellationToken cancellationToken)
    {
        // Without the database the settings cannot be read, and the check fails. No other check may use these two services:
        // they share a database context, and the checks run together.
        if (!(await settings.ReadMailServerAsync(cancellationToken)).Value.IsConfigured())
        {
            return (HealthLevel.Warning, "Non configurato.");
        }

        try
        {
            await using var session = await transport.OpenAsync(cancellationToken);
            return (HealthLevel.Good, "Risponde.");
        }
        catch (MailFailureException error)
        {
            return (HealthLevel.Error, error.Message);
        }
    }

    private async Task<(HealthLevel, string)> MailQueueAsync(CancellationToken cancellationToken)
    {
        await using var db = Open();
        var queue = await Outbox.SummariseAsync(db, cancellationToken);
        int waiting = queue.ByState.GetValueOrDefault(MailState.Pending), failed = queue.ByState.GetValueOrDefault(MailState.Failed);
        var text = $"In attesa: {waiting}. Non inviate: {failed}.";
        return queue.OldestPending < time.GetUtcNow().UtcDateTime - MailError ? (HealthLevel.Error, text + " Alcune aspettano da più di due ore.")
            : failed > 0 ? (HealthLevel.Warning, text + " Controlla la pagina Invii.")
            : (await PanelSettingsStore.RulesAsync(db, cancellationToken)).MailOn ? (HealthLevel.Good, text)
            : (HealthLevel.Warning, "Le mail sono spente: si accendono dalla pagina Regole.");
    }

    private (HealthLevel, string) Certificate()
    {
        if (options.Host is not { } host)
        {
            return (HealthLevel.Warning, "Nessun certificato in sviluppo.");
        }

        using var store = new X509Store(StoreName.My, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        using var certificate = store.Certificates.Find(X509FindType.FindByThumbprint, host.CertificateThumbprint, validOnly: false).FirstOrDefault();
        if (certificate is null)
        {
            return (HealthLevel.Error, "Non è più nell'archivio del computer.");
        }

        var left = certificate.NotAfter - time.GetLocalNow().DateTime;
        var text = string.Create(CultureInfo.InvariantCulture, $"Scade il {certificate.NotAfter:dd/MM/yyyy}.");
        return left <= TimeSpan.Zero ? (HealthLevel.Error, text) : left < TimeSpan.FromDays(CertificateWarningDays) ? (HealthLevel.Warning, text + " Rinnovalo.") : (HealthLevel.Good, text);
    }

    private (HealthLevel, string) Exceptions()
    {
        var found = new List<string>();
        if (options.Host is null || options.Host.TestEnvironment)
        {
            found.Add("ambiente di prova, con account locali o simulati");
        }

        if (options.Host?.TrustSqlCertificate == true)
        {
            found.Add("certificato di SQL Server non verificato");
        }

        if (options.Host?.AllowUnencryptedMail == true)
        {
            found.Add("server di posta ammesso senza cifratura");
        }

        return found.Count == 0 ? (HealthLevel.Good, "Nessuna.") : (HealthLevel.Warning, "Attive: " + string.Join("; ", found) + ".");
    }

    private InventoryDbContext Open()
    {
        var connection = options.ConnectionString ?? throw new InvalidOperationException("The database is not configured.");
        return new InventoryDbContext(InventoryDbContext.OptionsFor(
            new SqlConnectionStringBuilder(connection) { ConnectTimeout = 3 }.ConnectionString));
    }
}
