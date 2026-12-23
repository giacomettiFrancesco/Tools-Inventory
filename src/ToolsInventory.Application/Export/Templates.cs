using ToolsInventory.Application.Security;

namespace ToolsInventory.Application.Export;

/// <param name="Id">Identifier.</param>
/// <param name="Name">Name.</param>
/// <param name="Owner">Who has saved it.</param>
/// <param name="IsShared">Everybody can use it, only managers can change it.</param>
/// <param name="IsOwn">It belongs to whoever is asking.</param>
/// <param name="Definition">What it exports. The rows chosen by hand are never part of it.</param>
public sealed record ExportTemplate(int Id, string Name, string Owner, bool IsShared, bool IsOwn, ExportDefinition Definition);

/// <summary>The writing methods are to be called inside a unit of work.</summary>
public interface ITemplateStore
{
    /// <summary>The shared ones and those of the given person, by name.</summary>
    Task<IReadOnlyList<ExportTemplate>> ListAsync(string ownerSid, CancellationToken cancellationToken);

    /// <summary>Creates the template, or replaces the one with the same name: among the shared ones, or among those of the person.</summary>
    Task SaveAsync(string name, string ownerSid, string owner, bool forEverybody, ExportDefinition definition, DateTime now, CancellationToken cancellationToken);

    Task DeleteAsync(int id, CancellationToken cancellationToken);
}

public sealed class ListTemplates(ICaller caller, ITemplateStore store)
{
    public Task<IReadOnlyList<ExportTemplate>> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.Export);
        return store.ListAsync(caller.Sid, cancellationToken);
    }
}

/// <summary>Filters, columns, order, title and orientation under a name (FR-043).</summary>
public sealed class SaveTemplate(ICaller caller, IUnitOfWork unitOfWork, ITemplateStore store, TimeProvider time)
{
    public const int NameMaximumLength = 80;
    private const int MaximumForPerson = 100;

    public async Task ExecuteAsync(string? name, bool shared, ExportDefinition definition, CancellationToken cancellationToken)
    {
        var operation = shared ? Operation.ManageSharedTemplates : Operation.ManageOwnTemplates;
        caller.Demand(operation);
        var clean = name?.Trim() ?? "";
        if (clean.Length is 0 or > NameMaximumLength || clean.Any(char.IsControl))
        {
            throw new BusinessRuleException($"Scrivi il nome del modello, al massimo {NameMaximumLength} caratteri.");
        }

        var valid = ExportRules.ValidateComplete(definition);
        var known = await store.ListAsync(caller.Sid, cancellationToken);
        if (known.Count(t => t.IsOwn && !t.IsShared) >= MaximumForPerson && !known.Any(t => t.IsOwn && !t.IsShared && string.Equals(t.Name, clean, StringComparison.OrdinalIgnoreCase)))
        {
            throw new BusinessRuleException($"Hai già {MaximumForPerson} modelli: eliminane qualcuno.");
        }

        try
        {
            await unitOfWork.RunAsync(
                operation, token => store.SaveAsync(clean, caller.Sid, caller.Name, shared, valid, time.GetUtcNow().UtcDateTime, token), cancellationToken);
        }
        catch (Exception error) when (error is DuplicateValueException or ConcurrentChangeException)
        {
            throw new BusinessRuleException("Qualcun altro ha appena salvato un modello con lo stesso nome. Riprova.");
        }
    }
}

public sealed class DeleteTemplate(ICaller caller, IUnitOfWork unitOfWork, ITemplateStore store)
{
    public async Task ExecuteAsync(int id, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageOwnTemplates);
        // A template of somebody else is not even listed: for whoever asks, it does not exist.
        var template = (await store.ListAsync(caller.Sid, cancellationToken)).FirstOrDefault(t => t.Id == id)
            ?? throw new BusinessRuleException("Il modello non esiste più.");
        var operation = template.IsShared ? Operation.ManageSharedTemplates : Operation.ManageOwnTemplates;
        await unitOfWork.RunAsync(operation, token => store.DeleteAsync(id, token), cancellationToken);
    }
}
