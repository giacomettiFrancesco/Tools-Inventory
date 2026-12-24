namespace ToolsInventory.Web;

/// <summary>A field of a form with its label, its help and the message of its error, always connected for screen readers.</summary>
public sealed record FormField(string Name, string Label, string? Value)
{
    public string Type { get; init; } = "text";
    public bool Required { get; init; }
    public string? Help { get; init; }
    public string? Error { get; init; }

    /// <summary>Address and words of a link after the error, to see what it is about.</summary>
    public (string Address, string Text)? ErrorLink { get; init; }
    public int? MaximumLength { get; init; }

    /// <summary>Height of a field of type textarea.</summary>
    public int Rows { get; init; } = 4;
    public int? Minimum { get; init; }
    public int? Maximum { get; init; }

    /// <summary>Last date that can be chosen, for a field of type date.</summary>
    public DateOnly? LatestDate { get; init; }

    /// <summary>When present the field is a list of choices.</summary>
    public IReadOnlyList<(string Value, string Text)>? Options { get; init; }

    /// <summary>What to say below the list when a choice is made, by its value. Shown by form.js: it is only advice.</summary>
    public IReadOnlyDictionary<string, string> Notes { get; init; } = new Dictionary<string, string>();
}
