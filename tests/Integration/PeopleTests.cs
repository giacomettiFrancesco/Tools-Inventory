using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application;
using ToolsInventory.Application.People;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.People;
using ToolsInventory.Infrastructure;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>Each test has its own database, clock and directory.</summary>
public sealed class PeopleTests : IAsyncLifetime
{
    private readonly FakeTime _time = new() { Now = new DateTimeOffset(2027, 3, 15, 9, 0, 0, TimeSpan.Zero) };
    private readonly FakeDirectory _directory = new();
    private InventoryDatabase _database = null!;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() =>
        _database = await InventoryDatabase.CreateAsync(SyntheticInventory.Create(instruments: 250, calibrations: 250), CancellationToken.None);

    public ValueTask DisposeAsync() => _database.DisposeAsync();

    [Fact]
    [Trait("Req", "FR-010")]
    [Trait("Req", "FR-011")]
    public async Task Three_changes_leave_three_periods_without_gaps_or_overlaps()
    {
        foreach (var number in (int[])[1, 2, 3])
        {
            await AssignAsync(7, Sid(number));
            _time.Now += TimeSpan.FromDays(10.4);
        }

        await using var db = _database.NewContext();
        var periods = await new PeopleStore(db).ReadHistoryAsync(7, Token);

        Assert.Equal(["Persona 3", "Persona 2", "Persona 1"], periods.Select(p => p.Name));
        Assert.Null(periods[0].EndedAt);
        Assert.Equal(periods[0].StartedAt, periods[1].EndedAt);
        Assert.Equal(periods[1].StartedAt, periods[2].EndedAt);
        Assert.All(periods, p => Assert.Equal("SIM\\prova", p.AssignedBy));

        // The same person again changes nothing; nobody closes the last period.
        await AssignAsync(7, Sid(3));
        Assert.Equal(3, (await new PeopleStore(db).ReadHistoryAsync(7, Token)).Count);
        await AssignAsync(7, null);
        Assert.All(await new PeopleStore(db).ReadHistoryAsync(7, Token), p => Assert.NotNull(p.EndedAt));
    }

