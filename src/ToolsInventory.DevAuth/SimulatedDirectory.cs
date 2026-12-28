using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Security;

namespace ToolsInventory.DevAuth;

public sealed record SimulatedUser(string Login, DirectoryPerson Person, IReadOnlyList<AppRole> Roles);

/// <summary>Invented people, one for each role plus the cases worth testing.</summary>
public sealed class SimulatedDirectory : IPeopleDirectory, IGroupDirectory
{
    private const string Domain = "S-1-5-21-1000000001-1000000002-1000000003";

    public SimulatedDirectory()
    {
        Users =
        [
            User(1, "lettore", "Lettore Di Prova", AppRole.Reader),
            User(2, "operatore", "Operatore Di Prova", AppRole.Operator),
            User(3, "gestore", "Gestore Di Prova", AppRole.Operator),
            User(4, "amministratore", "Amministratore Di Prova", AppRole.Administrator),
            User(5, "esterno", "Senza Gruppi"),
            User(6, "disabilitato", "Account Disabilitato", enabled: false),
            User(7, "vecchio-gestore", "Vecchio Gestore", AppRole.Manager), // In the group of a role that is no longer given.
            .. DemoPeople.Select((p, i) => User(100 + i, p.Login, p.Name)),
        ];
    }

    /// <summary>Invented as well: a demonstration where everybody is called "di prova" is hard to follow.</summary>
    private static readonly (string Login, string Name)[] DemoPeople =
    [
        ("g.ferri", "Giulia Ferri"), ("m.testa", "Marco Testa"), ("e.riva", "Elena Riva"), ("p.conti", "Paolo Conti"),
        ("s.galli", "Sara Galli"), ("l.moretti", "Luca Moretti"), ("a.serra", "Anna Serra"), ("d.costa", "Davide Costa"),
    ];

    public static IReadOnlyList<string> DemoLogins { get; } = [.. DemoPeople.Select(p => p.Login)];

    public IReadOnlyList<SimulatedUser> Users { get; }

    /// <summary>For tests: a primary domain group (RID 513) that holds every member of the domain.</summary>
    public static string EveryoneGroupSid { get; } = $"{Domain}-513";

    private static readonly DirectoryGroup[] Groups =
    [
        new(GroupSid(AppRole.Reader), "TI-Lettori"), new(GroupSid(AppRole.Operator), "TI-Operatori"),
        new(GroupSid(AppRole.Manager), "TI-Gestori"), new(GroupSid(AppRole.Administrator), "TI-Amministratori"),
        new($"{Domain}-2999", "Magazzino"), new(EveryoneGroupSid, "Utenti del dominio"),
    ];

    /// <summary>For tests: the directory stops answering.</summary>
    public bool IsDown { get; set; }

    public static string GroupName(AppRole role) => Groups.Single(g => g.Sid == GroupSid(role)).Name;

    public Task<IReadOnlyList<DirectoryGroup>> SearchGroupsAsync(string text, CancellationToken cancellationToken) =>
        Answer<IReadOnlyList<DirectoryGroup>>([.. Groups.Where(g => g.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase))]);

    public Task<DirectoryGroup?> FindGroupAsync(string sid, CancellationToken cancellationToken) => Answer(Groups.FirstOrDefault(g => g.Sid == sid));

    public Task PingAsync(CancellationToken cancellationToken) => Answer(true);

    private Task<T> Answer<T>(T value) => IsDown
        ? Task.FromException<T>(new DirectoryUnavailableException("Simulated failure."))
        : Task.FromResult(value);

    public static string GroupSid(AppRole role) => $"{Domain}-{2000 + (int)role}";

    public Task<IReadOnlyList<DirectoryPerson>> SearchAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        IReadOnlyList<DirectoryPerson> found = text.Trim().Length < DirectorySearch.MinimumLength
            ? []
            : [.. Users.Select(u => u.Person)
                .Where(p => p.Enabled && p.DisplayName.Contains(text.Trim(), StringComparison.CurrentCultureIgnoreCase))
                .Take(DirectorySearch.MaximumResults)];
        return Answer(found);
    }

    public Task<DirectoryPerson?> FindBySidAsync(string sid, CancellationToken cancellationToken) =>
        Answer(Users.FirstOrDefault(u => u.Person.Sid == sid)?.Person);

    public Task<DirectoryPerson?> FindByLoginAsync(string login, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(login);
        var name = login.Split('\\')[^1].Split('@')[0];
        return Answer(Users.FirstOrDefault(u => u.Login.Equals(name, StringComparison.OrdinalIgnoreCase))?.Person);
    }

    public Task<IReadOnlyList<DirectoryPerson>> FindAsync(IReadOnlyCollection<Guid> objectGuids, CancellationToken cancellationToken) =>
        Answer<IReadOnlyList<DirectoryPerson>>([.. Users.Select(u => u.Person).Where(p => objectGuids.Contains(p.ObjectGuid))]);

    private static SimulatedUser User(int number, string login, string name, params AppRole[] roles) =>
        User(number, login, name, true, roles);

    private static SimulatedUser User(int number, string login, string name, bool enabled, params AppRole[] roles) =>
        new(login,
            new DirectoryPerson(
                new Guid(number, 0, 0, new byte[8]), $"{Domain}-{1000 + number}", name, $"{login}@example.invalid", "Prove", enabled),
            roles);
}
