using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Instruments;

public interface IDepartmentStore
{
    Task<IReadOnlyList<Department>> ListAsync(CancellationToken cancellationToken);

    void Add(Department department);
}

public sealed class ListDepartments(ICaller caller, IDepartmentStore store)
{
    public Task<IReadOnlyList<Department>> ExecuteAsync(CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        return store.ListAsync(cancellationToken);
    }
}

public sealed class CreateDepartment(ICaller caller, IUnitOfWork unitOfWork, IDepartmentStore store)
{
    public async Task ExecuteAsync(string? name, CancellationToken cancellationToken)
    {
        caller.Demand(Operation.ManageInstruments);
        var clean = name?.Trim() ?? "";
        if (clean.Length is 0 or > Department.NameMaximumLength)
        {
            throw new BusinessRuleException($"Il nome del reparto è obbligatorio e non può superare {Department.NameMaximumLength} caratteri.");
        }

        try
        {
            await unitOfWork.RunAsync(
                Operation.ManageInstruments,
                _ =>
                {
                    store.Add(new Department { Name = clean });
                    return Task.CompletedTask;
                },
                cancellationToken);
        }
        catch (DuplicateValueException)
        {
            throw new BusinessRuleException($"Esiste già un reparto con il nome \"{clean}\".");
        }
    }
}
