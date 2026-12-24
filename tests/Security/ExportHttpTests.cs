using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using DocumentFormat.OpenXml.Validation;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.DevAuth;
using ToolsInventory.Infrastructure;
using Xunit;

namespace ToolsInventory.Tests.Security;

/// <summary>The files as a browser receives them, and who may ask for them.</summary>
public class ExportHttpTests
{
    private const string Generate = "/export/genera";
    private static readonly DateOnly Today = new RomeClock(TimeProvider.System).Today;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-041")]
    public async Task A_title_with_what_is_not_a_character_does_not_prevent_the_export()
    {
        await using var site = await StartAsync();
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync("lettore", "/export/genera", ("formato", "Csv"), ("titolo", "Pr\uFFFFova \uFFFE"))).Status);
    }

    [Fact]
    [Trait("Req", "FR-041")]
    [Trait("Req", "FR-044")]
    [Trait("Req", "SEC-08")]
    public async Task An_excel_file_has_filters_types_history_and_no_formula()
    {
        await using var site = await StartAsync();
        var file = await DownloadAsync(
            site, "lettore", Generate, ("titolo", "Città & <prova>"), ("f0", "department"), ("o0", "AnyOf"), ("v0", "1"), ("contenuto", "InstrumentsAndHistory"), ("formato", "Xlsx"),
            ("col", "code"), ("col", "dueDate"), ("col", "interval"), ("col", "status"), ("col", "notes"));
        Assert.Equal("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", file.Type);
        Assert.Matches("^Citta-prova_[0-9]{4}-[0-9]{2}-[0-9]{2}_[0-9]{4}\\.xlsx$", file.Name);

        using var package = SpreadsheetDocument.Open(new MemoryStream(file.Content), false);
        Assert.Empty(new OpenXmlValidator(FileFormatVersions.Office2019).Validate(package, Token).Select(e => $"{e.Path?.XPath}: {e.Description}"));
        var sheets = package.WorkbookPart!.Workbook!.Descendants<Sheet>().ToList();
        Assert.Equal(["Strumenti", "Storico tarature"], sheets.Select(s => s.Name!.Value));
        var rows = Rows(package, sheets[0]);
        var text = string.Join('\n', rows.Select(r => string.Join('|', r)));
        Assert.Contains("Filtri: Reparto: Collaudo", text, StringComparison.Ordinal);
        Assert.Contains("da SIM\\lettore", text, StringComparison.Ordinal);
        Assert.Contains("Strumenti: 2. Tarature: 2", text, StringComparison.Ordinal);
        Assert.Equal(["Codice", "Prossima scadenza", "Intervallo (mesi)", "Stato", "Note"], rows[^3]);
        Assert.Equal(["CAL-1", Serial(Today.AddMonths(12)), "12", "Valido", "=1+1"], rows[^2]);
        Assert.Equal(["CAL-2", "", "12", "Da tarare", ""], rows[^1]);
        Assert.Equal(0, package.WorkbookPart.WorksheetParts.Sum(p => p.Worksheet!.Descendants<CellFormula>().Count()));
        var history = Rows(package, sheets[1]);
        Assert.Contains(history, r => r.Contains("Certificato 1.pdf; Rapporto 1.pdf")); // Every document, in order.
        Assert.Contains("Registrata per errore", string.Join('|', history.SelectMany(r => r)), StringComparison.Ordinal);

        static string Serial(DateOnly date) => date.ToDateTime(default).ToOADate().ToString(CultureInfo.InvariantCulture);
    }

    [Fact]
    [Trait("Req", "FR-041")]
    [Trait("Req", "SEC-08")]
    public async Task A_csv_opens_in_excel_and_neutralises_formulas()
    {
        await using var site = await StartAsync();
        var file = await DownloadAsync(site, "lettore", Generate, ("titolo", "=Titolo"), ("formato", "Csv"), ("col", "code"), ("col", "notes"), ("col", "dueDate"), ("ordine", "Code"), ("inverso", "true"));
        Assert.Equal((byte[])[0xEF, 0xBB, 0xBF], file.Content.Take(3));
        var lines = Encoding.UTF8.GetString(file.Content)[1..].Split("\r\n");
        Assert.Equal("'=Titolo", lines[0]);
        Assert.Contains("Filtri: nessuno", lines);
        var table = lines.SkipWhile(l => l.Length > 0).Skip(1).ToList();
        Assert.Equal("Codice;Note;Prossima scadenza", table[0]);
        Assert.Equal("CAL-3;\"riga con \"\"virgolette\"\"; e punto\";", table[1]);
        Assert.Equal($"CAL-1;'=1+1;{Today.AddMonths(12):dd/MM/yyyy}", table[3]);
        Assert.Contains(
            "Un file CSV contiene una sola tabella", (await site.PostAsync("lettore", Generate, ("formato", "Csv"), ("contenuto", "InstrumentsAndHistory"))).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-041")]
    public async Task Every_page_exports_what_it_shows()
    {
        await using var site = await StartAsync();
        foreach (var (page, title, codes, preset) in ((string, string, string[], string)[])
        [
            ("/strumenti?reparto=1&ordine=Code&inverso=true", "Elenco strumenti", ["CAL-2", "CAL-1"], ""),
            ("/strumenti?testo=CAL-3", "Strumenti per responsabile", ["CAL-3"], "responsabili"),
            ("/strumenti?reparto=1", "Storico tarature", ["CAL-1", "CAL-1"], "storico"),
            ($"/scadenziario?mese={Today.AddMonths(12):yyyy-MM}", "Scadenziario: scadenze di", ["CAL-1"], ""),
        ])
        {
            var html = await site.GetAsync("lettore", page);
            var form = html.RawBody[html.RawBody.IndexOf("action=\"/export/genera\"", StringComparison.Ordinal)..];
            var fields = System.Text.RegularExpressions.Regex.Matches(form[..form.IndexOf("</form>", StringComparison.Ordinal)], "<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]*)\"")
                .Select(m => (m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value))).Where(f => f.Item1 != "__RequestVerificationToken").ToList();
            var file = await DownloadAsync(site, "lettore", Generate, [.. fields, ("formato", "Csv"), ("documento", preset)]);
            var lines = Encoding.UTF8.GetString(file.Content)[1..].Split("\r\n");
            Assert.StartsWith(title, lines[0], StringComparison.Ordinal);
            var table = lines.SkipWhile(l => l.Length > 0).Skip(2).Where(l => l.Length > 0).ToList();
            Assert.Equal(codes, table.Select(l => l.Split(';').First(c => c.StartsWith("CAL-", StringComparison.Ordinal))));
        }
    }

    [Fact]
    [Trait("Req", "FR-042")]
    [Trait("Req", "FR-040")]
    public async Task The_card_is_a_pdf_with_the_look_of_the_moment()
    {
        await using var site = await StartAsync();
        var before = await DownloadAsync(site, "lettore", "/strumenti/1/pdf");
        Assert.StartsWith("%PDF-", Encoding.Latin1.GetString(before.Content), StringComparison.Ordinal);
        Assert.Matches("^Scheda-CAL-1_.*\\.pdf$", before.Name);
        Assert.DoesNotContain("/Subtype /Image", Encoding.Latin1.GetString(before.Content), StringComparison.Ordinal);

        await using var db = site.Database.NewContext();
        var logo = await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "logo-placeholder.png"), Token);
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO app.AppearanceImage (Id, Format, Width, Height, Content) VALUES (1, 0, 200, 50, {logo});
            INSERT INTO app.Appearance (Id, AuthorSid, PublishedBy, PublishedAt, AppName, PrimaryColor, AccentColor, HeaderColor, Font, DefaultTheme, LogoId)
            VALUES (1, '', N'x', SYSUTCDATETIME(), N'Officina', '#7A1FA2', '#6B7F93', '#FFFFFF', 3, 1, 1);
            """, Token);
        var after = Encoding.Latin1.GetString((await DownloadAsync(site, "lettore", "/strumenti/1/pdf")).Content);
        Assert.Contains("/Subtype /Image", after, StringComparison.Ordinal);
        Assert.Contains("IBMPlexSans", after, StringComparison.Ordinal);
        Assert.Contains("(Officina)", after, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, (await site.PostAsync("lettore", "/strumenti/999/pdf")).Status);
    }

    [Fact]
    [Trait("Req", "FR-044")]
    public async Task Every_export_is_written_in_the_audit_without_its_content()
    {
        await using var site = await StartAsync();
        await DownloadAsync(site, "operatore", Generate, ("titolo", "Prova"), ("f0", "notes"), ("o0", "NotEmpty"), ("formato", "Xlsx"), ("col", "code"), ("righe", "1,3"));
        await DownloadAsync(site, "operatore", "/strumenti/1/pdf");
        await site.PostAsync("operatore", Generate, ("f0", "code"), ("o0", "Is"), ("v0", "inesistente"), ("formato", "Xlsx")); // Nothing found, nothing recorded.

        await using var db = site.Database.NewContext();
        var entries = await db.AuditEntries.OrderBy(e => e.Id).ToListAsync(Token);
        Assert.Equal([("Export", "list"), ("Export", "1")], entries.Select(e => (e.Entity, e.EntityId)));
        Assert.All(entries, e => Assert.Equal(("SIM\\operatore", "Export"), (e.ActorName, e.Operation)));
        var after = JsonDocument.Parse(entries[0].After!).RootElement;
        Assert.Equal(("Prova", "Xlsx", 2), (after.GetProperty("Title").GetString(), after.GetProperty("Format").GetString(), after.GetProperty("Rows").GetInt32()));
        Assert.Contains("Note: campo compilato", after.GetProperty("Filters").GetString(), StringComparison.Ordinal);
        Assert.DoesNotContain("1+1", entries[0].After, StringComparison.Ordinal);
    }

    [Theory]
    [Trait("Req", "SEC-05")]
    [InlineData("f0", "Instrument.Code; DROP TABLE x", "", "")]
    [InlineData("f0", "code", "o0", "NextDays")]
    [InlineData("f0", "code", "o0", "1")]
    [InlineData("f0", "status", "v0", "Sconosciuto")]
    [InlineData("f0", "status", "v0", "7")]
    [InlineData("f0", "type", "v0", "0")]
    [InlineData("col", "sid", "", "")]
    [InlineData("col", "search", "", "")]
    [InlineData("ordine", "Urgency", "", "")]
    [InlineData("contenuto", "Tutto", "", "")]
    [InlineData("documento", "altro", "", "")]
    [InlineData("formato", "Exe", "", "")]
    [InlineData("righe", "1,x", "", "")]
    public async Task What_no_page_can_have_sent_is_refused(string name, string value, string other, string otherValue)
    {
        await using var site = await StartAsync();
        var fields = new List<(string, string)> { (name, value) };
        if (other.Length > 0)
        {
            fields.Add((other, otherValue));
        }

        if (name != "formato")
        {
            fields.Add(("formato", "Csv"));
        }

        Assert.Equal(HttpStatusCode.BadRequest, (await site.PostAsync("lettore", Generate, [.. fields])).Status);
        await using var db = site.Database.NewContext();
        Assert.False(await db.AuditEntries.AnyAsync(Token));
    }

    [Theory]
    [Trait("Req", "FR-044")]
    [InlineData("dueDate", "Before", "v0", "domani")]
    [InlineData("dueDate", "Before", "v0", "20266-01-01")]
    [InlineData("dueDate", "NextDays", "n0", "-3")]
    [InlineData("dueDate", "NextDays", "n0", "40000")]
    [InlineData("interval", "Is", "v0", "1.5")]
    [InlineData("interval", "Is", "v0", "99999999999")]
    [InlineData("code", "Contains", "v0", "   ")]
    [InlineData("type", "AnyOf", "v0", "")]
    public async Task A_value_typed_wrong_is_explained_and_never_ignored(string field, string chosen, string name, string value)
    {
        await using var site = await StartAsync();
        (string, string)[] fields = [("f0", field), ("o0", chosen), (name, value)];
        var page = await site.GetAsync("lettore", $"/export?f0={field}&o0={chosen}&{name}={Uri.EscapeDataString(value)}");
        // Nothing at all is not a mistake yet, but the page says that it does not count. It is one after a try.
        Assert.Contains(value.Length == 0 ? "Non conta ancora: spunta almeno una voce." : "Da completare o correggere", page.Body, StringComparison.Ordinal);
        Assert.Contains("Da completare o correggere", (await site.GetAsync("lettore", $"/export?f0={field}&o0={chosen}&{name}={Uri.EscapeDataString(value)}&provato=true")).Body, StringComparison.Ordinal);
        Assert.Contains("C'è una condizione da completare", (await site.PostAsync("lettore", Generate, [.. fields, ("formato", "Csv")])).Body, StringComparison.Ordinal);
        await site.PostAsync("lettore", "/export", [.. fields, ("azione", "salva"), ("modello", "x")]);
        await using var db = site.Database.NewContext();
        Assert.False(await db.ExportTemplates.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-043")]
    public async Task Own_templates_come_first_and_a_shared_one_with_the_same_name_can_be_told_apart()
    {
        await using var site = await StartAsync();
        foreach (var name in (string[])["A1", "A2", "A3", "A4", "A5", "Mensile"])
        {
            Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/export", ("azione", "salva"), ("modello", name), ("condiviso", "true"))).Status);
        }

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("lettore", "/export", ("azione", "salva"), ("modello", "Mensile"))).Status);
        var page = (await site.GetAsync("lettore", "/export?salvato=true")).Body;
        Assert.Matches("(?s)<ul class=\"list-group ti-form\">\\s*<li[^>]*>\\s*<span class=\"me-auto\"><a[^>]*>Mensile</a></span>.*>A1</a> <small[^>]*>condiviso</small>", page);
        Assert.Contains("aria-label=\"Scarica \"Mensile\" in Excel\"", page, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Scarica \"A1\" condiviso in PDF\"", page, StringComparison.Ordinal);
        // True also for a sixth template of the same person, that is not among the five.
        Assert.Contains("Modello salvato. Lo trovi nella pagina <a href=\"/export/modelli\">Modelli</a>.", page, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"Scarica \"Mensile\" condiviso in Excel\"", (await site.GetAsync("lettore", "/export/modelli")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-044")]
    public async Task The_history_alone_does_not_count_the_columns_of_the_instruments()
    {
        await using var site = await StartAsync();
        var history = (await site.GetAsync("lettore", "/export?contenuto=History&col=code&col=notes")).Body;
        Assert.Matches("<span data-content=\"Instruments InstrumentsAndHistory\" hidden=\"hidden\">, 2 colonne</span><span data-content=\"History\">. Il file ha una riga per ogni taratura, con colonne fisse</span>", history);
        Assert.Matches("<ol [^>]*data-columns[^>]*hidden", history);
        Assert.Contains("<th scope=\"col\">Ultima taratura</th>", history, StringComparison.Ordinal);
        Assert.DoesNotContain("<th scope=\"col\">Note</th>", history, StringComparison.Ordinal);
        var instruments = (await site.GetAsync("lettore", "/export?col=code&col=notes")).Body;
        Assert.Contains("<span data-content=\"Instruments InstrumentsAndHistory\">, 2 colonne</span>", instruments, StringComparison.Ordinal);
        Assert.Contains("<th scope=\"col\">Note</th>", instruments, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-043")]
    public async Task A_template_too_long_for_an_address_is_not_saved()
    {
        await using var site = await StartAsync();
        var fields = Enumerable.Range(0, 10).SelectMany(i => new[] { ($"f{i}", "description"), ($"o{i}", "IsNot"), ($"v{i}", new string('à', 150)) }).ToList();
        var refused = await site.PostAsync("gestore", "/export", [.. fields, ("azione", "salva"), ("modello", "Lungo"), ("condiviso", "true")]);
        Assert.Contains("Le condizioni sono troppe", refused.Body, StringComparison.Ordinal);
        Assert.Contains("Nessun modello", (await site.GetAsync("lettore", "/export/modelli")).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-060")]
    public async Task Only_who_can_see_the_instruments_can_export_them()
    {
        await using var site = await StartAsync();
        foreach (var user in (string[])["amministratore", "esterno"])
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(user, "/export")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync(user, "/export/modelli")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, Generate, ("formato", "Csv"))).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync(user, "/strumenti/1/pdf")).Status);
        }

        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("lettore", "/export")).Status);
    }

    [Fact]
    [Trait("Req", "SEC-14")]
    public async Task Two_exports_together_for_each_user_and_twenty_a_minute()
    {
        await using var site = await StartAsync();
        await using var blocker = new SqlConnection(site.Database.ConnectionString);
        await blocker.OpenAsync(Token);
        await using (var hold = new SqlCommand("BEGIN TRANSACTION; ALTER TABLE app.Instrument ADD Waiting int NULL;", blocker))
        {
            await hold.ExecuteNonQueryAsync(Token);
        }

        // A change of schema stops readers too, which rows being written do not. The first two wait for it; the third one must not wait for them.
        var first = site.PostAsync("lettore", Generate, ("formato", "Csv"));
        var second = site.PostAsync("lettore", Generate, ("formato", "Csv"));
        await Task.Delay(1_000, Token);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await site.PostAsync("lettore", Generate, ("formato", "Csv"))).Status);
        await using (var release = new SqlCommand("ROLLBACK;", blocker))
        {
            await release.ExecuteNonQueryAsync(Token);
        }

        Assert.Equal(HttpStatusCode.OK, (await first).Status);
        Assert.Equal(HttpStatusCode.OK, (await second).Status);
        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 20; i++)
        {
            statuses.Add((await site.PostAsync("operatore", Generate, ("formato", "Csv"))).Status);
        }

        Assert.All(statuses, s => Assert.Equal(HttpStatusCode.OK, s));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await site.PostAsync("operatore", Generate, ("formato", "Csv"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("operatore", "/export")).Status);
    }

    [Fact]
    [Trait("Req", "NFR-04")]
    public async Task A_pdf_with_too_many_rows_is_refused_and_excel_is_offered()
    {
        await using var site = await StartAsync(
            """
            INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition)
            SELECT 10 + n, CONCAT(N'MAS-', n), N'Calibro', 1, 1, 1, 1, 12, 1 FROM (SELECT TOP 1998 ROW_NUMBER() OVER (ORDER BY a.object_id) AS n FROM sys.all_objects a CROSS JOIN sys.all_objects b) x;
            """);
        var refused = await site.PostAsync("lettore", Generate, ("formato", "Pdf"));
        Assert.Contains("al massimo 2.000 righe, qui sono 2.001", refused.Body, StringComparison.Ordinal);
        Assert.Contains("value=\"Xlsx\"", refused.RawBody, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, (await site.PostAsync("lettore", Generate, ("formato", "Pdf"), ("f0", "code"), ("o0", "IsNot"), ("v0", "CAL-1"))).Status);
        Assert.Equal("text/csv", (await DownloadAsync(site, "lettore", Generate, ("formato", "Csv"))).Type);
    }

    [Fact]
    [Trait("Req", "FR-043")]
    public async Task A_template_gives_back_the_same_layout_and_only_managers_share()
    {
        await using var site = await StartAsync();
        (string, string)[] layout =
        [
            ("titolo", "Scadenze vicine"), ("f0", "dueDate"), ("o0", "NextDays"), ("n0", "400"), ("f1", "status"), ("o1", "NoneOf"), ("v1", "Retired"), ("v1", "OutOfService"),
            ("col", "dueDate"), ("col", "code"), ("ordine", "DueDate"), ("inverso", "true"), ("orientamento", "verticale"), ("contenuto", "InstrumentsAndHistory"),
        ];
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("lettore", "/export", [.. layout, ("azione", "salva"), ("modello", "Mio")])).Status);
        var own = await site.GetAsync("lettore", "/export/modelli");
        var link = WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(own.RawBody, "href=\"(/export\\?[^\"]+)\"").Groups[1].Value);
        Assert.Equal(
            layout.Select(f => $"{f.Item1}={f.Item2}").Order(), Uri.UnescapeDataString(link.Split('?')[1]).Split('&').Order());
        Assert.Contains("CAL-1", (await site.GetAsync("lettore", link)).Body, StringComparison.Ordinal);

        // Nobody else sees it, and only a manager shares one.
        Assert.Contains("Nessun modello", (await site.GetAsync("gestore", "/export/modelli")).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync("lettore", "/export", [.. layout, ("azione", "salva"), ("modello", "Di tutti"), ("condiviso", "true")])).Status);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("gestore", "/export", [.. layout, ("azione", "salva"), ("modello", "Di tutti"), ("condiviso", "true")])).Status);
        Assert.Contains("Di tutti", (await site.GetAsync("lettore", "/export/modelli")).Body, StringComparison.Ordinal);

        await using var db = site.Database.NewContext();
        var templates = await db.ExportTemplates.OrderBy(t => t.IsShared).Select(t => t.Id).ToListAsync(Token);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync("lettore", "/export/modelli", ("id", $"{templates[1]}"))).Status);
        Assert.Contains("non esiste più", (await site.PostAsync("gestore", "/export/modelli", ("id", $"{templates[0]}"))).Body, StringComparison.Ordinal);
        // The same name again replaces the template instead of adding another one.
        await site.PostAsync("lettore", "/export", ("titolo", "Altro"), ("azione", "salva"), ("modello", "MIO"));
        Assert.Equal(2, await db.ExportTemplates.CountAsync(Token));
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("lettore", "/export/modelli", ("id", $"{templates[0]}"))).Status);
        Assert.Equal(1, await db.ExportTemplates.CountAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-040")]
    public async Task The_documents_have_their_own_texts()
    {
        await using var site = await StartAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", "/admin/documenti", ("version", ""), ("Header", "Modulo MQ-07"), ("Footer", "R&D & qualità"))).Status);
        var file = await DownloadAsync(site, "lettore", Generate, ("formato", "Xlsx"));
        using var package = SpreadsheetDocument.Open(new MemoryStream(file.Content), false);
        var sheet = package.WorkbookPart!.WorksheetParts.Single().Worksheet!;
        Assert.Contains(sheet.Descendants<Cell>(), c => c.InnerText == "Modulo MQ-07");
        Assert.Equal("&LR&&D && qualità&RPagina &P di &N", sheet.Descendants<OddFooter>().Single().Text);
        Assert.Contains("Una riga sola", (await site.PostAsync("amministratore", "/admin/documenti", ("version", ""), ("Header", "a\nb"))).Body, StringComparison.Ordinal);
    }

    private static List<string[]> Rows(SpreadsheetDocument package, Sheet sheet)
    {
        var part = (WorksheetPart)package.WorkbookPart!.GetPartById(sheet.Id!.Value!);
        return
        [
            .. part.Worksheet!.Descendants<Row>().Select(r =>
            {
                // Empty cells are not written: put them back in their place.
                var cells = r.Elements<Cell>().ToDictionary(c => c.CellReference!.Value![0] - 'A', c => c.InnerText);
                return Enumerable.Range(0, Math.Max(cells.Keys.DefaultIfEmpty(0).Max() + 1, r.RowIndex!.Value > 6 ? 5 : 1)).Select(i => cells.GetValueOrDefault(i, "")).ToArray();
            }),
        ];
    }

    private static async Task<(string Name, string Type, byte[] Content)> DownloadAsync(Site site, string user, string path, params (string Name, string Value)[] fields)
    {
        var (cookie, token) = await Forgery.IssueAsync(site.App.Services, user);
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => KeyValuePair.Create(f.Item1, f.Item2))),
        };
        request.Headers.Add("Cookie", cookie);
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, user);
        using var response = await site.App.GetTestClient().SendAsync(request, Token);
        var content = await response.Content.ReadAsByteArrayAsync(Token);
        Assert.True(response.StatusCode == HttpStatusCode.OK && response.Content.Headers.ContentDisposition is not null, $"{response.StatusCode}: {Encoding.UTF8.GetString(content)}");
        Assert.Equal("attachment", response.Content.Headers.ContentDisposition!.DispositionType);
        return (response.Content.Headers.ContentDisposition.FileName!.Trim('"'), response.Content.Headers.ContentType!.MediaType!, content);
    }

    private static Task<Site> StartAsync(string? more = null) => Site.StartAsync(
        $"""
        INSERT INTO app.InstrumentType (Id, Name, DefaultIntervalMonths, IsActive) VALUES (1, N'Tipo A', 12, 1);
        INSERT INTO app.Department (Id, Name, IsActive) VALUES (1, N'Collaudo', 1), (2, N'Magazzino', 1);
        INSERT INTO app.Location (Id, Name, IsActive) VALUES (1, N'Armadio 1', 1);
        INSERT INTO app.Instrument (Id, Code, Description, TypeId, DepartmentId, LocationId, SubjectToCalibration, IntervalMonths, Condition, Notes)
        VALUES (1, N'CAL-1', N'Calibro', 1, 1, 1, 1, 12, 1, N'=1+1'), (2, N'CAL-2', N'Calibro', 1, 1, 1, 1, 12, 1, NULL),
            (3, N'CAL-3', N'Micrometro', 1, 2, 1, 1, 12, 1, N'riga con "virgolette"; e punto');
        INSERT INTO app.Calibration (Id, InstrumentId, Date, InTolerance, Suitable, Origin, CreatedAt)
        VALUES (1, 1, '{Today:yyyy-MM-dd}', 1, 1, 2, SYSUTCDATETIME()), (2, 1, '{Today:yyyy-MM-dd}', 0, 0, 2, SYSUTCDATETIME());
        INSERT INTO app.CalibrationVoid (CalibrationId, Reason, VoidedBy, VoidedAt) VALUES (2, N'Registrata per errore', N'x', SYSUTCDATETIME());
        INSERT INTO app.CalibrationDocument (CalibrationId, Number, FileName, ContentType, Size, Sha256, Content)
        VALUES (1, 2, N'Rapporto 1.pdf', N'application/pdf', 1, HASHBYTES('SHA2_256', 'b'), 0x02), (1, 1, N'Certificato 1.pdf', N'application/pdf', 1, HASHBYTES('SHA2_256', 'a'), 0x01);
        """ + more);
}
