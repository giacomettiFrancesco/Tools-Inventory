using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Html;
using ToolsInventory.Application.Instruments;

namespace ToolsInventory.Web;

/// <param name="Items">What is on the page.</param>
/// <param name="WithResponsible">With the column of who answers for it.</param>
/// <param name="Marks">What to point out, from <see cref="SearchReading.Marks"/>.</param>
public sealed record InstrumentRows(IReadOnlyList<InstrumentListItem> Items, bool WithResponsible, IReadOnlyList<string>? Marks = null);

/// <param name="Reading">What has been understood of the text.</param>
/// <param name="IsEmpty">Nothing has been found.</param>
/// <param name="AddressOf">The same page with another text.</param>
public sealed record ReadingNote(SearchReading Reading, bool IsEmpty, Func<string, string?> AddressOf);

/// <summary>Shows why a row has been found.</summary>
public static class Marks
{
    /// <returns>The text, encoded, with what has been searched between marks.</returns>
    public static IHtmlContent In(string? text, IReadOnlyList<string>? marks)
    {
        if (string.IsNullOrEmpty(text) || marks is not { Count: > 0 })
        {
            return new HtmlString(HtmlEncoder.Default.Encode(text ?? ""));
        }

        // A character for each one: what is found in the simplified text is at the same place in the other.
        var simple = TextSearch.Simplify(text);
        var html = new StringBuilder();
        var plain = 0;
        for (var i = 0; i < text.Length;)
        {
            // The longest first: "calibri" and not only the "calibr" that it has in common with "calibro".
            var mark = marks.FirstOrDefault(m => m.Length > 0 && string.CompareOrdinal(simple, i, m, 0, m.Length) == 0);
            if (mark is null)
            {
                i++;
                continue;
            }

            html.Append(HtmlEncoder.Default.Encode(text[plain..i])).Append("<mark>").Append(HtmlEncoder.Default.Encode(text.Substring(i, mark.Length))).Append("</mark>");
            i += mark.Length;
            plain = i;
        }

        return new HtmlString(html.Append(HtmlEncoder.Default.Encode(text[plain..])).ToString());
    }
}
