using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Playwright;
using Xunit;

namespace ToolsInventory.Tests.E2E;

/// <summary>The pages of the site printed by the browser, with Ctrl+P.</summary>
[Trait("Req", "FR-040")]
public class PaperTests(RunningBrowser running) : IClassFixture<RunningBrowser>
{
    /// <summary>What is left of an A4 sheet between its margins, at 96 points an inch.</summary>
    private const int Upright = 702, OnItsSide = 1046;

    [Theory]
    [InlineData("gestore", "/strumenti?reparto=2", OnItsSide)]
    [InlineData("gestore", "/scadenziario", OnItsSide)]
    [InlineData("gestore", "/strumenti/7", Upright)]
    [InlineData("gestore", "/elenchi/tipi", Upright)]
    [InlineData("gestore", "/export", OnItsSide)]
    [InlineData("amministratore", "/admin/audit", OnItsSide)]
    [InlineData("amministratore", "/admin", Upright)]
    public async Task Only_the_content_is_printed_and_no_code_or_date_is_cut_in_two(string user, string path, int width)
    {
        await PrepareAsync();
        await using var context = await running.SignInAsync(user, ColorScheme.Dark);
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(width, 900);
        await page.GotoAsync(path);
        await page.EmulateMediaAsync(new() { Media = Media.Print });

        // Nothing to click, to fill in or to go somewhere else.
        Assert.Equal(0, await page.Locator("header:visible, footer:visible, nav:visible, main :is(button, input, select, form, .btn, summary):visible").CountAsync());
        Assert.True(await page.Locator(".ti-notice").IsVisibleAsync()); // It is a test copy, and the sheet must say so.
        var text = await page.InnerTextAsync("main");
        Assert.All((string[])["Cambia", "Modifica\n", "Annulla", "Scarica", "Filtra", "Torna", "Apri la pagina", "Azioni", "Scegli le colonne", "Vedi tutte"], word => Assert.DoesNotContain(word, text, StringComparison.Ordinal));

        // Everything is inside the sheet, and codes and dates are on one line.
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"), $"{path} is wider than the sheet.");
        var (found, broken) = await WholeAsync(page);
        Assert.True(found > 0 || path is "/elenchi/tipi" or "/admin", $"{path} has neither codes nor dates.");
        Assert.Equal("", broken);

        // Also with a font much wider than the usual one.
        await page.EvaluateAsync("document.documentElement.style.setProperty('--ti-font', 'Verdana, sans-serif')");
        Assert.True(await page.EvaluateAsync<bool>("document.documentElement.scrollWidth <= window.innerWidth"), $"{path} is wider than the sheet with a wide font.");
        Assert.Equal("", (await WholeAsync(page)).Broken);

        // The colours of the light theme, although this person has the dark one.
        Assert.Equal("rgb(255, 255, 255)", await page.EvaluateAsync<string>("getComputedStyle(document.body).backgroundColor"));
        await using var light = await running.SignInAsync(user);
        var other = await light.NewPageAsync();
        await other.GotoAsync(path);
        const string colors = "['main', 'main h1', 'main td', '.ti-status'].map(s => document.querySelector(s)).filter(e => e).map(e => getComputedStyle(e).color).join()";
        Assert.Equal(await other.EvaluateAsync<string>(colors), await page.EvaluateAsync<string>(colors));
    }

    [Theory]
    [InlineData("gestore", "/strumenti", 2, 4, true)]
    [InlineData("gestore", "/strumenti?testo=STR-00007", 1, 1, true)]
    [InlineData("gestore", "/scadenziario?mese=2027-03", 1, 4, true)]
    [InlineData("gestore", "/strumenti/7", 1, 2, false)]
    [InlineData("gestore", "/elenchi/reparti", 1, 1, false)]
    [InlineData("amministratore", "/admin/audit", 1, 8, true)]
    [InlineData("amministratore", "/admin", 1, 1, false)]
    public async Task Lists_lie_on_their_side_and_no_sheet_is_blank(string user, string path, int least, int most, bool onItsSide)
    {
        await PrepareAsync();
        await using var context = await running.SignInAsync(user);
        var page = await context.NewPageAsync();
        await page.GotoAsync(path);
        var pdf = Encoding.Latin1.GetString(await page.PdfAsync(new() { PreferCSSPageSize = true }));

        var sheets = Regex.Matches(pdf, @"/Type /Page\n.*?endobj", RegexOptions.Singleline).Select(m => m.Value).ToList();
        Assert.InRange(sheets.Count, least, most);
        foreach (var sheet in sheets)
        {
            var box = Regex.Match(sheet, @"/MediaBox \[0 0 ([0-9.]+) ([0-9.]+)\]");
            Assert.Equal(onItsSide, double.Parse(box.Groups[1].Value, CultureInfo.InvariantCulture) > double.Parse(box.Groups[2].Value, CultureInfo.InvariantCulture));
            // What is drawn on it: a blank one has a few bytes.
            var content = Regex.Match(sheet, @"/Contents (\d+) 0 R").Groups[1].Value;
            var length = int.Parse(Regex.Match(pdf, $@"\n{content} 0 obj\n<<[^>]*?/Length (\d+)").Groups[1].Value, CultureInfo.InvariantCulture);
            Assert.True(length > 400, $"{path}: a sheet has only {length} bytes.");
        }
    }

