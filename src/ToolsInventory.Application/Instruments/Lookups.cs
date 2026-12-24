using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Instruments;

/// <summary>The three lists kept by the managers (FR-004).</summary>
public enum LookupKind
{
    Type = 1,
    Department = 2,
    Location = 3,
}

/// <param name="Id">Identifier.</param>
/// <param name="Name">Name, unique in its list.</param>
/// <param name="IsActive">An item is never deleted: when it is not active it cannot be chosen any more.</param>
/// <param name="DefaultIntervalMonths">Only for types: suggested to new instruments, never applied to existing ones.</param>
/// <param name="Uses">Instruments that use it.</param>
public sealed record LookupItem(int Id, string Name, bool IsActive, int? DefaultIntervalMonths, int Uses);

/// <summary>What can be changed in an item.</summary>
public sealed record LookupValues(string Name, int? DefaultIntervalMonths, bool IsActive);

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface ILookupStore
{
    /// <param name="kind">Which list.</param>
    /// <param name="withUses">Counts how many instruments use each item: only for whoever shows it.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    Task<IReadOnlyList<LookupItem>> ListAsync(LookupKind kind, bool withUses, CancellationToken cancellationToken);

    void Add(LookupKind kind, string name, int? defaultIntervalMonths);

    /// <summary>Returns false when the item does not exist.</summary>
    Task<bool> UpdateAsync(LookupKind kind, int id, string name, bool isActive, int? defaultIntervalMonths, CancellationToken cancellationToken);
}

public sealed class ListLookups(ICaller caller, ILookupStore store)
{
    public Task<IReadOnlyList<LookupItem>> ExecuteAsync(LookupKind kind, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        return store.ListAsync(kind, withUses: true, cancellationToken);
    }
}

/// <summary>Adds an item, or changes an existing one when an identifier is given.</summary>
public sealed class SaveLookup(ICaller caller, IUnitOfWork unitOfWork, ILookupStore store)
{
    public Task ExecuteAsync(LookupKind kind, int? id, string? name, bool isActive, int? defaultIntervalMonths, CancellationToken cancellationToken) =>
        ExecuteAsync(kind, id, name, isActive, defaultIntervalMonths, null, cancellationToken);

    /// <param name="kind">Which list.</param>
    /// <param name="id">Item to change, or null for a new one.</param>
    /// <param name="name">Name.</param>
    /// <param name="isActive">Whether it can be chosen.</param>
    /// <param name="defaultIntervalMonths">Only for types.</param>
    /// <param name="seen">What the user was changing. If somebody else has changed it meanwhile, nothing is saved.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public async Task ExecuteAsync(
        LookupKind kind, int? id, string? name, bool isActive, int? defaultIntervalMonths, LookupValues? seen, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var clean = name?.Trim() ?? "";
        if (clean.Any(char.IsControl))
        {
            throw Wrong(nameof(name), "Il nome sta su una riga sola, senza a capo.");
        }

        if (clean.Length is 0 or > Department.NameMaximumLength)
        {
            throw Wrong(nameof(name), $"Il nome è obbligatorio e non può superare {Department.NameMaximumLength} caratteri.");
        }

        if (defaultIntervalMonths is not null && (kind != LookupKind.Type || defaultIntervalMonths is < Instrument.MinimumInterval or > Instrument.MaximumInterval))
        {
            throw Wrong("interval", $"L'intervallo va da {Instrument.MinimumInterval} a {Instrument.MaximumInterval} mesi.");
        }

        try
        {
            await unitOfWork.RunAsync(
                Operation.ManageInstruments,
                async token =>
                {
                    if (id is not null && seen is not null && (await store.ListAsync(kind, withUses: false, token)).FirstOrDefault(i => i.Id == id) is { } stored
                        && new LookupValues(stored.Name, stored.DefaultIntervalMonths, stored.IsActive) != seen)
                    {
                        throw new ConcurrentChangeException(new InvalidOperationException($"{kind} {id} is no longer what the user has seen."));
                    }

                    if (id is null)
                    {
                        store.Add(kind, clean, defaultIntervalMonths);
                    }
                    else if (!await store.UpdateAsync(kind, id.Value, clean, isActive, defaultIntervalMonths, token))
                    {
                        throw new BusinessRuleException("La voce non esiste più. Ricarica la pagina.");
                    }
                },
                cancellationToken);
        }
        catch (DuplicateValueException)
        {
            throw Wrong(nameof(name), $"Esiste già una voce con il nome \"{clean}\".");
        }
    }

    private static InvalidFieldsException Wrong(string field, string message) => new(new Dictionary<string, string> { [field] = message });
}
