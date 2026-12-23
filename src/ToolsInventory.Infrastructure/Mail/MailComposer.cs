using System.Globalization;
using System.Net;
using System.Text;
using MimeKit;
using MimeKit.Utils;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Application.Mail;
using ToolsInventory.Domain.Appearance;

namespace ToolsInventory.Infrastructure.Mail;

/// <summary>
/// Gives a message the look of the site (FR-035): name, logo and colours published now. The logo travels inside the
/// message, and the same content is always there as plain text too.
/// </summary>
public sealed class MailComposer(IAppearanceStore appearance, MailOptions options)
{
    private const int LogoHeight = 32;
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    private static readonly string[] Headings = ["Codice", "Descrizione", "Ubicazione", "Scadenza", "Responsabile"];

    public async Task<MimeMessage> ComposeAsync(OutgoingMail mail, string sender, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mail);
        var look = await appearance.ReadPublishedAsync(cancellationToken);
        var logo = look.Images.TryGetValue(ImageSlot.Logo, out var id) ? await appearance.ReadImageAsync(id, cancellationToken) : null;

        var body = new BodyBuilder { TextBody = Text(mail.Content, look.Values) };
        string? logoId = null;
        if (logo is not null)
        {
            var (name, subtype) = logo.Format == LogoFormat.Png ? ("logo.png", "png") : ("logo.jpg", "jpeg");
            var image = body.LinkedResources.Add(name, logo.Content, new ContentType("image", subtype));
            logoId = image.ContentId = MimeUtils.GenerateMessageId("logo");
        }

        body.HtmlBody = Html(mail.Content, look.Values, logoId, logo);
        var message = new MimeMessage
        {
            Subject = mail.Subject,
            Body = body.ToMessageBody(),
            MessageId = $"{mail.MessageKey:N}@{sender[(sender.LastIndexOf('@') + 1)..]}",
        };
        message.From.Add(new MailboxAddress(look.Values.AppName, sender));
        message.To.Add(new MailboxAddress("", mail.Recipient));
        message.Headers.Add(HeaderId.AutoSubmitted, "auto-generated"); // No automatic answers.
        return message;
    }

    private string Text(MailContent content, AppearanceValues look)
    {
        var text = new StringBuilder().AppendLine(content.Title).AppendLine();
        foreach (var paragraph in content.Paragraphs)
        {
            text.AppendLine(paragraph).AppendLine();
        }

        foreach (var table in content.Tables)
        {
            text.AppendLine(Italian, $"{table.Title}: {table.Total}");
            foreach (var row in table.Rows)
            {
                var due = row.DueDate is null ? "" : $", scadenza {Date(row.DueDate)}";
                text.AppendLine(Italian, $"- {Line(row.Code)}, {Line(row.Description)}, {Line(row.Location)}{due}, responsabile {Line(row.Responsible ?? "nessuno")}");
                text.AppendLine(Italian, $"  {Link(row)}");
            }

            if (table.Total > table.Rows.Count)
            {
                text.AppendLine(Italian, $"Altri {table.Total - table.Rows.Count}: {options.SiteUrl}{table.ListPath}");
            }

            text.AppendLine();
        }

        return text.AppendLine(Closing(look)).ToString();
    }

    /// <summary>Tables and inline styles, because mail programs ignore most of the rest. Every text is encoded.</summary>
    private string Html(MailContent content, AppearanceValues look, string? logoId, StoredImage? logo)
    {
        var colors = look.LightPalette();
        var html = new StringBuilder();
        var cell = $"padding:6px 10px;border-bottom:1px solid {colors.Border};text-align:left;vertical-align:top";
        html.Append(Italian, $"<!DOCTYPE html><html lang=\"it\"><head><meta charset=\"utf-8\"><title>{Encode(content.Title)}</title></head>");
        html.Append(Italian, $"<body style=\"margin:0;padding:0;background:{colors.Background};color:{colors.Text};font-family:'Segoe UI',Arial,sans-serif;font-size:14px;line-height:1.5\">");
        html.Append(Italian, $"<table role=\"presentation\" width=\"100%\" cellspacing=\"0\" cellpadding=\"0\"><tr><td style=\"padding:12px 24px;background:{colors.Header};color:{colors.OnHeader};border-bottom:3px solid {colors.Primary};font-size:18px;font-weight:600\">");
        if (logoId is not null && logo is not null)
        {
            var width = Math.Max(1, (int)Math.Round((double)LogoHeight * logo.Width / logo.Height));
            html.Append(Italian, $"<img src=\"cid:{Encode(logoId)}\" alt=\"\" width=\"{width}\" height=\"{LogoHeight}\" style=\"vertical-align:middle;margin-right:12px\">");
        }

        html.Append(Italian, $"{Encode(look.AppName)}</td></tr><tr><td style=\"padding:20px 24px\">");
        html.Append(Italian, $"<h1 style=\"margin:0 0 12px;font-size:20px;color:{colors.Link}\">{Encode(content.Title)}</h1>");
        foreach (var paragraph in content.Paragraphs)
        {
            html.Append(Italian, $"<p style=\"margin:0 0 16px\">{Encode(paragraph)}</p>");
        }

        foreach (var table in content.Tables)
        {
            html.Append(Italian, $"<h2 style=\"margin:20px 0 8px;font-size:16px\">{Encode(table.Title)}: {table.Total}</h2>");
            if (table.Rows.Count == 0)
            {
                continue;
            }

            html.Append("<table width=\"100%\" cellspacing=\"0\" cellpadding=\"0\" style=\"border-collapse:collapse;font-size:14px\"><thead><tr>");
            foreach (var heading in Headings)
            {
                html.Append(Italian, $"<th scope=\"col\" style=\"{cell};background:{colors.Surface}\">{heading}</th>");
            }

            html.Append("</tr></thead><tbody>");
            foreach (var row in table.Rows)
            {
                html.Append(Italian, $"<tr><td style=\"{cell}\"><a href=\"{Encode(Link(row))}\" style=\"color:{colors.Link}\">{Encode(row.Code)}</a></td>");
                foreach (var text in (string[])[row.Description, row.Location, Date(row.DueDate), row.Responsible ?? "Nessuno"])
                {
                    html.Append(Italian, $"<td style=\"{cell}\">{Encode(text)}</td>");
                }

                html.Append("</tr>");
            }

            html.Append("</tbody></table>");
            if (table.Total > table.Rows.Count)
            {
                html.Append(Italian, $"<p style=\"margin:8px 0 0\"><a href=\"{Encode(options.SiteUrl + table.ListPath)}\" style=\"color:{colors.Link}\">Altri {table.Total - table.Rows.Count}: apri l'elenco completo</a></p>");
            }
        }

        html.Append(Italian, $"<p style=\"margin:28px 0 0;font-size:12px;color:{colors.SecondaryText}\">{Encode(Closing(look))}</p></td></tr></table></body></html>");
        return html.ToString();
    }

    private string Link(MailRow row) => string.Create(CultureInfo.InvariantCulture, $"{options.SiteUrl}/strumenti/{row.InstrumentId}");

    private static string Closing(AppearanceValues look) => string.Join(
        " - ", new[] { $"Messaggio automatico di {look.AppName}, non rispondere", look.CompanyName, look.FooterText }.Where(t => t is not null));

    private static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", Italian) ?? "";

    /// <summary>A value never begins a line of its own: in a plain text it could pass for a sentence of the application.</summary>
    private static string Line(string text) => string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c));

    private static string Encode(string text) => WebUtility.HtmlEncode(text);
}