    [Fact]
    [Trait("Req", "FR-001")]
    public async Task A_printed_list_has_every_column_its_names_on_each_sheet_and_the_filters_as_a_sentence()
    {
        await using var context = await running.SignInAsync("lettore");
        var page = await context.NewPageAsync();
        await page.SetViewportSizeAsync(OnItsSide, 900);
        await page.GotoAsync("/strumenti?stato=Valid&reparto=2");
        await page.EmulateMediaAsync(new() { Media = Media.Print });
        var headings = await page.Locator("table.ti-instruments thead th:visible").AllInnerTextsAsync();
        Assert.Equal(["Codice", "Descrizione", "Tipo", "Reparto", "Ubicazione", "Scadenza", "Stato", "Responsabile"], headings.Select(h => h.Split(' ')[0]));
        Assert.Equal("table-header-group", await StyleAsync("table.ti-instruments thead", "display"));
        Assert.Equal("avoid", await StyleAsync("table.ti-instruments tbody tr", "breakInside"));
        Assert.Equal("visible", await StyleAsync(".ti-list", "overflowX"));

        // Filtri: Reparto: Reparto 02; Stato: valido
        Assert.Equal("\"Filtri: \"", await page.EvaluateAsync<string>("getComputedStyle(document.querySelector('.ti-chips'), '::before').content"));
        Assert.Equal("\"; \"", await page.EvaluateAsync<string>("getComputedStyle(document.querySelector('.ti-chips li'), '::after').content"));
        Assert.Equal("none", await page.EvaluateAsync<string>("getComputedStyle(document.querySelector('.ti-chips a'), '::after').content"));
        Assert.Equal(["Togli Reparto: Reparto 02", "Togli Stato: valido"], await page.Locator(".ti-chips a").AllTextContentsAsync());
        Assert.True(await page.Locator(".ti-chips").IsVisibleAsync());
        Assert.True((await page.Locator(".ti-chips").BoundingBoxAsync())!.Height < 30); // One line.

        Task<string> StyleAsync(string selector, string property) => page.EvaluateAsync<string>($"getComputedStyle(document.querySelector('{selector}')).{property}");
    }

    /// <summary>How many codes and dates there are, and the first that is on more than one line.</summary>
    private static async Task<(int Found, string Broken)> WholeAsync(IPage page)
    {
        var result = await page.EvaluateAsync<string[]>(
            """
            () => {
              const walker = document.createTreeWalker(document.querySelector("main"), NodeFilter.SHOW_TEXT);
              let [found, broken] = [0, ""];
              while (walker.nextNode()) {
                const node = walker.currentNode;
                if (!node.parentElement.checkVisibility()) { continue; }
                for (const match of node.data.matchAll(/[A-Z]{2,}-\d+|\d\d\/\d\d\/\d{4}/g)) {
                  const range = document.createRange();
                  range.setStart(node, match.index);
                  range.setEnd(node, match.index + match[0].length);
                  found++;
                  if (new Set([...range.getClientRects()].map((r) => Math.round(r.top))).size > 1) { broken ||= match[0]; }
                }
              }
              return [String(found), broken];
            }
            """);
        return (int.Parse(result[0], CultureInfo.InvariantCulture), result[1]);
    }

    /// <summary>A certificate whose name has the code in it, a long location and entries of the log. Once: the database is of the whole class.</summary>
    private async Task PrepareAsync()
    {
        await using var db = running.Database.NewContext();
        await db.Database.ExecuteSqlRawAsync(
            """
            IF NOT EXISTS (SELECT 1 FROM audit.Entry WHERE Id = 1)
            BEGIN
                DECLARE @calibration int = (SELECT MAX(Id) FROM app.Calibration WHERE InstrumentId = 7);
                IF @calibration IS NOT NULL
                    INSERT INTO app.CalibrationDocument (CalibrationId, Number, FileName, ContentType, Size, Sha256, Content)
                    VALUES (@calibration, 1, N'Certificato 1234 STR-00007.pdf', N'application/pdf', 3, HASHBYTES('SHA2_256', '1'), 0x01);
                UPDATE app.Location SET Name = N'Magazzino utensili del reparto di produzione' WHERE Id = 1;
                INSERT INTO audit.Entry (Id, At, ActorSid, ActorName, Operation, Entity, EntityId, Before, After, RequestId)
                SELECT Id, DATEADD(minute, Id, '2026-01-10'), 'S-1', N'SIM\gestore', 'ManageInstruments', 'Instrument', CAST(Id AS nvarchar(20)), N'{{"FirstDueDate":"2026-01-10","LocationId":2}}', N'{{"FirstDueDate":"2027-01-10","LocationId":1}}', N'r'
                FROM app.Instrument WHERE Id <= 60;
            END
            """, TestContext.Current.CancellationToken);
    }
}
