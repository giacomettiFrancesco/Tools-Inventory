using ToolsInventory.Application.Security;

namespace ToolsInventory.Application;

/// <summary>The caller has no role that allows the operation.</summary>
public sealed class AccessDeniedException(Operation operation) : Exception($"Operation {operation} is not allowed.")
{
    public Operation Operation { get; } = operation;
}

/// <summary>The request breaks a rule. The message is in Italian and is shown to the user as it is.</summary>
public sealed class BusinessRuleException(string message) : Exception(message);

/// <summary>One message for each wrong field, in Italian: they are shown beside the fields.</summary>
public sealed class InvalidFieldsException(IReadOnlyDictionary<string, string> problems) : Exception("Some fields are not valid.")
{
    public IReadOnlyDictionary<string, string> Problems { get; } = problems;

    /// <summary>The instrument that already has the code, when that is the problem.</summary>
    public int? SameCode { get; init; }

    /// <summary>The people who have the name that was written, when there is more than one.</summary>
    public IReadOnlyList<DirectoryPerson> People { get; init; } = [];
}

/// <summary>Somebody else has changed the same data meanwhile: nothing has been saved.</summary>
public sealed class ConcurrentChangeException(Exception inner) : Exception("The data has been changed by somebody else.", inner);

/// <summary>A unique value already exists. The use case turns it into a message for the user.</summary>
public sealed class DuplicateValueException(Exception inner) : Exception("A unique value already exists.", inner);

public enum WriteRefusal
{
    Maintenance = 1,

    /// <summary>Another server is active, or this one has never been installed.</summary>
    ServerNotActive,

    /// <summary>The database has been moved elsewhere, or belongs to another installation.</summary>
    WrongDatabase,
}

/// <summary>This server must not write now (brief FR-067, FR-074).</summary>
public sealed class WriteRefusedException(WriteRefusal reason, string? message = null)
    : Exception($"Writing is refused: {reason}.")
{
    public WriteRefusal Reason { get; } = reason;

    /// <summary>The text the administrator wrote for the users, if any.</summary>
    public string? UserMessage { get; } = message;
}

/// <summary>Active Directory does not answer.</summary>
public sealed class DirectoryUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The database is not configured or cannot be reached.</summary>
public sealed class DatabaseUnavailableException(string message) : Exception(message);
