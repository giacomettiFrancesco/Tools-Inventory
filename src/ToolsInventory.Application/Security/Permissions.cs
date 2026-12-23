namespace ToolsInventory.Application.Security;

/// <summary>What people can do. The names are written in the audit log: do not rename them.</summary>
public enum Operation
{
    ViewInstruments = 1,
    ViewOwnInstruments,
    ChooseTheme,
    Export,
    ManageOwnTemplates,
    RecordCalibration,
    ManageInstruments,
    VoidCalibration,
    ManageSharedTemplates,
    Administer,
}

/// <summary>The role × operation matrix (PROGETTAZIONE.md §5.3). Roles add up; what is not listed is denied.</summary>
public static class Permissions
{
    private static readonly AppRole[] Everybody = [AppRole.Reader, AppRole.Operator, AppRole.Manager];

    private static readonly Dictionary<Operation, AppRole[]> Matrix = new()
    {
        [Operation.ViewInstruments] = Everybody,
        [Operation.ViewOwnInstruments] = Everybody,
        [Operation.ChooseTheme] = [.. Everybody, AppRole.Administrator],
        [Operation.Export] = Everybody,
        [Operation.ManageOwnTemplates] = Everybody,
        [Operation.RecordCalibration] = [AppRole.Operator, AppRole.Manager],
        [Operation.ManageInstruments] = [AppRole.Manager],
        [Operation.VoidCalibration] = [AppRole.Manager],
        [Operation.ManageSharedTemplates] = [AppRole.Manager],
        [Operation.Administer] = [AppRole.Administrator],
    };

    public static bool Allows(IReadOnlySet<AppRole> roles, Operation operation) =>
        Matrix.TryGetValue(operation, out var allowed) && allowed.Any(roles.Contains);
}

/// <summary>Who is calling, and in which request.</summary>
public interface ICaller
{
    string Sid { get; }
    string Name { get; }
    IReadOnlySet<AppRole> Roles { get; }

    /// <summary>The reference shown to the user on an error, also written in logs and audit.</summary>
    string RequestId { get; }
}

public static class CallerExtensions
{
    /// <summary>The first line of every use case.</summary>
    public static void Demand(this ICaller caller, Operation operation)
    {
        ArgumentNullException.ThrowIfNull(caller);
        if (!Permissions.Allows(caller.Roles, operation))
        {
            throw new AccessDeniedException(operation);
        }
    }
}