    [Theory]
    [Trait("Req", "FR-010")]
    [InlineData(6)] // Disabled.
    [InlineData(99)] // Does not exist.
    public async Task Only_enabled_people_of_the_directory_can_be_chosen(int number)
    {
        await Assert.ThrowsAsync<BusinessRuleException>(() => AssignAsync(7, Sid(number)));
        await using var db = _database.NewContext();
        Assert.False(await db.Assignments.AnyAsync(Token));
        Assert.False(await db.People.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-012")]
    public async Task Two_hundred_instruments_move_together_or_not_at_all()
    {
        await using var db = _database.NewContext();
        await AssignAsync(201, Sid(1));
        var from = await db.People.Select(p => p.Id).SingleAsync(Token);
        await db.Database.ExecuteSqlRawAsync(
            """
            INSERT INTO app.Assignment (Id, InstrumentId, PersonId, PersonNameSnapshot, StartedAt, AssignedBy)
            SELECT Id, Id, (SELECT Id FROM app.Person), N'Persona 1', '2027-01-01', N'x' FROM app.Instrument WHERE Id <= 199;
            -- One instrument in the middle cannot be given to person 2.
            ALTER TABLE app.Assignment ADD CONSTRAINT CK_Provoked CHECK (InstrumentId <> 150 OR PersonNameSnapshot <> N'Persona 2');
            """, Token);
        var audit = await db.AuditEntries.CountAsync(Token);

        await Assert.ThrowsAnyAsync<Exception>(() => MoveAsync(from, Sid(2)));
        Assert.Equal(200, await db.Assignments.CountAsync(a => a.PersonId == from && a.EndedAt == null, Token));
        Assert.Equal(200, await db.Assignments.CountAsync(Token));
        Assert.Equal(audit, await db.AuditEntries.CountAsync(Token));

        await db.Database.ExecuteSqlRawAsync("ALTER TABLE app.Assignment DROP CONSTRAINT CK_Provoked;", Token);
        Assert.Equal(200, await MoveAsync(from, Sid(2)));
        Assert.Equal(0, await db.Assignments.CountAsync(a => a.PersonId == from && a.EndedAt == null, Token));
        Assert.Equal(200, await db.Assignments.CountAsync(a => a.PersonId != from && a.EndedAt == null, Token));
        // One instant for all of them.
        Assert.Equal(1, await db.Assignments.Where(a => a.EndedAt == null).Select(a => a.StartedAt).Distinct().CountAsync(Token));

        await Assert.ThrowsAsync<BusinessRuleException>(() => MoveAsync(from, Sid(3))); // Nothing left to move.
    }

    [Fact]
    [Trait("Req", "FR-011")]
    public async Task A_period_closed_by_somebody_else_cannot_be_closed_again()
    {
        await AssignAsync(7, Sid(1));
        await using var slow = _database.NewContext();
        await Assert.ThrowsAsync<ConcurrentChangeException>(() => TestCaller.UnitOfWork(slow, AppRole.Operator).RunAsync(
            Operation.ManageInstruments,
            async token =>
            {
                var open = await slow.Assignments.AsTracking().SingleAsync(a => a.InstrumentId == 7 && a.EndedAt == null, token);
                _time.Now += TimeSpan.FromHours(1);
                await AssignAsync(7, Sid(2)); // Meanwhile, from another PC.
                open.EndedAt = _time.Now.UtcDateTime.AddHours(1);
            },
            Token));

        await using var db = _database.NewContext();
        var periods = await new PeopleStore(db).ReadHistoryAsync(7, Token);
        Assert.Equal(periods[0].StartedAt, periods[1].EndedAt);
    }

    [Fact]
    [Trait("Req", "FR-014")]
    [Trait("Req", "SEC-11")]
    public async Task The_alignment_updates_people_and_leaves_the_history_alone()
    {
        foreach (var number in (int[])[1, 2, 3])
        {
            await AssignAsync(number, Sid(number));
        }

        _directory.People[1] = _directory.People[1] with { DisplayName = "Persona Sposata", Mail = "nuova@example.invalid" };
        _directory.People[2] = _directory.People[2] with { Enabled = false };
        _directory.People.Remove(3);

        // With the rights of the real account of the jobs, not with those of the tests.
        Assert.Equal(new AlignmentResult(3, 3), await AlignAsJobsAsync());

        await using var db = _database.NewContext();
        var people = await db.People.OrderBy(p => p.Sid).ToListAsync(Token);
        Assert.Equal(("Persona Sposata", "nuova@example.invalid", AccountState.Enabled), (people[0].DisplayName, people[0].Mail, people[0].AccountState));
        Assert.Equal([AccountState.Disabled, AccountState.Missing], people.Skip(1).Select(p => p.AccountState));
        Assert.Equal("Persona 1", (await new PeopleStore(db).ReadHistoryAsync(1, Token))[0].Name);
        Assert.Equal(3, await db.AuditEntries.CountAsync(e => e.Operation == nameof(Operation.AlignPeople), Token));

        // Nothing has changed since: no entry every day for every person.
        Assert.Equal(new AlignmentResult(3, 0), await AlignAsJobsAsync());
        Assert.Equal(3, await db.AuditEntries.CountAsync(e => e.Operation == nameof(Operation.AlignPeople), Token));
    }

    /// <summary>Active Directory allows 256 characters, the database 200: one such name would stop the alignment of everybody, every day.</summary>
    [Fact]
    [Trait("Req", "FR-014")]
    public async Task A_name_longer_than_the_database_allows_is_shortened_and_stops_nobody()
    {
        await AssignAsync(1, Sid(1));
        await AssignAsync(2, Sid(2));
        var one = _directory.People[1];
        _directory.People[1] = new DirectoryPerson(one.ObjectGuid, one.Sid, new string('x', 256), one.Mail, new string('y', 256), one.Enabled);
        _directory.People[2] = _directory.People[2] with { Enabled = false };

        Assert.Equal(new AlignmentResult(2, 2), await AlignAsJobsAsync());

        await using var db = _database.NewContext();
        var people = await db.People.OrderBy(p => p.Sid).ToListAsync(Token);
        Assert.Equal((new string('x', 200), new string('y', 200)), (people[0].DisplayName, people[0].Department));
        Assert.Equal(AccountState.Disabled, people[1].AccountState);
    }

    [Fact]
    [Trait("Req", "FR-014")]
    public async Task When_the_directory_knows_nobody_any_more_nothing_is_touched()
    {
        foreach (var number in (int[])[1, 2, 3, 4, 5])
        {
            await AssignAsync(number, Sid(number));
        }

        _directory.People.Clear();
        await Assert.ThrowsAsync<DirectoryUnavailableException>(AlignAsJobsAsync);
        await using var db = _database.NewContext();
        Assert.All(await db.People.ToListAsync(Token), p => Assert.Equal(AccountState.Enabled, p.AccountState));
    }

    [Fact]
    [Trait("Req", "FR-014")]
    public async Task The_only_responsible_person_can_really_have_left()
    {
        await AssignAsync(1, Sid(1));
        _directory.People.Clear();
        Assert.Equal(new AlignmentResult(1, 1), await AlignAsJobsAsync());
    }

    [Fact]
    [Trait("Req", "SEC-11")]
    public void The_jobs_may_only_do_their_own_work()
    {
        var jobs = new JobsCaller("jobs", "1");
        Operation[] own = [Operation.AlignPeople, Operation.SendMail, Operation.ImportHistory];
        Assert.All(own, jobs.Demand);
        Assert.All(Enum.GetValues<Operation>().Except(own), o => Assert.Throws<AccessDeniedException>(() => jobs.Demand(o)));
    }

    [Fact]
    [Trait("Req", "FR-014")]
    public async Task The_daily_part_of_a_run_is_done_once_a_day_and_again_after_a_failure()
    {
        await using var db = _database.NewContext();
        var runner = new JobRunner(db, InventoryDatabase.Server, _time);
        var times = 0;

        // 22:30 UTC on 14 March is 23:30 in Rome: still the 14th.
        _time.Now = new DateTimeOffset(2027, 3, 14, 22, 30, 0, TimeSpan.Zero);
        await Assert.ThrowsAsync<TimeoutException>(() => RunAsync(() => throw new TimeoutException()));
        await RunAsync(() => times++);
        await RunAsync(() => times++);
        Assert.Equal(1, times);

        _time.Now += TimeSpan.FromHours(1); // 00:30 in Rome.
        await RunAsync(() => times++);
        await RunAsync(() => times++);
        Assert.Equal(2, times);

        Task RunAsync(Action work) => runner.RunAsync("run", token => runner.OnceADayAsync(
            "daily", new RomeClock(_time).Today, RomeClock.Zone,
            _ =>
            {
                work();
                return Task.CompletedTask;
            }, token), Token);
    }

    private static string Sid(int number) => $"S-1-5-21-1-2-3-{number}";

    private async Task AssignAsync(int instrumentId, string? sid)
    {
        await using var db = _database.NewContext();
        await Assigner(db).OneAsync(instrumentId, sid, Token);
    }

    private async Task<int> MoveAsync(int fromPersonId, string sid)
    {
        await using var db = _database.NewContext();
        return (await Assigner(db).AllAsync(fromPersonId, sid, null, Token)).Count;
    }

    private AssignResponsible Assigner(InventoryDbContext db)
    {
        var caller = new TestCaller(AppRole.Operator);
        return new AssignResponsible(caller, new UnitOfWork(db, caller, InventoryDatabase.Server, _time), new PeopleStore(db), _directory, _time);
    }

    private async Task<AlignmentResult> AlignAsJobsAsync()
    {
        await using var db = _database.NewContext();
        await db.Database.OpenConnectionAsync(Token);
        await db.Database.ExecuteSqlRawAsync(
            """
            IF USER_ID('test_jobs') IS NULL CREATE USER test_jobs WITHOUT LOGIN;
            ALTER ROLE ti_jobs ADD MEMBER test_jobs;
            EXECUTE AS USER = 'test_jobs';
            """, Token);
        try
        {
            var caller = new JobsCaller("jobs", "run-1");
            return await new AlignPeople(caller, new UnitOfWork(db, caller, InventoryDatabase.Server, _time), new PeopleStore(db), _directory).ExecuteAsync(Token);
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync("REVERT;", CancellationToken.None);
        }
    }

    private sealed class FakeTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeDirectory : IPeopleDirectory
    {
        public Task<DirectoryPerson?> FindByLoginAsync(string login, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Dictionary<int, DirectoryPerson> People { get; } = Enumerable.Range(1, 6).ToDictionary(
            n => n, n => new DirectoryPerson(new Guid(n, 0, 0, new byte[8]), Sid(n), $"Persona {n}", $"p{n}@example.invalid", "Prove", n != 6));

        public Task<IReadOnlyList<DirectoryPerson>> SearchAsync(string text, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<DirectoryPerson?> FindBySidAsync(string sid, CancellationToken cancellationToken) =>
            Task.FromResult(People.Values.FirstOrDefault(p => p.Sid == sid));

        public Task<IReadOnlyList<DirectoryPerson>> FindAsync(IReadOnlyCollection<Guid> objectGuids, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<DirectoryPerson>>([.. People.Values.Where(p => objectGuids.Contains(p.ObjectGuid))]);
    }
}
