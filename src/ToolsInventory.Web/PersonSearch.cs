using ToolsInventory.Application;
using ToolsInventory.Application.People;

namespace ToolsInventory.Web;

/// <summary>What the shared search for people shows.</summary>
public sealed record PersonSearch(string Action, IReadOnlyList<(string Name, string Value)> Hidden)
{
    /// <summary>The person whose instruments are being moved: not offered among the results.</summary>
    public string? Except { get; init; }

    /// <summary>The choice leads to a page that asks for confirmation, instead of being carried out.</summary>
    public bool IsOnlyChoice { get; init; }

    public string? Text { get; init; }
    public string? Problem { get; init; }
    public IReadOnlyList<DirectoryPerson>? Found { get; init; }

    /// <summary>Runs the search if there is something to search, and turns its failures into messages.</summary>
    public async Task<PersonSearch> RunAsync(SearchPeople search, string? text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (text is null)
        {
            return this;
        }

        try
        {
            var found = await search.ExecuteAsync(text, cancellationToken);
            return this with
            {
                Text = text,
                Found = [.. found.Where(p => p.Sid != Except)],
                Problem = found is [var only] && only.Sid == Except ? $"{only.DisplayName} è la persona di partenza: cercane un'altra." : null,
            };
        }
        catch (BusinessRuleException error)
        {
            return this with { Text = text, Problem = error.Message };
        }
        catch (DirectoryUnavailableException)
        {
            return this with { Text = text, Problem = Unavailable };
        }
    }

    public const string Unavailable = "Active Directory non risponde: per ora non si possono cercare persone. Tutto il resto funziona.";
}
