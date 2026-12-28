using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;
using ToolsInventory.DevAuth;
using ToolsInventory.Tests.Integration;
using ToolsInventory.Web.Security;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>The administration panel. Each test has its own database: roles and maintenance concern everybody.</summary>
public class AdminTests
{
    private static readonly string[] Pages = ["/admin", "/admin/connessione", "/admin/ruoli", "/admin/aspetto", "/admin/aspetto/anteprima", "/admin/manutenzione", "/admin/audit", "/admin/documenti", "/admin/regole", "/admin/posta", "/admin/invii"];

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "SEC-15")]
    [Trait("Req", "FR-060")]
    public async Task Only_administrators_can_open_or_use_any_page_of_the_panel()
    {
        await using var site = await Site.StartAsync();
        foreach (var page in Pages)
        {
            foreach (var user in (string[])["lettore", "operatore", "gestore", "esterno"])
            {
                Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(user, page)).Status);
                Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, page, [])).Status);
            }

            Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("amministratore", page)).Status);
        }
    }

    [Fact]
    [Trait("Req", "FR-060")]
    [Trait("Req", "FR-066")]
    [Trait("Req", "SEC-02")]
    public async Task The_group_of_the_old_managers_works_until_it_is_taken_away_and_cannot_be_given_again()
    {
        const string Notice = "Ruolo non più usato", User = "vecchio-gestore";
        await using var site = await Site.StartAsync($"INSERT INTO app.RoleMapping (Role, GroupSid, GroupName) VALUES (3, '{SimulatedDirectory.GroupSid(AppRole.Manager)}', N'TI-Gestori');");
        // After the update nobody is left outside, and whoever administers sees that the group is still there.
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync(User, "/strumenti/nuovo")).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(User, "/admin")).Status);
        var page = await site.GetAsync("amministratore", "/admin/ruoli");
        Assert.All([Notice, "TI-Gestori"], text => Assert.Contains(text, page.Body, StringComparison.Ordinal));
        Assert.DoesNotContain("role=Manager", page.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("Cerca il gruppo", (await site.GetAsync("amministratore", "/admin/ruoli?role=Manager")).Body, StringComparison.Ordinal);

        var given = await site.PostAsync("amministratore", "/admin/ruoli?handler=Set", ("role", "Manager"), ("sid", SimulatedDirectory.GroupSid(AppRole.Reader)));
        Assert.Contains("Il ruolo Gestore non esiste più", given.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("lettore", "/strumenti/nuovo")).Status);

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin/ruoli?handler=Clear", ("role", "Manager"))).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(User, "/strumenti")).Status);
        Assert.DoesNotContain(Notice, (await site.GetAsync("amministratore", "/admin/ruoli")).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("operatore", "/strumenti/nuovo")).Status);
    }

    [Fact]
    [Trait("Req", "FR-066")]
    [Trait("Req", "SEC-02")]
    public async Task A_role_belongs_to_the_group_chosen_in_the_directory_and_changes_at_once()
    {
        await using var site = await Site.StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/")).Status);

        var found = await site.GetAsync("amministratore", "/admin/ruoli?role=Reader&text=magaz");
        Assert.Contains("Magazzino", found.Body, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin/ruoli?handler=Clear", [("role", "Reader")])).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("lettore", "/")).Status);

        var sid = SimulatedDirectory.GroupSid(AppRole.Reader);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin/ruoli?handler=Set", [("role", "Reader"), ("sid", sid)])).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/")).Status);

        await using var db = site.Database.NewContext();
        Assert.Equal("TI-Lettori", (await db.RoleMappings.SingleAsync(m => m.Role == AppRole.Reader, Token)).GroupName);
        Assert.Equal(2, await db.AuditEntries.CountAsync(e => e.Entity == "RoleMapping" && e.Operation == "Administer", Token));
        Assert.Contains(site.Events, e => e.Contains("Role Reader", StringComparison.Ordinal) && e.Contains(sid, StringComparison.Ordinal));
    }

    [Theory]
    [Trait("Req", "FR-066")]
    [Trait("Req", "SEC-15")]
    [InlineData("Administrator", null)]
    [InlineData("Reader", "S-1-5-21-9-9-9-9")]
    public async Task The_administrators_group_and_invented_groups_are_refused(string role, string? sid)
    {
        await using var site = await Site.StartAsync();
        var response = await site.PostAsync("amministratore", "/admin/ruoli?handler=Set",
            [("role", role), ("sid", sid ?? SimulatedDirectory.GroupSid(AppRole.Reader))]);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Contains("alert-danger", response.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("amministratore", "/admin")).Status);
        await using var db = site.Database.NewContext();
        Assert.Equal(0, await db.AuditEntries.CountAsync(Token));
    }

    [Fact]
    [Trait("Req", "SEC-02")]
    public async Task A_group_that_holds_the_whole_domain_cannot_be_given_a_role()
    {
        await using var site = await Site.StartAsync();
        var response = await site.PostAsync("amministratore", "/admin/ruoli?handler=Set",
            [("role", "Manager"), ("sid", SimulatedDirectory.EveryoneGroupSid)]);

        Assert.Equal(HttpStatusCode.OK, response.Status);
        Assert.Contains("alert-danger", response.Body, StringComparison.Ordinal);
        await using var db = site.Database.NewContext();
        Assert.Equal(0, await db.AuditEntries.CountAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-066")]
    public async Task When_the_directory_is_down_the_roles_already_assigned_still_work()
    {
        await using var site = await Site.StartAsync();
        site.App.Services.GetRequiredService<SimulatedDirectory>().IsDown = true;

        var page = await site.GetAsync("amministratore", "/admin/ruoli?role=Reader&text=magaz");
        Assert.Contains("Active Directory non risponde", page.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/")).Status);
    }

    [Fact]
    [Trait("Req", "FR-067")]
    public async Task During_maintenance_only_the_panel_opens()
    {
        await using var site = await Site.StartAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync(
            "amministratore", "/admin/manutenzione", [("on", "true"), ("Message", "Torniamo <b>alle 14</b>")])).Status);

        foreach (var user in (string[])["lettore", "gestore", "amministratore"])
        {
            var home = await site.GetAsync(user, "/");
            Assert.Equal(HttpStatusCode.ServiceUnavailable, home.Status);
            Assert.Contains("Torniamo &lt;b&gt;alle 14&lt;/b&gt;", home.RawBody, StringComparison.Ordinal);
        }

        Assert.All(await Task.WhenAll(Pages.Select(p => site.GetAsync("amministratore", p))), r => Assert.Equal(HttpStatusCode.OK, r.Status));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin/manutenzione", [("on", "false")])).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/")).Status);
        Assert.Contains(site.Events, e => e.Contains("Maintenance", StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task Every_component_that_stops_shows_as_an_error()
    {
        await using var site = await Site.StartAsync();
        await using var db = site.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            "INSERT INTO ops.JobRun (Id, Command, StartedAt, EndedAt, Succeeded) VALUES (1, 'run', SYSUTCDATETIME(), SYSUTCDATETIME(), 1);", Token);
        Assert.DoesNotContain(await ExamineAsync(site), c => c.Level == HealthLevel.Error);

        site.App.Services.GetRequiredService<SimulatedDirectory>().IsDown = true;
        await AssertFaultAsync(site, "Active Directory", HealthLevel.Error);
        site.App.Services.GetRequiredService<SimulatedDirectory>().IsDown = false;

        await db.Database.ExecuteSqlRawAsync("UPDATE ops.JobRun SET EndedAt = DATEADD(minute, -40, SYSUTCDATETIME());", Token);
        await AssertFaultAsync(site, "Processi pianificati", HealthLevel.Warning);
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.JobRun SET EndedAt = DATEADD(minute, -121, SYSUTCDATETIME());", Token);
        await AssertFaultAsync(site, "Processi pianificati", HealthLevel.Error);
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.JobRun SET EndedAt = DATEADD(day, 30, SYSUTCDATETIME());", Token); // The clock was wrong.
        await AssertFaultAsync(site, "Processi pianificati", HealthLevel.Error);
        await db.Database.ExecuteSqlRawAsync("UPDATE ops.JobRun SET EndedAt = SYSUTCDATETIME();", Token);

        await db.Database.ExecuteSqlRawAsync("UPDATE ops.Installation SET ActiveHost = N'altro';", Token);
        await AssertFaultAsync(site, "Server attivo", HealthLevel.Error);
    }

    [Fact]
    [Trait("Req", "FR-074")]
    public async Task On_a_server_that_is_not_active_only_administrators_may_look()
    {
        await using var site = await Site.StartAsync("UPDATE ops.Installation SET ActiveHost = N'altro';");
        var reader = await site.GetAsync("lettore", "/");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reader.Status);
        Assert.Contains("Server non attivo", reader.Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("amministratore", "/admin")).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await site.GetAsync("amministratore", "/")).Status); // To the panel.
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await site.PostAsync("amministratore", "/admin/manutenzione", [("on", "true")])).Status);
    }

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task The_overview_lists_what_is_still_to_be_set_until_it_is_done()
    {
        await using var site = await Site.StartAsync("DELETE FROM app.RoleMapping WHERE Role = 2;");
        var before = (await site.GetAsync("amministratore", "/admin")).Body;
        Assert.Contains("Da completare", before, StringComparison.Ordinal);
        Assert.Contains("Gruppo degli Operatori", before, StringComparison.Ordinal);
        Assert.DoesNotContain("Gruppo dei Lettori", before, StringComparison.Ordinal);
        Assert.Contains("Server di posta</a>", before, StringComparison.Ordinal);

        await site.ExecuteAsync(
            """
            INSERT INTO app.RoleMapping (Role, GroupSid, GroupName) VALUES (2, 'S-1-5-21-1000000001-1000000002-1000000003-2002', N'TI-Operatori');
            INSERT INTO app.Setting (Section, Value, ChangedBy, ChangedAt) VALUES (N'mail', N'{"Server":"posta.example.invalid"}', N'x', SYSUTCDATETIME()), (N'rules', N'{"MailOn":true,"ManagerAddresses":["uno@example.invalid"]}', N'x', SYSUTCDATETIME());
            INSERT INTO app.Appearance (Id, AuthorSid, PublishedBy, PublishedAt, AppName, PrimaryColor, AccentColor, HeaderColor, Font, DefaultTheme) VALUES (1, 'S-1', N'x', SYSUTCDATETIME(), N'Prova', '#005A9C', '#005A9C', '#005A9C', 1, 1);
            """);
        Assert.DoesNotContain("Da completare", (await site.GetAsync("amministratore", "/admin")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-061")]
    public async Task The_audit_log_says_in_words_only_what_has_changed()
    {
        await using var site = await Site.StartAsync(
            """
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId) VALUES
                (1, '2027-03-14', 'S-1', N'SIM\anna', 'ManageInstruments', 'Instrument', N'7', N'{"Condition":"InUse","FirstDueDate":null,"SubjectToCalibration":true}', N'{"Condition":"OnLoan","FirstDueDate":"2027-05-01","SubjectToCalibration":false}', N'r1'),
                (2, '2027-03-14', 'S-1', N'SIM\anna', 'RecordCalibration', 'Calibration', N'9', NULL, N'{"Id":9,"InTolerance":true,"Suitable":false,"Notes":null,"OperatorSid":"S-1","Number":12}', N'r2'),
                (3, '2027-03-14', 'S-1', N'SIM\anna', 'Administer', 'Setting', N'rules', N'{"Value":"{\"MailOn\":false,\"DueSoonDays\":30}","ChangedBy":"x"}', N'{"Value":"{\"MailOn\":true,\"DueSoonDays\":30}","ChangedBy":"y"}', N'r3'),
                (4, '2027-03-14', 'S-1', N'SIM\anna', 'Administer', 'RoleMapping', N'2', N'{"Role":"Operator","GroupName":"TI-Vecchi"}', NULL, N'r4'),
                (5, '2027-03-14', 'S-1', N'SIM\anna', 'SomethingNew', 'Unknown', N'1', N'not json', N'{"Odd":"<b>"}', N'r5'),
                (6, '2027-03-14', 'S-1', N'SIM\anna', 'Administer', 'Setting', N'mail', N'{"Secret":null}', N'{"Secret":"200 bytes"}', N'r6'),
                (7, '2027-03-14', 'S-1', N'SIM\anna', 'Administer', 'Setting', N'documents', NULL, N'{"Section":"documents","Value":"{\"Header\":\"Prova\"}","Secret":null}', N'r7'),
                (8, '2027-03-14', 'S-1', N'SIM\anna', 'Administer', 'Setting', N'mail', NULL, N'{"Section":"mail","Secret":"90 bytes"}', N'r8'),
                (9, '2027-03-14', 'S-1', N'SIM\anna', 'ManageInstruments', 'Instrument', N'8', N'{"Serial":null,"Notes":null}', N'{"Serial":"2026-01-05","Notes":"(vuoto)"}', N'r9');
            """);
        var page = await site.GetAsync("amministratore", "/admin/audit");
        var text = System.Text.RegularExpressions.Regex.Replace(System.Text.RegularExpressions.Regex.Replace(page.Body, "<details>.*?</details>|<[^>]+>", " ", System.Text.RegularExpressions.RegexOptions.Singleline), "\\s+", " ");
        Assert.All(
            [
                "Cambio di condizione Strumento (numero interno 7) Condizione: da In uso a In prestito Prima scadenza: da (vuoto) a 01/05/2027 Soggetto a taratura: da sì a no",
                "Registrazione di una taratura Taratura (numero interno 9) Esito: In tolleranza Decisione: Non idoneo Numero: 12 ", "Cambio delle regole Impostazioni regole Mail accese: da no a sì ", "Gruppo tolto da un ruolo Ruolo Operatore Ruolo: da Operatore a eliminato Gruppo: da TI-Vecchi a eliminato",
                "SomethingNew Unknown 1 ", "Impostazioni posta Password: cambiata", "Impostazioni documenti Sezione: documenti Intestazione: Prova ", "Impostazioni posta Sezione: posta Password: impostata", "Matricola: da (vuoto) a 2026-01-05 Note: da (vuoto) a (vuoto)",
            ],
            expected => Assert.Contains(expected, text, StringComparison.Ordinal));
        Assert.DoesNotContain("In scadenza da", text, StringComparison.Ordinal); // It has not changed.
        Assert.DoesNotContain("tolta", text, StringComparison.Ordinal); // A password that has never been there is not taken away.
        Assert.Contains("<option value=\"Foo\" selected", (await site.GetAsync("amministratore", "/admin/audit?entity=Foo")).RawBody, StringComparison.Ordinal);
        // The stored data are always there too, and never as markup.
        Assert.All(["ManageInstruments", "not json", "r5"], stored => Assert.Contains(stored, page.Body, StringComparison.Ordinal));
        Assert.DoesNotContain("<b>", page.RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-061")]
    public async Task Every_field_that_can_be_in_the_audit_log_has_a_name_in_italian()
    {
        await using var site = await Site.StartAsync();
        await using var db = site.Database.NewContext();
        // Written by the program for itself, never in the log.
        string[] own = ["AuditEntry", "OutboxMail", "ReminderSent", "DataProtectionKey", "JobRun", "CalibrationNumber"];
        var stored = db.Model.GetEntityTypes().Where(t => !own.Contains(t.ClrType.Name))
            .SelectMany(t => t.GetProperties().Where(p => !p.IsConcurrencyToken).Select(p => (Entity: t.ClrType.Name, Field: p.Name))).ToList();
        var inside = ((Type[])[typeof(Application.Mail.Rules), typeof(Application.Mail.MailServer), typeof(Application.Export.DocumentTexts)])
            .SelectMany(t => t.GetProperties().Select(p => (Entity: t.Name, Field: p.Name)));
        Assert.All(stored.Concat(inside), f => Assert.True(Web.AuditText.Knows(f.Entity, f.Field), $"{f.Entity}.{f.Field}"));
        Assert.All(stored.Select(f => f.Entity).Distinct(), entity => Assert.Contains(entity, Web.AuditText.Objects.Select(o => o.Name)));
        Assert.All(Enum.GetValues<Operation>().Where(o => !o.ToString().StartsWith("View", StringComparison.Ordinal)), o => Assert.NotEqual(o.ToString(), Web.AuditText.OperationName(o.ToString())));
    }

    [Fact]
    [Trait("Req", "FR-064")]
    [Trait("Req", "FR-063")]
    [Trait("Req", "SEC-15")]
    public async Task Without_the_database_administrators_still_reach_overview_and_connection()
    {
        await using var app = RunningApp.Build("Server=127.0.0.1,1;Database=x;Integrated Security=true;Connect Timeout=1");
        await app.StartAsync(Token);
        await using var site = new Site(null, app, []);

        var overview = await site.GetAsync("amministratore", "/admin");
        Assert.Equal(HttpStatusCode.OK, overview.Status);
        Assert.Contains("Non risponde.", overview.Body, StringComparison.Ordinal);
        // The form must be usable too: its token cannot depend on the database (DEC-002).
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("amministratore", "/admin/connessione")).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync("amministratore", "/admin/connessione?handler=Test", [("Server", "x.example.invalid"), ("Database", "Y")])).Status);
        // Nobody else gets in on trust.
        var reader = await site.GetAsync("lettore", "/admin");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, reader.Status);
        Assert.Contains("Servizio non disponibile", reader.Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-061")]
    [Trait("Req", "SEC-05")]
    public async Task The_audit_log_can_be_filtered_and_read_page_by_page()
    {
        await using var site = await Site.StartAsync(
            """
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, After, RequestId)
            SELECT value, DATEADD(minute, value, '2027-03-14T21:30:00'), 'S-1', CASE WHEN value % 2 = 0 THEN N'SIM\anna' ELSE N'SIM\bruno' END,
                'ManageInstruments', CASE WHEN value % 10 = 0 THEN 'Department' ELSE 'Instrument' END, CAST(value AS nvarchar(10)), N'{"Name":"<script>"}', N'r'
            FROM GENERATE_SERIES_120;
            """.Replace("GENERATE_SERIES_120", "(SELECT TOP 120 ROW_NUMBER() OVER (ORDER BY object_id) AS value FROM sys.all_objects) n", StringComparison.Ordinal));

        var first = await site.GetAsync("amministratore", "/admin/audit");
        Assert.Contains("120 modifiche, pagina 1 di 3", first.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", first.RawBody, StringComparison.Ordinal);
        Assert.Contains("pagina 3 di 3", (await site.GetAsync("amministratore", "/admin/audit?number=99")).Body, StringComparison.Ordinal);
        Assert.Contains("60 modifiche", (await site.GetAsync("amministratore", "/admin/audit?actor=anna")).Body, StringComparison.Ordinal);
        Assert.Contains("12 modifiche", (await site.GetAsync("amministratore", "/admin/audit?entity=Department")).Body, StringComparison.Ordinal);
        Assert.Contains("1 modifica, pagina", (await site.GetAsync("amministratore", "/admin/audit?entityId=7")).Body, StringComparison.Ordinal);
        // Midnight in Rome is 23:00 UTC in March: entries 1-89 belong to the 14th, the others to the 15th.
        Assert.Contains("89 modifiche", (await site.GetAsync("amministratore", "/admin/audit?to=2027-03-14")).Body, StringComparison.Ordinal);
        Assert.Contains("31 modifiche", (await site.GetAsync("amministratore", "/admin/audit?from=2027-03-15")).Body, StringComparison.Ordinal);
        Assert.Contains("Nessuna modifica trovata", (await site.GetAsync("amministratore", "/admin/audit?actor=%27%20OR%201%3D1%20--")).Body, StringComparison.Ordinal);
        Assert.Contains("successiva a quella finale", (await site.GetAsync("amministratore", "/admin/audit?from=2027-03-15&to=2027-03-14")).Body, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "FR-061")]
    [InlineData("from=0001-01-01")]
    [InlineData("to=9999-12-31")]
    public async Task Impossible_dates_are_explained_and_break_nothing(string query)
    {
        await using var site = await Site.StartAsync();
        var page = await site.GetAsync("amministratore", $"/admin/audit?{query}");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Controlla l'anno", page.Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    [Trait("Req", "SEC-16")]
    public async Task Tests_and_searches_are_limited_for_each_user()
    {
        await using var site = await Site.StartAsync();
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 25; i++)
        {
            statuses.Add((await site.GetAsync("amministratore", "/admin/ruoli?role=Reader&text=magaz")).Status);
        }

        Assert.Equal(20, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(5, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("amministratore", "/admin")).Status);
    }

    private static async Task<IReadOnlyList<ComponentHealth>> ExamineAsync(Site site)
    {
        await using var scope = site.App.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IOverview>().ExamineAsync(Token);
    }

    private static async Task AssertFaultAsync(Site site, string component, HealthLevel level)
    {
        var bad = Assert.Single(await ExamineAsync(site), c => c.Level == level && c.Name is not ("Certificato del sito" or "Eccezioni di sicurezza" or "Server di posta" or "Coda delle mail")); // Always to be configured here; MailHttpTests examines the last two.
        Assert.Equal(component, bad.Name);
    }
}

internal sealed record Reply(HttpStatusCode Status, string Body, string RawBody);

/// <summary>A running site with its own database, and a client that knows how to send a form.</summary>
internal sealed class Site(InventoryDatabase? database, WebApplication app, List<string> events) : IAsyncDisposable
{
    public InventoryDatabase Database => database ?? throw new InvalidOperationException("This site has no database.");

    public WebApplication App => app;

    /// <summary>Messages of the security category.</summary>
    public IReadOnlyList<string> Events => events;

    public static async Task<Site> StartAsync(string? prepare = null, TestData.SyntheticInventory? data = null, Action<IServiceCollection>? services = null)
    {
        var database = await InventoryDatabase.CreateAsync(data, CancellationToken.None);
        if (prepare is not null)
        {
            await ExecuteAsync(database, prepare);
        }

        var events = new List<string>();
        var app = DevHost.Build(
            ["--environment", "Development", "--ConnectionStrings:Inventory", database.ConnectionString],
            b =>
            {
                b.WebHost.UseTestServer();
                b.Logging.ClearProviders().AddProvider(new SecurityLogProvider(events));
                services?.Invoke(b.Services);
            });
        await app.StartAsync();
        return new Site(database, app, events);
    }

    /// <summary>Changes the data behind the site while it runs.</summary>
    public Task ExecuteAsync(string statement) => ExecuteAsync(database!, statement);

    private static async Task ExecuteAsync(InventoryDatabase database, string statement)
    {
        await using var db = database.NewContext();
        await db.Database.ExecuteSqlRawAsync(statement.Replace("{", "{{", StringComparison.Ordinal).Replace("}", "}}", StringComparison.Ordinal));
    }

    public async Task<Reply> GetAsync(string? user, string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        return await SendAsync(request, user);
    }

    public Task<Reply> PostAsync(string user, string path, params (string Name, string Value)[] fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (name, value) in fields)
        {
            form.Add(new StringContent(value), name);
        }

        return SendFormAsync(user, path, form);
    }

    /// <summary>Adds the antiforgery token and sends the form, which is disposed here.</summary>
    public async Task<Reply> SendFormAsync(string user, string path, MultipartFormDataContent form)
    {
        var (cookie, token) = await Forgery.IssueAsync(app.Services, user);
        form.Add(new StringContent(token), "__RequestVerificationToken");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = form };
        request.Headers.Add("Cookie", cookie);
        return await SendAsync(request, user);
    }

    public async ValueTask DisposeAsync()
    {
        await app.DisposeAsync();
        if (database is not null)
        {
            await database.DisposeAsync();
        }
    }

    private async Task<Reply> SendAsync(HttpRequestMessage request, string? user)
    {
        if (user is not null)
        {
            request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
        }

        using var response = await app.GetTestClient().SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        return new Reply(response.StatusCode, WebUtility.HtmlDecode(body), body);
    }

    private sealed class SecurityLogProvider(List<string> events) : ILoggerProvider, ILogger
    {
        private string _category = "";

        public ILogger CreateLogger(string categoryName) => new SecurityLogProvider(events) { _category = categoryName };

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => _category == SecurityEvents.Category;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (IsEnabled(logLevel))
            {
                lock (events)
                {
                    events.Add(formatter(state, exception));
                }
            }
        }

        public void Dispose()
        {
        }
    }
}
