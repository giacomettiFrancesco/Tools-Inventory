namespace ToolsInventory.Application.Security;

public enum AppRole
{
    Reader = 1,
    Operator = 2,

    /// <summary>
    /// Until version 0.25 the operators could only record calibrations, and this role did the rest (DEC-146). Nobody can get it any more: a
    /// group that still has it counts as one of operators, until an administrator takes it away. The name is in the audit log.
    /// </summary>
    Manager = 3,

    /// <summary>Administration panel only: it does not inherit the operational permissions.</summary>
    Administrator = 4,
}
