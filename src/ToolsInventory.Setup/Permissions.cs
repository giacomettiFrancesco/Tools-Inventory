using System.Security.AccessControl;
using System.Security.Principal;

namespace ToolsInventory.Setup;

/// <summary>Owner and permissions of folders and files, always by SID: names change with the language of the system.</summary>
internal static class Permissions
{
    private static readonly SecurityIdentifier System = new(WellKnownSidType.LocalSystemSid, null);
    private static readonly SecurityIdentifier Administrators = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private static readonly SecurityIdentifier TrustedInstaller = new("S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464");

    /// <summary>
    /// Why an existing folder cannot be used, or null. Ordinary users can create folders in ProgramData, and the owner of
    /// a folder can always give themselves its rights back: whatever is written there would be theirs.
    /// </summary>
    public static string? ProblemOf(DirectoryInfo directory)
    {
        directory.Refresh();
        if (!directory.Exists)
        {
            return null;
        }

        if ((directory.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            return $"{directory.FullName} è un collegamento a un'altra cartella. Indica la cartella vera.";
        }

        using var current = WindowsIdentity.GetCurrent();
        var owner = OwnerOf(directory.GetAccessControl());
        return IsTrusted(owner) || owner == current.User
            ? null
            : $"{directory.FullName} appartiene a {NameOf(owner)}, che potrebbe modificarne il contenuto. Controllala ed eliminala, oppure scegli un'altra cartella.";
    }

    /// <summary>
    /// Whoever can rename a folder above the program can put another program in its place, and SYSTEM would run it. Null when
    /// only system and administrators can.
    /// </summary>
    public static string? ProblemAbove(DirectoryInfo directory)
    {
        const FileSystemRights replacing = FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        using var current = WindowsIdentity.GetCurrent();
        for (var folder = directory.Parent; folder is not null; folder = folder.Parent)
        {
            folder.Refresh();
            if (!folder.Exists)
            {
                continue; // Setup will create it.
            }

            var security = folder.GetAccessControl();
            // The root cannot be renamed. Of the others, who can delete them can also rename them.
            var rights = folder.Parent is null ? replacing : replacing | FileSystemRights.Delete;
            var other = security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(r => r.AccessControlType == AccessControlType.Allow && (r.PropagationFlags & PropagationFlags.InheritOnly) == 0 && (r.FileSystemRights & rights) != 0)
                .Select(r => (SecurityIdentifier)r.IdentityReference).Append(OwnerOf(security)).FirstOrDefault(a => !IsTrusted(a) && a != current.User && !IsCapability(a));
            if (other is not null)
            {
                return $"{NameOf(other)} può sostituire {folder.FullName}, e con essa il programma. Togli i suoi diritti, oppure installa in {Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)}.";
            }
        }

        return null;
    }

    /// <summary>
    /// Creates the folder already closed, or takes possession of an existing one that is safe. Full control to system and
    /// administrators, the given rights to the others.
    /// </summary>
    public static void Secure(DirectoryInfo directory, params (SecurityIdentifier Account, FileSystemRights Rights)[] grants)
    {
        Refuse(directory);
        var security = new DirectorySecurity();
        Fill(security, grants, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit);
        if (!directory.Exists)
        {
            directory.Create(security);
            // Somebody could have been faster.
            Refuse(directory);
        }

        directory.SetAccessControl(security);

        static void Refuse(DirectoryInfo folder)
        {
            if (ProblemOf(folder) is { } problem)
            {
                throw new InvalidOperationException(problem);
            }
        }
    }

    public static void Secure(FileInfo file, params (SecurityIdentifier Account, FileSystemRights Rights)[] grants)
    {
        var security = new FileSecurity();
        Fill(security, grants, InheritanceFlags.None);
        file.SetAccessControl(security);
    }

    /// <summary>Everything in the folder belongs to the administrators and has only the rights of the folder: those added to a single file go away.</summary>
    public static void TakeOwnership(DirectoryInfo directory)
    {
        foreach (var item in directory.EnumerateFileSystemInfos("*", SearchOption.AllDirectories))
        {
            if (item is DirectoryInfo folder)
            {
                var security = folder.GetAccessControl();
                OnlyInherited(security);
                folder.SetAccessControl(security);
            }
            else
            {
                var file = (FileInfo)item;
                var security = file.GetAccessControl();
                OnlyInherited(security);
                file.SetAccessControl(security);
            }
        }
    }

    private static void OnlyInherited(FileSystemSecurity security)
    {
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(isProtected: false, preserveInheritance: false);
        foreach (FileSystemAccessRule rule in security.GetAccessRules(includeExplicit: true, includeInherited: false, typeof(SecurityIdentifier)))
        {
            security.RemoveAccessRuleSpecific(rule);
        }
    }

    /// <summary>Accounts, other than system and administrators, that own or can change something in the folder.</summary>
    public static IReadOnlyList<string> WritersOf(DirectoryInfo directory, bool recursive = true) =>
    [
        .. (recursive ? directory.EnumerateFileSystemInfos("*", SearchOption.AllDirectories) : []).Prepend(directory)
            .SelectMany(item => WritersOf(item is DirectoryInfo d ? d.GetAccessControl() : ((FileInfo)item).GetAccessControl())).Distinct(),
    ];

    public static IReadOnlyList<string> WritersOf(FileInfo file) => WritersOf(file.GetAccessControl());

    /// <summary>Accounts, other than system, administrators and the given one, that may read a file or see what is in a folder.</summary>
    public static IReadOnlyList<string> ReadersOf(FileSystemInfo item, SecurityIdentifier? expected = null) =>
    [
        .. (item is DirectoryInfo folder ? (FileSystemSecurity)folder.GetAccessControl() : ((FileInfo)item).GetAccessControl())
            .GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
            .Where(rule => rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & FileSystemRights.ReadData) != 0)
            .Select(rule => (SecurityIdentifier)rule.IdentityReference).Where(account => !IsTrusted(account) && account != expected).Select(NameOf).Distinct(),
    ];

