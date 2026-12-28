using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Runtime.Versioning;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;

namespace ToolsInventory.Infrastructure.Ldap;

/// <summary>
/// Reads Active Directory with the identity of the service, signed and encrypted (SEC-12). It only searches: nothing is
/// ever written. tests/Directory tries it against an invented domain; the real one is still to be tried (TODO-HW.md, HW-6).
/// </summary>
public sealed class ActiveDirectory : IGroupDirectory, IPeopleDirectory
{
    private const int AccountDisabled = 2;
    private const int PeoplePerRequest = 50;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    // The only attributes that are read (brief §5.5).
    private static readonly string[] GroupAttributes = ["objectSid", "sAMAccountName"];
    private static readonly string[] PersonAttributes = ["objectGUID", "objectSid", "displayName", "sAMAccountName", "mail", "department", "userAccountControl"];

    private readonly IDirectoryHost _host;
    private int _running;

    [SupportedOSPlatform("windows")]
    public ActiveDirectory()
        : this(new WindowsHost())
    {
    }

    internal ActiveDirectory(IDirectoryHost host) => _host = host;

    /// <summary>For a whole request. The library has a time limit for each part of it but not for the sign-in, which can last four minutes.</summary>
    internal TimeSpan Limit { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// For everybody together, those already left to themselves included: their thread lasts as long as the sign-in. A domain controller
    /// that works answers in a moment and never gets near it; with one that hangs, whoever comes next is told at once.
    /// </summary>
    internal int Together { get; init; } = 20;

    public async Task<IReadOnlyList<DirectoryGroup>> SearchGroupsAsync(string text, CancellationToken cancellationToken)
    {
        var value = LdapFilter.Escape(text);
        // Security groups only: distribution lists are never in a Windows ticket.
        var filter = $"(&(objectCategory=group)(groupType:1.2.840.113556.1.4.803:=2147483648)(|(cn=*{value}*)(sAMAccountName=*{value}*)))";
        return [.. (await SearchAsync(filter, GroupAttributes, DirectorySearch.MaximumResults, ToGroup, cancellationToken)).OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<DirectoryGroup?> FindGroupAsync(string sid, CancellationToken cancellationToken) =>
        SidFilter(sid) is { } filter && await SearchAsync($"(&(objectCategory=group){filter})", GroupAttributes, 1, ToGroup, cancellationToken) is [var found, ..]
            ? found
            : null;

    public Task PingAsync(CancellationToken cancellationToken) => RunAsync(connection => NamingContext(connection), cancellationToken);

    public async Task<IReadOnlyList<DirectoryPerson>> SearchAsync(string text, CancellationToken cancellationToken)
    {
        var value = LdapFilter.Escape(text);
        var filter = $"(&(objectCategory=person)(objectClass=user)(!(userAccountControl:1.2.840.113556.1.4.803:={AccountDisabled}))(|(displayName=*{value}*)(sAMAccountName={value}*)(mail={value}*)))";
        return [.. (await SearchAsync(filter, PersonAttributes, DirectorySearch.MaximumResults, ToPerson, cancellationToken)).OrderBy(p => p.DisplayName, StringComparer.CurrentCultureIgnoreCase)];
    }

    public async Task<DirectoryPerson?> FindBySidAsync(string sid, CancellationToken cancellationToken) =>
        SidFilter(sid) is { } filter && await SearchAsync($"(&(objectCategory=person)(objectClass=user){filter})", PersonAttributes, 1, ToPerson, cancellationToken) is [var found, ..]
            ? found
            : null;

    public async Task<DirectoryPerson?> FindByLoginAsync(string login, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(login);
        return LdapFilter.ForLogin(login, _host.ShortDomain, _host.Domain) is { } filter
            && await SearchAsync($"(&(objectCategory=person)(objectClass=user){filter})", PersonAttributes, 1, ToPerson, cancellationToken) is [var found, ..]
            ? found
            : null;
    }

    public async Task<IReadOnlyList<DirectoryPerson>> FindAsync(IReadOnlyCollection<Guid> objectGuids, CancellationToken cancellationToken)
    {
        var people = new List<DirectoryPerson>();
        foreach (var some in objectGuids.Chunk(PeoplePerRequest))
        {
            var any = string.Concat(some.Select(id => $"(objectGUID={LdapFilter.Escape(id.ToByteArray())})"));
            people.AddRange(await SearchAsync($"(&(objectCategory=person)(objectClass=user)(|{any}))", PersonAttributes, PeoplePerRequest, ToPerson, cancellationToken));
        }

        return people;
    }

    private string? SidFilter(string sid) => _host.SidBytes(sid) is { } bytes ? $"(objectSid={LdapFilter.Escape(bytes)})" : null;

    private DirectoryGroup ToGroup(SearchResultEntry entry) => new(Sid(entry), Text(entry, "sAMAccountName")!);

    internal DirectoryPerson ToPerson(SearchResultEntry entry) => new(
        new Guid(Bytes(entry, "objectGUID")), Sid(entry), Text(entry, "displayName") ?? Text(entry, "sAMAccountName")!, Text(entry, "mail"), Text(entry, "department"),
        // Some domains hide it from ordinary accounts: nobody may be taken for enabled without knowing.
        (int.Parse(Text(entry, "userAccountControl") ?? throw new DirectoryUnavailableException("The service account may not read userAccountControl."), CultureInfo.InvariantCulture) & AccountDisabled) == 0);

    private string Sid(SearchResultEntry entry) => _host.SidText(Bytes(entry, "objectSid"));

    private static byte[] Bytes(SearchResultEntry entry, string name) => (byte[])entry.Attributes[name].GetValues(typeof(byte[]))[0];

    private static string? Text(SearchResultEntry entry, string name) =>
        entry.Attributes[name]?.GetValues(typeof(string)) is [string value, ..] && value.Length > 0 ? value : null;

    private Task<List<T>> SearchAsync<T>(
        string filter, string[] attributes, int limit, Func<SearchResultEntry, T> convert, CancellationToken cancellationToken) =>
        RunAsync(connection =>
        {
            var request = new SearchRequest(NamingContext(connection), filter, SearchScope.Subtree, attributes) { SizeLimit = limit };
            SearchResponse response;
            try
            {
                response = (SearchResponse)connection.SendRequest(request, Timeout);
            }
            catch (DirectoryOperationException error) when (error.Response is SearchResponse { ResultCode: ResultCode.SizeLimitExceeded } partial)
            {
                response = partial; // More results than shown: the user refines the search.
            }

            return response.Entries.Cast<SearchResultEntry>().Select(convert).ToList();
        }, cancellationToken);

    private static string NamingContext(LdapConnection connection)
    {
        var response = (SearchResponse)connection.SendRequest(
            new SearchRequest(null, "(objectClass=*)", SearchScope.Base, "defaultNamingContext"), Timeout);
        return Text(response.Entries[0], "defaultNamingContext")!;
    }

    private async Task<T> RunAsync<T>(Func<LdapConnection, T> work, CancellationToken cancellationToken)
    {
        var domain = _host.Domain;
        if (domain.Length == 0)
        {
            throw new DirectoryUnavailableException("This server is not in a domain.");
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (Interlocked.Increment(ref _running) > Together)
        {
            Interlocked.Decrement(ref _running);
            throw new DirectoryUnavailableException("Active Directory does not answer: too many requests are still waiting for it.");
        }

        try
        {
            // The library has no asynchronous API. A thread of its own: with a domain controller that hangs, those of the site would run out.
            // It is not cancelled before it starts, because it is what gives the place back.
            return await Task.Factory.StartNew(() =>
            {
                try
                {
                    using var connection = new LdapConnection(new LdapDirectoryIdentifier(domain, _host.Port)) { AuthType = AuthType.Kerberos, Timeout = Timeout };
                    connection.SessionOptions.ProtocolVersion = 3;
                    _host.Protect(connection.SessionOptions);
                    connection.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
                    connection.Bind();
                    return work(connection);
                }
                finally
                {
                    Interlocked.Decrement(ref _running);
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).WaitAsync(Limit, cancellationToken);
        }
        catch (Exception error) when (error is LdapException or DirectoryException or TimeoutException)
        {
            throw new DirectoryUnavailableException("Active Directory does not answer.", error);
        }
    }
}
