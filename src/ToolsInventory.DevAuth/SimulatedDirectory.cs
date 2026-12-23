using ToolsInventory.Application;
using ToolsInventory.Application.Security;

namespace ToolsInventory.DevAuth;

public sealed record SimulatedUser(string Login, DirectoryPerson Person, IReadOnlyList<AppRole> Roles);

/// <summary>Invented people, one for each role plus the cases worth testing.</summary>
public sealed class SimulatedDirectory : IPeopleDirectory
{
    private const string Domain = "S-1-5-21-1000000001-1000000002-1000000003";

    public SimulatedDirectory()
    {
        Users =
        [
            User(1, "lettore", "Lettore Di Prova", AppRole.Reader),
            User(2, "operatore", "Operatore Di Prova", AppRole.Operator),
            User(3, "gestore", "Gestore Di Prova", AppRole.Manager),
            User(4, "amministratore", "Amministratore Di Prova", AppRole.Administrator),
            User(5, "esterno", "Senza Gruppi"),
            User(6, "disabilitato", "Account Disabilitato", enabled: false),
        ];
    }

    public IReadOnlyList<SimulatedUser> Users { get; }

    public static string GroupSid(AppRole role) => $"{Domain}-{2000 + (int)role}";

    public Task<IReadOnlyList<DirectoryPerson>> SearchAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        IReadOnlyList<DirectoryPerson> found = text.Trim().Length < DirectorySearch.MinimumLength
            ? []
            : [.. Users.Select(u => u.Person)
                .Where(p => p.Enabled && p.DisplayName.Contains(text.Trim(), StringComparison.CurrentCultureIgnoreCase))
                .Take(DirectorySearch.MaximumResults)];
        return Task.FromResult(found);
    }

    public Task<DirectoryPerson?> FindBySidAsync(string sid, CancellationToken cancellationToken) =>
        Task.FromResult(Users.FirstOrDefault(u => u.Person.Sid == sid)?.Person);

    private static SimulatedUser User(int number, string login, string name, params AppRole[] roles) =>
        User(number, login, name, true, roles);

    private static SimulatedUser User(int number, string login, string name, bool enabled, params AppRole[] roles) =>
        new(login,
            new DirectoryPerson(
                new Guid(number, 0, 0, new byte[8]), $"{Domain}-{1000 + number}", name, $"{login}@example.invalid", "Prove", enabled),
            roles);
}
