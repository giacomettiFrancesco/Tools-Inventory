namespace ToolsInventory.Application.Security;

public enum AppRole
{
    Reader = 1,
    Operator = 2,
    Manager = 3,

    /// <summary>Administration panel only: it does not inherit the operational permissions.</summary>
    Administrator = 4,
}