    private static IReadOnlyList<string> WritersOf(FileSystemSecurity security)
    {
        const FileSystemRights writing = FileSystemRights.WriteData | FileSystemRights.AppendData | FileSystemRights.Delete
            | FileSystemRights.DeleteSubdirectoriesAndFiles | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership;
        return
        [
            .. security.GetAccessRules(includeExplicit: true, includeInherited: true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>()
                .Where(rule => rule.AccessControlType == AccessControlType.Allow && (rule.FileSystemRights & writing) != 0)
                .Select(rule => (SecurityIdentifier)rule.IdentityReference).Append(OwnerOf(security))
                .Where(account => !IsTrusted(account)).Select(NameOf).Distinct(),
        ];
    }

    private static void Fill(FileSystemSecurity security, (SecurityIdentifier Account, FileSystemRights Rights)[] grants, InheritanceFlags inheritance)
    {
        security.SetOwner(Administrators);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var (account, rights) in ((SecurityIdentifier, FileSystemRights)[])
            [(System, FileSystemRights.FullControl), (Administrators, FileSystemRights.FullControl), .. grants])
        {
            security.AddAccessRule(new FileSystemAccessRule(account, rights, inheritance, PropagationFlags.None, AccessControlType.Allow));
        }
    }

    private static SecurityIdentifier OwnerOf(FileSystemSecurity security) => (SecurityIdentifier)security.GetOwner(typeof(SecurityIdentifier))!;

    /// <summary>Not an account: it only narrows what an isolated application, started by somebody who has the right, may do.</summary>
    private static bool IsCapability(SecurityIdentifier account) => account.Value.StartsWith("S-1-15-", StringComparison.Ordinal);

    private static bool IsTrusted(SecurityIdentifier account) =>
        account.Equals(System) || account.Equals(Administrators) || account.Equals(TrustedInstaller);

    private static string NameOf(SecurityIdentifier account)
    {
        try
        {
            return account.Translate(typeof(NTAccount)).Value;
        }
        catch (IdentityNotMappedException)
        {
            return account.Value;
        }
    }
}
