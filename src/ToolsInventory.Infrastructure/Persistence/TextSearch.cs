using System.Linq.Expressions;
using System.Text;
using Microsoft.EntityFrameworkCore;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>
/// The free search of lists and exports. Every word, or part of a word, must be in one of the texts that describe the
/// instrument, in any order. An asterisk stands for any text. It cannot use an index: accepted and measured (DEC-007).
/// </summary>
internal static class TextSearch
{
    /// <summary>What comes after stays together, as one text: nothing is ignored, and the query stays of a reasonable size.</summary>
    private const int MaximumWords = 8;

    /// <summary>As much as an export accepts. The page allows less: longer texts only come from an address written by hand.</summary>
    private const int MaximumLength = 200;
    private const char Escape = '\\';

    public static IQueryable<InstrumentRow> Search(this IQueryable<InstrumentRow> query, string text) =>
        text[..Math.Min(text.Length, MaximumLength)].Split((char[]?)null, MaximumWords, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Aggregate(query, (rows, word) => rows.Where(Has(Pattern(word))));

    private static Expression<Func<InstrumentRow, bool>> Has(string pattern) => r =>
        EF.Functions.Like(r.Instrument.Code, pattern, "\\") || EF.Functions.Like(r.Instrument.Description, pattern, "\\")
        || EF.Functions.Like(r.Instrument.Serial, pattern, "\\") || EF.Functions.Like(r.Instrument.Manufacturer, pattern, "\\")
        || EF.Functions.Like(r.Instrument.Model, pattern, "\\") || EF.Functions.Like(r.Instrument.Range, pattern, "\\")
        || EF.Functions.Like(r.TypeName, pattern, "\\");

    /// <summary>Only the two signs that people use mean "anything": the others of SQL Server are ordinary characters.</summary>
    internal static string Pattern(string word)
    {
        var pattern = new StringBuilder("%");
        foreach (var c in word)
        {
            _ = c switch
            {
                '*' or '%' => pattern.Append('%'),
                '_' or '[' or '\\' => pattern.Append(Escape).Append(c),
                _ => pattern.Append(c),
            };
        }

        return pattern.Append('%').ToString();
    }
}
