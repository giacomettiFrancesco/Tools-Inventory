using System.Security.Cryptography.X509Certificates;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using MimeKit;
using ToolsInventory.Application;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;

namespace ToolsInventory.Tests.Integration;

/// <summary>A clock that moves only when the test says so.</summary>
internal sealed class ManualTime(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    /// <summary>A day and an hour of Rome.</summary>
    public static DateTimeOffset At(DateOnly day, int hour, int minute = 0)
    {
        var local = day.ToDateTime(new TimeOnly(hour, minute));
        return new DateTimeOffset(local, RomeClock.Zone.GetUtcOffset(local)).ToUniversalTime();
    }

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>The jobs with their real services, a database, a clock that can be moved and a mail server that keeps everything.</summary>
internal sealed class MailWorld : IAsyncDisposable
{
    public const string Manager = "gestori@example.invalid";
    private readonly ServiceProvider _services;

    private MailWorld(InventoryDatabase database, MailOptions? options, KeyProtection? protection)
    {
        Database = database;
        var services = new ServiceCollection();
        services.AddDbContext<InventoryDbContext>(o => InventoryDbContext.Configure(o, database.ConnectionString));
        services.AddSingleton<TimeProvider>(Time);
        services.AddSingleton(InventoryDatabase.Server);
        services.AddTransient<ICaller>(_ => Caller);
        services.AddScoped<IUnitOfWork, UnitOfWork>();
        services.AddScoped<Application.Administration.ISecurityEvents, NoEvents>();
        services.AddScoped<SaveMailServer>();
        services.AddMail(options ?? Options(), protection ?? new KeyProtection(null, ThisMachine: true));
        _services = services.BuildServiceProvider();
    }

    public InventoryDatabase Database { get; }

    public FakeRelay Relay { get; } = new();

    public ManualTime Time { get; } = new(ManualTime.At(new DateOnly(2027, 1, 1), 8));

    public ICaller Caller { get; set; } = new JobsCaller("SIM\\processi", "esecuzione-1");

    public static MailOptions Options(bool allowUnencrypted = true, X509Certificate2? trusted = null, X509Certificate2? authority = null) => new(
        "https://strumenti.example.invalid", ["localhost"], [], allowUnencrypted)
    {
        Authority = authority,
        CertificateValidation = trusted is null ? null : (_, shown, _, _) => shown?.GetCertHashString() == trusted.Thumbprint,
    };

    /// <summary>Ready to send: the relay is configured and the mail is on.</summary>
    public static async Task<MailWorld> CreateAsync(
        CancellationToken cancellationToken, MailOptions? options = null, KeyProtection? protection = null, bool on = true, MailEncryption encryption = MailEncryption.None)
    {
        var world = new MailWorld(await InventoryDatabase.CreateAsync(null, cancellationToken), options, protection);
        await world.SaveAsync(new MailServer { Server = "localhost", Port = world.Relay.Port, Encryption = encryption, Sender = "strumenti@example.invalid" });
        await world.SaveAsync(new Rules { MailOn = on, ManagerAddresses = [Manager] });
        return world;
    }

    public Task SaveAsync(MailServer server) => AsAdministratorAsync(async services =>
    {
        var settings = services.GetRequiredService<IPanelSettings>();
        var version = (await settings.ReadMailServerAsync(default)).Version;
        await services.GetRequiredService<IUnitOfWork>().RunAsync(Operation.Administer, t => settings.SaveAsync(server, null, true, version, t), default);
    });

    public Task SaveAsync(Rules rules) => AsAdministratorAsync(async services =>
    {
        var settings = services.GetRequiredService<IPanelSettings>();
        var version = (await settings.ReadRulesAsync(default)).Version;
        await services.GetRequiredService<IUnitOfWork>().RunAsync(Operation.Administer, t => settings.SaveAsync(rules, version, t), default);
    });

    public async Task AsAdministratorAsync(Func<IServiceProvider, Task> work)
    {
        var before = Caller;
        Caller = new TestCaller(AppRole.Administrator);
        try
        {
            await using var scope = _services.CreateAsyncScope();
            await work(scope.ServiceProvider);
        }
        finally
        {
            Caller = before;
        }
    }

    /// <summary>A run of the scheduled task at the given time.</summary>
    public async Task<JobOutcome> RunAsync(DateTimeOffset? at = null)
    {
        Time.Now = at ?? Time.Now;
        await using var db = Database.NewContext();
        var runner = new JobRunner(db, InventoryDatabase.Server, Time);
        await using var output = new StringWriter();
        var work = new ScheduledWork(runner, _services.GetRequiredService<IServiceScopeFactory>(), Time, output);
        return await runner.RunAsync("run", work.RunAsync, default);
    }

    /// <summary>What the relay has received, parsed.</summary>
    public IReadOnlyList<(string Recipient, MimeMessage Message)> Received() =>
    [
        .. Relay.Received.Select(m =>
        {
            using var data = new MemoryStream(System.Text.Encoding.UTF8.GetBytes(m.Data));
            return (m.Recipients.Single(), MimeMessage.Load(data));
        }),
    ];

    public async Task<IReadOnlyList<OutboxMail>> QueueAsync()
    {
        await using var db = Database.NewContext();
        return await db.OutboxMails.OrderBy(m => m.Id).ToListAsync();
    }

    /// <summary>An instrument with the given due date and responsible person, or none.</summary>
    public async Task AddInstrumentAsync(int id, string code, DateOnly? due, int? person = null, string description = "Calibro")
    {
        await using var db = Database.NewContext();
        await db.Database.ExecuteSqlAsync(
            $"""
            IF NOT EXISTS (SELECT 1 FROM app.InstrumentType)
            BEGIN
                INSERT INTO app.InstrumentType (Id, Name, IsActive) VALUES (1, N'Tipo', 1);
                INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Reparto', 1);
                INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Officina', 1);
            END;
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, FirstDueDate, Condition)
            VALUES ({id}, {code}, {description}, 1, 1, 1, 1, 12, {due}, 1);
            """);
        if (person is not null)
        {
            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO app.Assignment (Id, InstrumentId, PersonId, PersonNameSnapshot, StartedAt, AssignedBy) VALUES ({id}, {id}, {person}, N'x', '2026-01-01', N'x');");
        }
    }

    /// <param name="id">Identifier.</param>
    /// <param name="mail">Address, or null.</param>
    /// <param name="state">1 enabled, 2 disabled, 3 no longer in the directory.</param>
    public async Task AddPersonAsync(int id, string? mail, int state = 1)
    {
        await using var db = Database.NewContext();
        await db.Database.ExecuteSqlAsync(
            $"INSERT INTO app.Person (Id, ObjectGuid, Sid, DisplayName, Mail, AccountState) VALUES ({id}, NEWID(), {$"S-1-5-21-7-7-7-{id}"}, {$"Persona {id}"}, {mail}, {state});");
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await Relay.DisposeAsync();
        await Database.DisposeAsync();
    }

    private sealed class NoEvents : Application.Administration.ISecurityEvents
    {
        public void SettingChanged(string setting, string detail)
        {
        }

        public void CalibrationVoided(int calibrationId, int instrumentId)
        {
        }
    }
}
