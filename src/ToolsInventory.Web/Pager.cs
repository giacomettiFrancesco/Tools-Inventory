namespace ToolsInventory.Web;

/// <summary>The pages of a list: first, last, and those around the current one.</summary>
/// <param name="Number">Current page.</param>
/// <param name="Count">Pages.</param>
/// <param name="LinkTo">Address of a page.</param>
/// <param name="IsRepeated">Below the table, for who has read it down to the end.</param>
public sealed record Pager(int Number, int Count, Func<int, string?> LinkTo, bool IsRepeated = false)
{
    private const int Around = 2;

    /// <summary>Null stands for the pages left out.</summary>
    public IEnumerable<int?> Shown
    {
        get
        {
            var last = 0;
            for (var page = 1; page <= Count; page++)
            {
                if (page != 1 && page != Count && Math.Abs(page - Number) > Around)
                {
                    continue;
                }

                if (page > last + 1)
                {
                    // A single page left out takes as much room as the dots.
                    yield return page == last + 2 ? page - 1 : null;
                }

                yield return last = page;
            }
        }
    }
}
