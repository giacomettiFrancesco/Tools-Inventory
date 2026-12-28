using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application.Administration;
using ToolsInventory.DevAuth;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>Pages that say where one is, what is in force and what to do next.</summary>
public class PanelHttpTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [Trait("Req", "FR-061")]
    [Trait("Req", "FR-066")]
    [Trait("Req", "FR-067")]
    [InlineData("/admin/ruoli", "RoleMapping", "3", "")]
    [InlineData("/admin/regole", "Setting", "rules", "&entityId=rules")]
    [InlineData("/admin/posta", "Setting", "mail", "&entityId=mail")]
    [InlineData("/admin/documenti", "Setting", "documents", "&entityId=documents")]
    [InlineData("/admin/connessione", "Setting", "connection", "&entityId=connection")]
    [InlineData("/admin/manutenzione", "Installation", "1", "&entityId=1")]
    public async Task Every_section_says_who_has_changed_it_last(string page, string entity, string id, string only)
    {
        await using var site = await Site.StartAsync();
        Assert.DoesNotContain("Ultima modifica:", (await site.GetAsync("amministratore", page)).Body, StringComparison.Ordinal);

        // The instant before last, the last one, and a later change of something else.
        await site.ExecuteAsync(
            $"""
            INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, RequestId) VALUES
                (1, '2027-03-13 10:00', 'S-1', N'SIM\primo', 'Administer', '{entity}', N'{id}', N'r1'),
                (2, '2027-03-14 10:00', 'S-1', N'SIM\secondo', 'Administer', '{entity}', N'{id}', N'r2'),
                (3, '2027-03-15 10:00', 'S-1', N'SIM\altro', 'Administer', 'Department', N'{id}', N'r3'),
                (4, '2027-03-15 10:00', 'S-1', N'SIM\altro', 'Administer', 'Setting', N'something', N'r4');
            """);
        var body = (await site.GetAsync("amministratore", page)).Body;
        Assert.Contains(@"Ultima modifica: 14/03/2027 11:00, SIM\secondo.", body, StringComparison.Ordinal);
        Assert.Contains($"href=\"/admin/audit?entity={entity}{only}\">Vedi tutte", body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-064")]
    public async Task Without_the_database_its_page_still_opens()
    {
        await using var broken = RunningApp.Build("Server=127.0.0.1,1;Database=x;Integrated Security=true;Connect Timeout=1");
        await broken.StartAsync(Token);
        await using var scope = broken.Services.CreateAsyncScope();
        // Straight to the log: it stops answering between one reading and the next.
        Assert.Null(await scope.ServiceProvider.GetRequiredService<IAuditReader>().LastChangeAsync("Setting", ["connection"], Token));
    }

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task The_overview_says_what_to_do_and_where()
    {
        await using var site = await Site.StartAsync();
        site.App.Services.GetRequiredService<SimulatedDirectory>().IsDown = true;
        var page = await site.GetAsync("amministratore", "/admin");
        Assert.All(
            [
                "componenti non funzionano", "Avvisa chi gestisce il dominio.", // Jobs never run and directory down.
                "Chiedi a chi gestisce la posta nome e porta del server", "href=\"/admin/posta\">Server di posta</a>", "href=\"/admin/regole\">Invio delle mail</a>",
            ],
            text => Assert.Contains(text, page.Body, StringComparison.Ordinal));

        await using var scope = site.App.Services.CreateAsyncScope();
        foreach (var item in await scope.ServiceProvider.GetRequiredService<IOverview>().ExamineAsync(Token))
        {
            Assert.True((item.Level == HealthLevel.Good) == (item.Advice is null), $"{item}");
            Assert.True(item.Page is null || (await site.GetAsync("amministratore", item.Page)).Status == HttpStatusCode.OK, $"{item}");
        }
    }

    [Fact]
    [Trait("Req", "FR-063")]
    [Trait("Req", "SEC-10")]
    public async Task A_warning_that_is_a_choice_can_be_accepted_and_reported_again()
    {
        const string Component = "Eccezioni di sicurezza", Detail = "Attive: ambiente di prova, con account locali o simulati.";
        await using var site = await Site.StartAsync();
        Assert.Equal((HealthLevel.Warning, true), await StateAsync(Component));

        Assert.Equal(HttpStatusCode.Redirect, (await AcceptAsync(Component, Detail)).Status);
        Assert.Equal((HealthLevel.Good, false), await StateAsync(Component));
        var page = (await site.GetAsync("amministratore", "/admin")).Body;
        Assert.All(["Accettata", @"Accettata da SIM\amministratore il ", Detail], text => Assert.Contains(text, page, StringComparison.Ordinal)); // It hides nothing.
        Assert.Contains(site.Events, e => e.Contains("Accepted warning", StringComparison.Ordinal) && e.Contains(Component, StringComparison.Ordinal));
        var log = (await site.GetAsync("amministratore", "/admin/audit")).Body;
        Assert.All(["Attenzioni accettate nella Panoramica", $"{Component}: {Detail}"], text => Assert.Contains(text, log, StringComparison.Ordinal));

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin?handler=Withdraw", ("component", Component))).Status);
        Assert.Equal((HealthLevel.Warning, true), await StateAsync(Component));

        // What was accepted is what was written then: with another exception the warning is there again.
        await site.ExecuteAsync("""UPDATE app.Setting SET Value = N'{"Warnings":[{"Component":"Eccezioni di sicurezza","Detail":"Attive: certificato di SQL Server non verificato.","By":"x","At":"2026-01-01T00:00:00Z"}]}' WHERE Section = N'warnings';""");
        Assert.Equal((HealthLevel.Warning, true), await StateAsync(Component));

        async Task<(HealthLevel, bool)> StateAsync(string name)
        {
            await using var scope = site.App.Services.CreateAsyncScope();
            var row = (await scope.ServiceProvider.GetRequiredService<IOverview>().ExamineAsync(Token)).Single(c => c.Name == name);
            return (row.Level, row.CanBeAccepted);
        }

        Task<Reply> AcceptAsync(string component, string detail) => site.PostAsync("amministratore", "/admin?handler=Accept", ("component", component), ("detail", detail));
    }

    [Theory]
    [Trait("Req", "FR-063")]
    [Trait("Req", "SEC-02")]
    [InlineData("amministratore", "Processi pianificati", "Nessuna esecuzione completata.")] // An error.
    [InlineData("amministratore", "Server attivo", null)] // A warning, for the maintenance, that ends by itself.
    [InlineData("amministratore", "Eccezioni di sicurezza", "Attive: altro.")] // Not what the page says now.
    [InlineData("amministratore", "Inventato", "x")]
    [InlineData("gestore", "Eccezioni di sicurezza", "Attive: ambiente di prova, con account locali o simulati.")]
    public async Task Nothing_else_can_be_accepted(string user, string component, string? detail)
    {
        await using var site = await Site.StartAsync(detail is null ? "UPDATE ops.Installation SET MaintenanceOn = 1;" : "SELECT 1;");
        var reply = await site.PostAsync(user, "/admin?handler=Accept", ("component", component), ("detail", detail ?? $"{Environment.MachineName}, in manutenzione."));
        if (user == "amministratore")
        {
            Assert.Contains("non si può accettare", reply.Body, StringComparison.Ordinal);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        }

        await using var db = site.Database.NewContext();
        Assert.False(await db.Settings.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-063")]
    public async Task Who_does_without_the_mail_is_not_asked_for_it_again()
    {
        await using var site = await Site.StartAsync();
        string[] asked = ["Server di posta", "Indirizzi per riepilogo e avvisi", "Invio delle mail"];
        Assert.Equal(asked, (await MissingAsync()).Intersect(asked));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin?handler=Accept", ("component", "Server di posta"), ("detail", "Non configurato."))).Status);
        Assert.Equal(asked[1..], (await MissingAsync()).Intersect(asked));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin?handler=Accept", ("component", "Coda delle mail"), ("detail", "Le mail sono spente."))).Status);
        Assert.Empty((await MissingAsync()).Intersect(asked));

        async Task<IEnumerable<string>> MissingAsync()
        {
            await using var scope = site.App.Services.CreateAsyncScope();
            return (await scope.ServiceProvider.GetRequiredService<IOverview>().ListMissingAsync(Token)).Select(m => m.Name);
        }
    }

    [Fact]
    [Trait("Req", "FR-067")]
    public async Task During_maintenance_the_panel_shows_what_the_users_read()
    {
        await using var site = await Site.StartAsync();
        Assert.Contains("Chi sta compilando una pagina non riesce a salvarla", (await site.GetAsync("amministratore", "/admin/manutenzione")).Body, StringComparison.Ordinal);
        await site.PostAsync("amministratore", "/admin/manutenzione", ("on", "true"), ("Message", "Torniamo alle 14"));
        Assert.Contains("Gli utenti leggono: \"Torniamo alle 14\"", (await site.GetAsync("amministratore", "/admin/manutenzione")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-034")]
    public async Task A_mail_test_that_cannot_start_says_why()
    {
        await using var site = await Site.StartAsync();
        Assert.Contains("Prima compila e salva il server di posta", (await site.GetAsync("amministratore", "/admin/posta")).Body, StringComparison.Ordinal);
        await site.ExecuteAsync("INSERT INTO app.Setting (Section, Value, ChangedBy, ChangedAt) VALUES (N'mail', N'{\"Server\":\"posta.example.invalid\"}', N'x', SYSUTCDATETIME());");
        Assert.DoesNotContain("Prima compila e salva", (await site.GetAsync("amministratore", "/admin/posta")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-069")]
    public async Task Who_has_not_chosen_a_theme_reads_which_one_is_in_force()
    {
        await using var site = await Site.StartAsync(
            "INSERT INTO app.Appearance (Id, AuthorSid, PublishedBy, PublishedAt, AppName, PrimaryColor, AccentColor, HeaderColor, Font, DefaultTheme) VALUES (1, 'S-1', N'x', SYSUTCDATETIME(), N'Prova', '#005A9C', '#005A9C', '#005A9C', 1, 3);");
        Assert.Contains("vale il tema deciso per tutti, <strong>scuro</strong>", (await site.GetAsync("lettore", "/preferenze")).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("lettore", "/preferenze", ("theme", "Light"))).Status);
        Assert.DoesNotContain("deciso per tutti", (await site.GetAsync("lettore", "/preferenze")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-004")]
    public async Task Only_one_row_of_a_list_is_open_and_a_refusal_does_not_lose_what_was_typed()
    {
        await using var site = await Site.StartAsync("INSERT INTO app.InstrumentType (Id, Name, IsActive, DefaultIntervalMonths) VALUES (1, N'Calibro', 1, 12), (2, N'Livella', 1, NULL);");
        const string Page = "/elenchi/tipi";
        var closed = await site.GetAsync("gestore", Page);
        Assert.DoesNotContain("value=\"Calibro\"", closed.RawBody, StringComparison.Ordinal);
        Assert.Contains("/elenchi/tipi?modifica=2\"", closed.RawBody, StringComparison.Ordinal);

        var open = await site.GetAsync("gestore", Page + "?modifica=2");
        Assert.Contains("value=\"Livella\"", open.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("value=\"Calibro\"", open.RawBody, StringComparison.Ordinal);
        Assert.DoesNotContain("?modifica=", open.RawBody, StringComparison.Ordinal); // No other row can be opened, or this one would be lost.

        var refused = await site.PostAsync("gestore", Page, ("id", "2"), ("name", "calibro"), ("interval", "7"));
        Assert.Contains("Esiste già una voce", refused.Body, StringComparison.Ordinal);
        Assert.All(["value=\"calibro\"", "value=\"7\""], typed => Assert.Contains(typed, refused.RawBody, StringComparison.Ordinal));
        Assert.DoesNotMatch("name=\"active\" value=\"true\"[^>]*checked", refused.RawBody);
    }

    [Fact]
    [Trait("Req", "FR-012")]
    public async Task Who_has_left_the_company_is_first_among_those_to_be_reassigned()
    {
        await using var site = await Site.StartAsync(data: SyntheticInventory.Create(instruments: 9, calibrations: 9));
        await site.Database.AddResponsibleAsync(3, Token);
        await site.ExecuteAsync("UPDATE app.Person SET AccountState = 2 WHERE Id = 3;");
        var body = (await site.GetAsync("gestore", "/riassegna")).Body;
        Assert.True(body.IndexOf("Persona 003", StringComparison.Ordinal) < body.IndexOf("Persona 001", StringComparison.Ordinal));
        Assert.Matches("<li aria-current=\"step\">Da chi", body);
        Assert.Matches("<li aria-current=\"step\">A chi", (await site.GetAsync("gestore", "/riassegna?da=3")).Body);
    }

    [Fact]
    [Trait("Req", "FR-043")]
    public async Task The_file_of_a_template_is_one_click_away()
    {
        await using var site = await Site.StartAsync(data: SyntheticInventory.Create(instruments: 9, calibrations: 9));
        Assert.DoesNotContain("Modelli salvati", (await site.GetAsync("lettore", "/export")).Body, StringComparison.Ordinal);
        for (var i = 1; i <= 6; i++)
        {
            await site.PostAsync("lettore", "/export", ("titolo", $"Titolo {i}"), ("f0", "code"), ("o0", "Is"), ("v0", $"STR-0000{i}"), ("azione", "salva"), ("modello", $"Modello {i}"));
        }

        var export = (await site.GetAsync("lettore", "/export")).Body;
        Assert.Contains("Modello 5", export, StringComparison.Ordinal);
        Assert.DoesNotContain("Modello 6", export, StringComparison.Ordinal);
        Assert.Contains("Vedi tutti i 6 modelli", export, StringComparison.Ordinal);

        // What the button sends is the whole template.
        var row = (await site.GetAsync("lettore", "/export/modelli")).RawBody;
        row = row[row.IndexOf("Modello 6", StringComparison.Ordinal)..];
        var form = row[row.IndexOf("<form", StringComparison.Ordinal)..row.IndexOf("</form>", StringComparison.Ordinal)];
        Assert.Contains("action=\"/export/genera\"", form, StringComparison.Ordinal);
        Assert.Contains("__RequestVerificationToken", form, StringComparison.Ordinal);
        Assert.All(["value=\"Titolo 6\"", "name=\"v0\" value=\"STR-00006\"", "value=\"Xlsx\"", "value=\"Pdf\""], part => Assert.Contains(part, form, StringComparison.Ordinal));
    }

    [Fact]
    [Trait("Req", "FR-044")]
    public async Task The_values_of_a_condition_are_boxes_with_the_chosen_ones_first()
    {
        await using var site = await Site.StartAsync(data: SyntheticInventory.Create(instruments: 9, calibrations: 9));
        var page = (await site.GetAsync("lettore", "/export?f0=department&o0=AnyOf&v0=9&v0=999")).RawBody;
        Assert.DoesNotContain("multiple", page, StringComparison.Ordinal);
        var values = System.Text.RegularExpressions.Regex.Matches(page, "name=\"v0\" value=\"([0-9]+)\"( checked)?").Select(m => (m.Groups[1].Value, m.Groups[2].Success)).ToList();
        Assert.Equal([("999", true), ("9", true), ("1", false)], values.Take(3));
        Assert.Equal(13, values.Count);
    }
}
