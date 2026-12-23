using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.SqlClient;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.Setup;
using ToolsInventory.Setup.Operations;
using ToolsInventory.Setup.Steps;
using Xunit;

namespace ToolsInventory.Tests.Setup;

/// <summary>
/// What happens to an installation after the first day: new versions, new certificate, new server, new database
/// (Allegato C.2 and C.3). Every test starts from a working installation and leaves it working.
/// </summary>
[Collection("IIS")]
public sealed class ServerChangeTests(Installation installation) : IClassFixture<Installation>
{
    private const string Extra = "99990101000000_Prova";
    private readonly SetupContext _context = installation.Context;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private string Database => _context.Files.ReadConnection().Current.Database;

    private SetupJournal Journal => new(_context.JournalPath);

    [Theory]
    [Trait("Req", "FR-071")]
    // Everything is still as it was, but the site is in maintenance.
    [InlineData("copied", false)]
    // The old version cannot use this schema: the copy of the database must come back.
    [InlineData("schema", true)]
    // The site is not there any more.
    [InlineData("removed", false)]
    // The new version is already in place, and nobody has verified it.
    [InlineData("started", true)]
    public async Task An_update_that_stops_half_way_can_be_undone(string stage, bool breaking)
    {
        RequireInstallation();
        var version = _context.Payload.Version;
        var data = await DataAsync();
        var update = NewVersion(breaking);

        var stopped = Commands(update, crashAt: stage);
        await Assert.ThrowsAsync<PowerFailureException>(() => stopped.UpdateAsync(Token));
        Assert.NotNull(Journal.Change);
        Assert.True(await MaintenanceAsync());

        // Nothing else can be done before, and the plan changes nothing.
        using var log = new StringWriter();
        Assert.Equal(SetupOutcome.ChecksFailed, await Commands(update, log).UpdateAsync(Token));
        Assert.Contains("rollback", log.ToString(), StringComparison.Ordinal);
        Assert.Equal(SetupOutcome.Planned, await Commands(update, options: new SetupOptions(Plan: true)).RollbackAsync(Token));

        Assert.True(await Commands(update, log).RollbackAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.Equal((version, null), (Journal.Version, Journal.Change));
        Assert.Equal(data, await DataAsync());
        Assert.False(Directory.Exists(update.ReleaseDirectory));
        await RequireWorkingAsync();
        if (breaking)
        {
            Assert.DoesNotContain(await Installation.SqlAsync<string>(Database, "SELECT STRING_AGG(MigrationId, ',') FROM ops.MigrationHistory"), "_Breaking", StringComparison.Ordinal);
        }
    }

    [Fact]
    [Trait("Req", "FR-071")]
    public async Task An_update_that_does_not_work_is_undone_by_itself()
    {
        RequireInstallation();
        var data = await DataAsync();
        // The program of the new version does not start.
        var broken = NewVersion(false, archive => archive.GetEntry("web/ToolsInventory.Web.dll")!.Delete());
        using var log = new StringWriter();

        Assert.True(await Commands(broken, log).UpdateAsync(Token) == SetupOutcome.RolledBack, log.ToString());
        Assert.Contains("la verifica non è riuscita", log.ToString(), StringComparison.Ordinal);
        Assert.Equal(data, await DataAsync());
        await RequireWorkingAsync();
    }

    [Fact]
    [Trait("Req", "FR-071")]
    public async Task An_update_keeps_the_data_and_the_way_back_keeps_what_was_written_meanwhile()
    {
        RequireInstallation();
        var version = _context.Payload.Version;
        var update = NewVersion(false);
        using var log = new StringWriter();

        Assert.Equal(SetupOutcome.Planned, await Commands(update, options: new SetupOptions(Plan: true)).UpdateAsync(Token));
        Assert.Equal(version, Journal.Version);
        Assert.True(await Commands(update, log).UpdateAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.Equal(("99.0.0", version), (Journal.Version, Assert.Single(Journal.Previous)));
        Assert.False(await MaintenanceAsync());
        await RequireWorkingAsync();
        Assert.Equal(SetupOutcome.AlreadyInstalled, await Commands(update).UpdateAsync(Token));
        // An older package never replaces a newer version.
        Assert.Equal(SetupOutcome.ChecksFailed, await Commands(_context).UpdateAsync(Token));

        await Installation.ExecuteAsync(Database, "INSERT INTO app.Department (Id, Name, IsActive) VALUES (900001, N'Scritto dopo', 1);");
        Assert.True(await Commands(update, log).RollbackAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.Equal(version, Journal.Version);
        Assert.Empty(Journal.Previous);
        Assert.False(Directory.Exists(update.ReleaseDirectory));
        Assert.Equal(1, await Installation.SqlAsync<int>(Database, "SELECT COUNT(*) FROM app.Department WHERE Id = 900001"));
        await RequireWorkingAsync();

        // With a schema that the previous version cannot use, going back would lose data: refused.
        await Installation.ExecuteAsync(Database, $"INSERT INTO ops.MigrationHistory (MigrationId, ProductVersion) VALUES (N'{Extra}_Breaking', N'1');");
        using var refused = new StringWriter();
        Assert.True(await Commands(update, log).UpdateAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.Equal(SetupOutcome.ChecksFailed, await Commands(update, refused).RollbackAsync(Token));
        Assert.Contains("andrebbero persi", refused.ToString(), StringComparison.Ordinal);
        await Installation.ExecuteAsync(Database, $"DELETE FROM ops.MigrationHistory WHERE MigrationId LIKE N'{Extra}%'; ALTER TABLE app.Instrument DROP COLUMN Prova; DELETE FROM app.Department;");
        Assert.True(await Commands(update, log).RollbackAsync(Token) == SetupOutcome.Completed, log.ToString());
        await RequireWorkingAsync();
    }

    [Fact]
    [Trait("Req", "FR-070")]
    [Trait("Req", "SEC-18")]
    public async Task A_new_certificate_is_applied_and_what_was_altered_is_repaired()
    {
        RequireInstallation();
        using var renewed = Installation.CreateCertificate("localhost");
        try
        {
            var changed = new SetupContext(_context.Answers.With(new JsonObject { ["certificateThumbprint"] = renewed.Thumbprint, ["allowedSqlPorts"] = new JsonArray(1433, 1500) }), _context.Payload);
            using var log = new StringWriter();
            Assert.True(await Commands(changed, log).ConfigureAsync(Token) == SetupOutcome.Completed, log.ToString());
            Assert.Equal([1433, 1500], _context.Files.ReadHost().AllowedSqlPorts);
            await RequireWorkingAsync(changed); // Its checks accept only that certificate.

            // Somebody touches the program, the tasks and the permissions.
            var victim = Path.Combine(_context.WebDirectory, "appsettings.json");
            await File.AppendAllTextAsync(victim, " ", Token);
            Run("schtasks.exe", "/Delete", "/TN", _context.TaskName, "/F");
            Run("icacls.exe", _context.Answers.InstallDirectory, "/grant", "*S-1-5-32-545:(OI)(CI)M");
            Assert.True(await Commands(changed, log).ConfigureAsync(Token) == SetupOutcome.Completed, log.ToString());
            await RequireWorkingAsync(changed);

            using var refused = new StringWriter();
            var other = new SetupContext(changed.Answers with { SiteName = "Altro", Database = "Altro" }, _context.Payload);
            Assert.Equal(SetupOutcome.ChecksFailed, await Commands(other, refused).ConfigureAsync(Token));
            Assert.Contains("siteName", refused.ToString(), StringComparison.Ordinal);
            Assert.Contains("move-database", refused.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            Assert.Equal(SetupOutcome.Completed, await Commands(_context).ConfigureAsync(Token));
            Installation.RemoveCertificate(renewed);
        }

        await RequireWorkingAsync();
    }

    [Fact]
    [Trait("Req", "FR-072")]
    [Trait("Req", "FR-074")]
    [Trait("Req", "FR-076")]
    [Trait("Req", "NFR-10")]
    public async Task A_new_server_takes_the_place_of_the_old_one()
    {
        RequireInstallation();
        await Installation.ExecuteAsync(Database, "INSERT INTO app.Department (Id, Name, IsActive) VALUES (900002, N'Officina', 1);");
        var data = await DataAsync();
        var other = installation.NewContext($"TI-Test-{Guid.NewGuid():N}"[..20]).Answers;
        // Only server and database, plus what must be different because the two "servers" are the same machine.
        var fields = new JsonObject
        {
            ["sqlServer"] = _context.Answers.SqlServer,
            ["database"] = Database,
            ["allowUntrustedSqlCertificate"] = true,
            ["siteName"] = other.SiteName,
            ["httpsPort"] = other.HttpsPort,
            ["httpPort"] = other.HttpPort,
            ["installDirectory"] = other.InstallDirectory,
            ["dataDirectory"] = other.DataDirectory,
        };
        using var log = new StringWriter();
        var total = Stopwatch.StartNew();
        var second = new SetupContext(await SetupRequest.OfDatabaseAsync(fields, Token), _context.Payload);
        Assert.Equal((_context.Answers.SiteHost, _context.Answers.AdministratorsGroup, _context.Answers.CertificateThumbprint),
            (second.Answers.SiteHost, second.Answers.AdministratorsGroup, second.Answers.CertificateThumbprint));
        try
        {
            Assert.True(await Program.RunAsync("attach", second, "", log, new SetupOptions()) == SetupOutcome.Completed, log.ToString());

            // It waits: the old server works, this one only looks.
            var checks = await new Verification(second).RunAsync(Token);
            Assert.DoesNotContain(checks, c => c.Status == CheckStatus.Failed);
            Assert.Contains("in attesa", checks.Single(c => c.Id == "schema").Detail, StringComparison.Ordinal);
            await RequireWorkingAsync();
            Assert.Equal(data, await DataAsync());

            var stopped = Stopwatch.StartNew();
            Assert.True(await Program.RunAsync("activate", second, "", log, new SetupOptions()) == SetupOutcome.Completed, log.ToString());
            stopped.Stop();
            await RequireWorkingAsync(second);
            total.Stop();
            Assert.True(stopped.Elapsed < TimeSpan.FromMinutes(5) && total.Elapsed < TimeSpan.FromMinutes(30), $"{stopped.Elapsed} {total.Elapsed}");

            // The old one stops within a minute, for the site and for the jobs.
            var limit = Stopwatch.StartNew();
            while (!(await PageAsync(_context)).Contains("non è quello attivo", StringComparison.Ordinal))
            {
                Assert.True(limit.Elapsed < TimeSpan.FromMinutes(1), "The old server still answers.");
                await Task.Delay(500, Token);
            }

            var runs = await Installation.SqlAsync<int>(Database, "SELECT COUNT(*) FROM ops.JobRun");
            var executable = _context.JobsExecutable;
            using (var process = Process.Start(new ProcessStartInfo(executable, ["run", "--data", _context.Answers.DataDirectory]) { CreateNoWindow = true, RedirectStandardOutput = true })!)
            {
                Assert.Contains("NotAllowed", await process.StandardOutput.ReadToEndAsync(Token), StringComparison.Ordinal);
            }

            Assert.Equal(runs, await Installation.SqlAsync<int>(Database, "SELECT COUNT(*) FROM ops.JobRun"));
            Assert.Contains(await new Verification(_context).RunAsync(Token, "jobs", "sqlsignin"), c => c is { Id: "schema", Status: CheckStatus.Failed });

            // The way back is the same command on the old server.
            Assert.True(await Program.RunAsync("activate", _context, "", log, new SetupOptions()) == SetupOutcome.Completed, log.ToString());
            await RequireWorkingAsync();
        }
        finally
        {
            Assert.True(Program.Uninstall(second, log), log.ToString());
            await Installation.ExecuteAsync("master", $"IF SUSER_ID(N'{second.WebLogin}') IS NOT NULL DROP LOGIN [{second.WebLogin}];");
            await Installation.ExecuteAsync(Database, $"IF USER_ID(N'{second.WebLogin}') IS NOT NULL DROP USER [{second.WebLogin}]; DELETE FROM app.Department;");
        }

        // Removed from the server, never from the database.
        Assert.False(Directory.Exists(second.Answers.InstallDirectory));
        await RequireWorkingAsync();
    }

    [Fact]
    [Trait("Req", "FR-074")]
    public async Task An_active_server_that_does_not_answer_needs_a_confirmation()
    {
        RequireInstallation();
        // Another server had been activated, and it is lost.
        await Installation.ExecuteAsync(Database, "UPDATE ops.Installation SET ActiveHost = N'perso.invalid', ActivationEpoch = ActivationEpoch + 1;");
        using var log = new StringWriter();
        Assert.Equal(SetupOutcome.ChecksFailed, await Commands(_context, log).ActivateAsync(Token));
        Assert.Contains("--confirm", log.ToString(), StringComparison.Ordinal);
        Assert.True(await Commands(_context, log, options: new SetupOptions(Confirm: true)).ActivateAsync(Token) == SetupOutcome.Completed, log.ToString());
        Assert.Equal(SetupOutcome.AlreadyInstalled, await Commands(_context).ActivateAsync(Token));
        await RequireWorkingAsync();
    }

    [Theory]
    [Trait("Req", "FR-073")]
    [InlineData("compared")]
    [InlineData("retired")]
    [InlineData("started")]
    public async Task A_move_that_stops_half_way_goes_back_to_the_old_database(string stage)
    {
        RequireInstallation();
        var source = _context.Files.ReadConnection().Current;
        var to = new SetupContext(_context.Answers with { Database = TestData.TestDatabase.NewName() }, _context.Payload);
        using var log = new StringWriter();
        try
        {
            await Assert.ThrowsAsync<PowerFailureException>(() => Commands(to, log, crashAt: stage).MoveDatabaseAsync(Token));
            Assert.False(Program.Uninstall(_context, log)); // It would leave the old database retired.
            Assert.True(await Commands(_context, log).RollbackAsync(Token) == SetupOutcome.Completed, log.ToString());
            Assert.Equal(source, _context.Files.ReadConnection().Current);
            await RequireWorkingAsync();
        }
        finally
        {
            await DropAsync(to.Answers.Database);
        }
    }

    [Fact]
    [Trait("Req", "FR-073")]
    public async Task The_database_moves_with_all_its_data_and_the_old_one_is_retired()
    {
        RequireInstallation();
        await Installation.ExecuteAsync(Database,
            """
            INSERT INTO app.InstrumentType (Id, Name, IsActive) VALUES (900010, N'Calibro', 1);
            INSERT INTO app.Department (Id, Name, IsActive) VALUES (900010, N'Officina', 1);
            INSERT INTO app.Location (Id, Name, IsActive) VALUES (900010, N'Armadio', 1);
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition) VALUES (900010, N'SPOSTA-1', N'Calibro', 900010, 900010, 900010, 1, 12, 1);
            INSERT INTO app.Calibration (Id, InstrumentId, Date, Origin, CreatedAt) VALUES (900010, 900010, '2026-01-31', 2, SYSUTCDATETIME());
            DECLARE @content varbinary(max) = CAST(REPLICATE(CAST('%PDF-1.4 prova ' AS varchar(max)), 100000) AS varbinary(max));
            INSERT INTO app.CalibrationDocument (CalibrationId, FileName, ContentType, Size, Sha256, Content) VALUES (900010, N'a.pdf', N'application/pdf', DATALENGTH(@content), HASHBYTES('SHA2_256', @content), @content);
            """);
        var original = _context.Files.ReadConnection().Current;
        var first = new SetupContext(_context.Answers with { Database = TestData.TestDatabase.NewName() }, _context.Payload);
        var second = new SetupContext(_context.Answers with { Database = TestData.TestDatabase.NewName() }, _context.Payload);
        var folder = await Installation.SqlAsync<string>("master", "SELECT CAST(SERVERPROPERTY('InstanceDefaultBackupPath') AS nvarchar(400))");
        using var log = new StringWriter();
        try
        {
            var data = await DataAsync();
            Assert.Equal(SetupOutcome.Planned, await Commands(first, options: new SetupOptions(Plan: true)).MoveDatabaseAsync(Token));
            Assert.True(await Commands(first, log).MoveDatabaseAsync(Token) == SetupOutcome.Completed, log.ToString());
            Assert.Equal(first.Answers.Database, Database);
            Assert.Equal(data, await DataAsync());
            await RequireWorkingAsync();

            // The old one is whole, and nobody can use it any more.
            Assert.Equal((1, 1), (await Installation.SqlAsync<int>(original.Database, "SELECT COUNT(*) FROM ops.Installation WHERE RetiredAt IS NOT NULL"),
                await Installation.SqlAsync<int>(original.Database, "SELECT COUNT(*) FROM app.CalibrationDocument")));
            using var refused = new StringWriter();
            Assert.Equal(SetupOutcome.ChecksFailed, await Commands(_context, refused).MoveDatabaseAsync(Token));
            Assert.Contains("esiste già", refused.ToString(), StringComparison.Ordinal);

            // Without rights the administrator of SQL Server runs the two scripts, and Setup goes on from there.
            var file = Path.Combine(folder, $"{second.Answers.Database}.bak");
            var accounts = InstallationScript.Build(new InstallationScriptOptions(
                second.Answers.Database, _context.WebLogin, _context.JobsLogin, _context.Files.ReadHost().InstallationId, Environment.MachineName, true, Existing: true));
            var sql = new InstallationDatabase(_context.Files.ReadConnection().Current, true);
            await sql.RunAsync(DatabaseScripts.MoveSource(first.Answers.Database, file), Token);

            // Somebody changes the copy before it is compared.
            await sql.RunAsync(DatabaseScripts.MoveTarget(second.Answers.Database, file, accounts), Token);
            await Installation.ExecuteAsync(second.Answers.Database, "UPDATE app.Instrument SET Description = N'Alterato';");
            using var different = new StringWriter();
            Assert.Equal(SetupOutcome.RolledBack, await Commands(second, different).MoveDatabaseAsync(Token));
            Assert.Contains("non sono uguali", different.ToString(), StringComparison.Ordinal);
            Assert.Contains("[app].[Instrument]", different.ToString(), StringComparison.Ordinal);
            await RequireWorkingAsync();

            await DropAsync(second.Answers.Database);
            await sql.RunAsync(DatabaseScripts.StartMaintenance(first.Answers.Database), Token);
            await sql.RunAsync(DatabaseScripts.MoveSource(first.Answers.Database, file + "2"), Token);
            await sql.RunAsync(DatabaseScripts.MoveTarget(second.Answers.Database, file + "2", accounts), Token);
            Assert.True(await Commands(second, log).MoveDatabaseAsync(Token) == SetupOutcome.Completed, log.ToString());
            Assert.Equal(data, await DataAsync());
            await RequireWorkingAsync();
        }
        finally
        {
            // The original comes back in use, for the other tests.
            await Installation.ExecuteAsync(original.Database, "UPDATE ops.Installation SET RetiredAt = NULL, MaintenanceOn = 0, MaintenanceMessage = NULL;");
            var used = new SetupContext(_context.Answers, _context.Payload) { InstallationId = _context.Files.ReadHost().InstallationId };
            var journal = Journal;
            journal.Begin(new ServerChange { Kind = ChangeKind.Configure, Answers = _context.Answers, Version = _context.Payload.Version });
            new ServerMover(TextWriter.Null).Move(used, used, original, _context.Files.ReadHost().ActivationEpoch);
            journal.Finish();
            await DropAsync(first.Answers.Database);
            await DropAsync(second.Answers.Database);
            await Installation.ExecuteAsync(original.Database, "DELETE FROM app.CalibrationDocument; DELETE FROM app.Calibration; DELETE FROM app.Instrument; DELETE FROM app.InstrumentType; DELETE FROM app.Department; DELETE FROM app.Location;");
        }

        await RequireWorkingAsync();
    }

    [Fact]
    [Trait("Req", "FR-072")]
    [Trait("Req", "NFR-06")]
    public async Task A_restored_copy_becomes_a_separate_test_environment_and_the_real_database_never_does()
    {
        RequireInstallation();
        await Installation.ExecuteAsync(Database,
            """
            INSERT INTO app.Setting (Section, Value, ChangedBy, ChangedAt) VALUES (N'rules', N'{"MailOn":true}', N'x', SYSUTCDATETIME());
            INSERT INTO ops.OutboxMail (Id, Kind, DedupKey, Recipient, Subject, Content, MessageKey, State, CreatedAt, NextAttemptAt, Attempts) VALUES (77, 1, N'copia', N'uno@example.invalid', N'Prova', N'{"Title":"Prova","Paragraphs":[],"Tables":[]}', NEWID(), 1, SYSUTCDATETIME(), '2099-01-01', 0);
            """);
        var name = TestData.TestDatabase.NewName();
        var source = new InstallationDatabase(_context.Files.ReadConnection().Current, true);
        var copy = new InstallationDatabase(source.Target with { Database = name }, true);
        var context = installation.NewContext($"TI-Test-{Guid.NewGuid():N}"[..20], a => a with { Database = name, SiteHost = Environment.MachineName });
        using var certificate = Installation.CreateCertificate(Environment.MachineName);
        context = new SetupContext(context.Answers with { CertificateThumbprint = certificate.Thumbprint }, _context.Payload);
        using var log = new StringWriter();
        try
        {
            // The real one is refused, whatever the operator believes.
            var real = new SetupContext(context.Answers with { Database = Database }, _context.Payload);
            Assert.Contains(new AttachDatabaseStep(real, "", testCopy: true).Check(), p => p.Contains("non risulta una copia", StringComparison.Ordinal));

            await copy.CreateFromAsync(await source.BackupAsync(null, Token), Token);
            Assert.True(await Program.RunAsync("attach", context, "", log, new SetupOptions(TestCopy: true)) == SetupOutcome.Completed, log.ToString());
            await RequireWorkingAsync(context);

            Assert.NotEqual(_context.Files.ReadHost().InstallationId, context.Files.ReadHost().InstallationId);
            Assert.Equal(("false", (byte)4), (await Installation.SqlAsync<string>(name, "SELECT JSON_VALUE(Value, '$.MailOn') FROM app.Setting WHERE Section = N'rules'"),
                await Installation.SqlAsync<byte>(name, "SELECT CAST(State AS tinyint) FROM ops.OutboxMail WHERE Id = 77")));
            Assert.Contains("Ambiente di prova", await PageAsync(context), StringComparison.Ordinal);
            await RequireWorkingAsync();
            // Now it has been used: it cannot be converted again.
            Assert.Contains(new AttachDatabaseStep(context, "", testCopy: true).Check(), p => p.Contains("non risulta una copia", StringComparison.Ordinal));
        }
        finally
        {
            Program.Uninstall(context, log);
            await DropAsync(name);
            await Installation.ExecuteAsync("master", $"IF SUSER_ID(N'{context.WebLogin}') IS NOT NULL DROP LOGIN [{context.WebLogin}];");
            Installation.RemoveCertificate(certificate);
            await Installation.ExecuteAsync(Database, "DELETE FROM app.Setting; DELETE FROM ops.OutboxMail;");
        }
    }

    [Fact]
    [Trait("Req", "FR-072")]
    public async Task A_database_that_cannot_be_attached_is_refused_with_the_reason()
    {
        RequireInstallation();
        var other = installation.NewContext($"TI-Test-{Guid.NewGuid():N}"[..20], a => a with { Database = Database });
        await Installation.ExecuteAsync(Database, "INSERT INTO app.Department (Id, Name, IsActive) VALUES (900003, N'x', 1); INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, RequestId) VALUES (900003, SYSUTCDATETIME(), 'S', N'x', 'x', 'x', N'1', N'1');");
        // A new installation says which command is needed.
        Assert.Contains("attach", Assert.Single(new DatabaseStep(other, "").Check()), StringComparison.Ordinal);
        Assert.Contains("non esiste", Assert.Single(new AttachDatabaseStep(new SetupContext(other.Answers with { Database = "TI_Test_mancante" }, _context.Payload), "", false).Check()), StringComparison.Ordinal);

        await Installation.ExecuteAsync(Database, $"INSERT INTO ops.MigrationHistory (MigrationId, ProductVersion) VALUES (N'{Extra}', N'1'); UPDATE ops.Installation SET RetiredAt = SYSUTCDATETIME();");
        try
        {
            var problems = new AttachDatabaseStep(other, "", false).Check();
            Assert.Contains(problems, p => p.Contains("più recente", StringComparison.Ordinal));
            Assert.Contains(problems, p => p.Contains("ritirato", StringComparison.Ordinal));
        }
        finally
        {
            await Installation.ExecuteAsync(Database, $"DELETE FROM ops.MigrationHistory WHERE MigrationId = N'{Extra}'; UPDATE ops.Installation SET RetiredAt = NULL; DELETE FROM app.Department;");
        }
    }

    /// <summary>The same package with another number, one more file and one more change of the schema.</summary>
    private SetupContext NewVersion(bool breaking, Action<ZipArchive>? damage = null)
    {
        var migration = Extra + (breaking ? "_Breaking" : "");
        var file = Path.Combine(installation.Work, $"{Guid.NewGuid():N}.zip");
        File.Copy(Installation.Package!, file);
        using (var archive = ZipFile.Open(file, ZipArchiveMode.Update))
        {
            damage?.Invoke(archive);
            var note = "versione nuova"u8.ToArray();
            using (var added = archive.CreateEntry("web/nuovo.txt").Open())
            {
                added.Write(note);
            }

            var entry = archive.GetEntry(Payload.ManifestName)!;
            PayloadManifest manifest;
            using (var content = entry.Open())
            {
                manifest = JsonSerializer.Deserialize<PayloadManifest>(content, JsonSerializerOptions.Web)!;
            }

            var files = manifest.Files.Where(f => archive.GetEntry(f.Key) is not null).Append(new("web/nuovo.txt", Convert.ToHexStringLower(SHA256.HashData(note))));
            entry.Delete();
            using var changed = archive.CreateEntry(Payload.ManifestName).Open();
            JsonSerializer.Serialize(changed, new PayloadManifest("99.0.0", files.ToDictionary(), [.. manifest.Migrations!, migration]), JsonSerializerOptions.Web);
        }

        return new SetupContext(_context.Answers, Payload.FromFile(file))
        {
            SchemaScript =
                $"""

                IF NOT EXISTS (SELECT 1 FROM ops.MigrationHistory WHERE MigrationId = N'{migration}')
                BEGIN
                    IF COL_LENGTH('app.Instrument', 'Prova') IS NULL ALTER TABLE app.Instrument ADD Prova int NULL;
                    INSERT INTO ops.MigrationHistory (MigrationId, ProductVersion) VALUES (N'{migration}', N'99');
                END;
                GO

                """,
        };
    }

    private SetupCommands Commands(SetupContext context, TextWriter? log = null, string? crashAt = null, SetupOptions? options = null)
    {
        log ??= TextWriter.Null;
        return new SetupCommands(context, Journal, installation.Work, log, options ?? new SetupOptions())
        {
            UndoOnFailure = crashAt is null,
            Mover = new ServerMover(log)
            {
                Stage = stage =>
                {
                    if (stage == crashAt)
                    {
                        throw new PowerFailureException();
                    }
                },
            },
        };
    }

    /// <summary>Every row of the data, without what the installation says of itself.</summary>
    private async Task<IReadOnlyList<string>> DataAsync() =>
        [.. (await new InstallationDatabase(_context.Files.ReadConnection().Current, true).FingerprintAsync(Token)).Where(l => l.StartsWith("[app]", StringComparison.Ordinal) || l.StartsWith("[audit]", StringComparison.Ordinal))];

    private Task<bool> MaintenanceAsync() => Installation.SqlAsync<bool>(Database, "SELECT MaintenanceOn FROM ops.Installation");

    private async Task RequireWorkingAsync(SetupContext? context = null)
    {
        var results = await new Verification(Program.InstalledContext(context ?? _context)).RunAsync(Token);
        var failed = results.Where(r => r.Status == CheckStatus.Failed).ToList();
        Assert.True(failed.Count == 0, Verification.Report(failed, DateTimeOffset.Now));
    }

    private static async Task<string> PageAsync(SetupContext context)
    {
        using var client = InstallationTests.Client(context, signIn: true);
        using var response = await client.GetAsync(new Uri(context.SiteUrl + "/admin"), Token);
        return await response.Content.ReadAsStringAsync(Token);
    }

    private static async Task DropAsync(string database)
    {
        SqlConnection.ClearAllPools();
        await Installation.ExecuteAsync("master",
            $"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END;");
        await Installation.RemoveCopiesAsync(database);
    }

    private static void Run(string tool, params string[] arguments)
    {
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool), arguments) { CreateNoWindow = true, RedirectStandardOutput = true })!;
        process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        Assert.Equal(0, process.ExitCode);
    }

    private void RequireInstallation()
    {
        Assert.SkipWhen(Installation.Package is null, "TI_PACKAGE is not set.");
        Assert.True(installation.Outcome == SetupOutcome.Completed, installation.Log.ToString());
    }

    /// <summary>Setup stops there, without the time to put anything back.</summary>
    private sealed class PowerFailureException : Exception;
}
