using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;
using ToolsInventory.DevAuth;
using Xunit;

namespace ToolsInventory.Tests.Security;

public class AppearanceHttpTests
{
    private const string Page = "/admin/aspetto";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    [Trait("Req", "FR-068")]
    public async Task A_draft_is_private_and_a_published_appearance_reaches_every_page()
    {
        await using var site = await Site.StartAsync();
        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, ("AppName", "Registro <Strumenti>"), ("PrimaryColor", "#aa0055"))).Status);

        // The draft: only on the preview of its author.
        Assert.Contains("Registro <Strumenti>", (await site.GetAsync("amministratore", Page + "/anteprima")).Body, StringComparison.Ordinal);
        Assert.Contains("#AA0055", (await site.GetAsync("amministratore", Page + "/bozza.css")).Body, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.GetAsync("lettore", Page + "/bozza.css")).Status);
        Assert.DoesNotContain("Registro", (await site.GetAsync("lettore", "/")).Body, StringComparison.Ordinal);

        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", Page + "?handler=Publish")).Status);
        var home = await site.GetAsync("lettore", "/");
        Assert.Contains("Registro &lt;Strumenti&gt;", home.RawBody, StringComparison.Ordinal);
        Assert.Contains("#AA0055", (await site.GetAsync("lettore", Stylesheet(home))).Body, StringComparison.Ordinal);
        Assert.Contains(site.Events, e => e.Contains("Appearance", StringComparison.Ordinal));

        // Back to the original: a new version, with a new address for the style sheet.
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", Page + "?handler=Restore", ("version", "0"))).Status);
        var restored = await site.GetAsync("lettore", "/");
        Assert.Contains("Tools Inventory", restored.Body, StringComparison.Ordinal);
        Assert.NotEqual(Stylesheet(home), Stylesheet(restored));
    }

    [Theory]
    [Trait("Req", "SEC-19")]
    [InlineData("PrimaryColor", "red;background:url(//example.invalid)", "Scrivi il colore come #RRGGBB")]
    [InlineData("HeaderColor", "#fff}body{display:none", "Scrivi il colore come #RRGGBB")]
    [InlineData("AccentColor", "", "Scrivi il colore come #RRGGBB")]
    [InlineData("Font", "Comic Sans\";}", null)] // Not in the list of the page: refused without explanations.
    [InlineData("Font", "99", null)]
    [InlineData("AppName", "", "Obbligatorio")]
    public async Task Values_that_are_not_allowed_never_reach_the_style_sheet(string field, string value, string? message)
    {
        await using var site = await Site.StartAsync();
        var response = await SaveAsync(site, (field, value));

        Assert.Equal(message is null ? HttpStatusCode.BadRequest : HttpStatusCode.OK, response.Status);
        Assert.Contains(message ?? "Richiesta non valida", response.Body, StringComparison.Ordinal);
        await using var db = site.Database.NewContext();
        Assert.False(await db.Appearances.AnyAsync(Token));
    }

    [Fact]
    [Trait("Req", "SEC-19")]
    public async Task The_style_sheet_is_made_only_of_known_parts()
    {
        await using var site = await Site.StartAsync();
        await SaveAsync(site, ("AppName", "</style><script>"), ("FooterText", "}*{display:none}"), ("Font", "PlexSans"));
        var css = (await site.GetAsync("amministratore", Page + "/bozza.css")).RawBody;

        Assert.DoesNotContain("script", css, StringComparison.Ordinal);
        Assert.DoesNotContain("display:none", css, StringComparison.Ordinal);
        Assert.Contains("IBMPlexSans-Regular.ttf", css, StringComparison.Ordinal);
        var preview = await site.GetAsync("amministratore", Page + "/anteprima");
        Assert.DoesNotContain("</style><script>", preview.RawBody, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "SEC-09")]
    public async Task Only_real_images_are_accepted_and_they_come_back_with_a_fixed_type()
    {
        await using var site = await Site.StartAsync();
        var svg = "<svg xmlns=\"http://www.w3.org/2000/svg\"><script>alert(1)</script></svg>"u8.ToArray();
        foreach (var (slot, content) in ((string, byte[])[])
            [("Logo", svg), ("Logo", "%PDF-1.7"u8.ToArray()), ("Logo", new byte[1_100_000]), ("Icon", Png(100, 90)), ("Icon", Png(32, 32)), ("Icon", Png(1024, 1024))])
        {
            var refused = await SaveAsync(site, (slot, content));
            Assert.Equal(HttpStatusCode.OK, refused.Status);
            Assert.Contains("is-invalid", refused.Body, StringComparison.Ordinal);
        }

        Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, ("Logo", Png(300, 100)))).Status);
        var draft = System.Text.RegularExpressions.Regex.Match((await site.GetAsync("amministratore", Page + "/anteprima")).RawBody, "/tema/immagini/\\d+").Value;
        Assert.Equal(HttpStatusCode.OK, (await site.GetAsync("amministratore", draft)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("lettore", draft)).Status); // Until it is published.
        await site.PostAsync("amministratore", Page + "?handler=Publish");
        var address = System.Text.RegularExpressions.Regex.Match((await site.GetAsync("lettore", "/")).RawBody, "/tema/immagini/\\d+").Value;
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Add(SimulatedAuthenticationHandler.HeaderName, "lettore");
        using var image = await site.App.GetTestClient().SendAsync(request, Token);
        Assert.Equal("image/png", image.Content.Headers.ContentType?.MediaType);
        Assert.Equal("nosniff", Assert.Single(image.Headers.GetValues("X-Content-Type-Options")));
        Assert.Equal(Png(300, 100), await image.Content.ReadAsByteArrayAsync(Token));
    }

    [Fact]
    [Trait("Req", "FR-068")]
    public async Task Ten_versions_are_kept_with_their_images_and_no_other()
    {
        await using var site = await Site.StartAsync();
        for (var i = 1; i <= 12; i++)
        {
            Assert.Equal(HttpStatusCode.Redirect, (await SaveAsync(site, [("AppName", $"Versione {i}")], [("Logo", Png(100 + i, 100))])).Status);
            Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("amministratore", Page + "?handler=Publish")).Status);
        }

        await using var db = site.Database.NewContext();
        Assert.Equal(Enumerable.Range(3, 10).Select(i => $"Versione {i}").Order(), (await db.Appearances.Select(a => a.AppName).ToListAsync(Token)).Order());
        Assert.Equal(10, await db.AppearanceImages.CountAsync(Token));

        var oldest = await db.Appearances.OrderBy(a => a.Id).Select(a => a.Id).FirstAsync(Token);
        await site.PostAsync("amministratore", Page + "?handler=Restore", ("version", $"{oldest}"));
        Assert.Contains("Versione 3", (await site.GetAsync("lettore", "/")).Body, StringComparison.Ordinal);
        Assert.Contains("non è più conservata", (await site.PostAsync("amministratore", Page + "?handler=Restore", ("version", "1"))).Body, StringComparison.Ordinal);
    }

    [Fact]
    [Trait("Req", "FR-069")]
    public async Task The_theme_of_a_person_prevails_and_nobody_else_is_affected()
    {
        await using var site = await Site.StartAsync();
        Assert.Contains("data-theme=\"auto\"", (await site.GetAsync("lettore", "/")).RawBody, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Redirect, (await site.PostAsync("lettore", "/preferenze", ("theme", "Dark"))).Status);
        Assert.Contains("data-theme=\"dark\" data-bs-theme=\"dark\"", (await site.GetAsync("lettore", "/")).RawBody, StringComparison.Ordinal);
        Assert.Contains("data-theme=\"auto\"", (await site.GetAsync("gestore", "/")).RawBody, StringComparison.Ordinal);

        await SaveAsync(site, ("DefaultTheme", "Light"));
        await site.PostAsync("amministratore", Page + "?handler=Publish");
        Assert.Contains("data-theme=\"light\"", (await site.GetAsync("gestore", "/")).RawBody, StringComparison.Ordinal);
        Assert.Contains("data-theme=\"dark\"", (await site.GetAsync("lettore", "/")).RawBody, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.Forbidden, (await site.PostAsync("esterno", "/preferenze", ("theme", "Dark"))).Status);
    }

    [Theory]
    [Trait("Req", "SEC-13")]
    [InlineData("/tema/caratteri/..%2F..%2Fappsettings.json")]
    [InlineData("/tema/caratteri/SourceSans3-LICENSE.md")]
    [InlineData("/tema/immagini/999999")]
    [InlineData("/tema/999999.css")]
    public async Task Addresses_outside_the_list_do_not_exist(string address)
    {
        await using var site = await Site.StartAsync();
        Assert.Equal(HttpStatusCode.NotFound, (await site.GetAsync("lettore", address)).Status);
    }

    private static string Stylesheet(Reply page) => System.Text.RegularExpressions.Regex.Match(page.RawBody, "/tema/\\d+\\.css").Value;

    private static Task<Reply> SaveAsync(Site site, params (string Name, string Value)[] fields) => SaveAsync(site, fields, []);

    private static Task<Reply> SaveAsync(Site site, (string Name, byte[] Content) file) => SaveAsync(site, [], [file]);

    private static async Task<Reply> SaveAsync(Site site, (string Name, string Value)[] fields, (string Name, byte[] Content)[] files)
    {
        var values = new Dictionary<string, string>
        {
            ["AppName"] = "Tools Inventory",
            ["PrimaryColor"] = "#2F5D8C",
            ["AccentColor"] = "#6B7F93",
            ["HeaderColor"] = "#FFFFFF",
            ["Font"] = "System",
            ["DefaultTheme"] = "System",
        };
        foreach (var (name, value) in fields)
        {
            values[name] = value;
        }

        var form = new MultipartFormDataContent();
        foreach (var (name, value) in values)
        {
            form.Add(new StringContent(value), name);
        }

        foreach (var (name, content) in files)
        {
            form.Add(new ByteArrayContent(content), name, "file.png");
        }

        return await site.SendFormAsync("amministratore", Page + "?handler=Save", form);
    }

    private static byte[] Png(int width, int height)
    {
        using var bitmap = new SKBitmap(width, height);
        bitmap.Erase(SKColors.Teal);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
