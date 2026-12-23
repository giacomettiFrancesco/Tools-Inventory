using System.DirectoryServices.Protocols;
using System.Globalization;
using System.Net.NetworkInformation;
using System.Runtime.Versioning;
using System.Security.Principal;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;

namespace ToolsInventory.Infrastructure.Ldap;

/// <summary>
/// Reads Active Directory with the identity of the service, signed and encrypted (SEC-12). It only searches: nothing is
/// ever written. Not reachable from the development machine: to be tried in the domain (TODO-HW.md, HW-6).
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class ActiveDirectory : IGroupDirectory, IPeopleDirectory
{
    private const int AccountDisabled = 2;
    private const int PeoplePerRequest = 50;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    // The only attributes that are read (brief §5.5).
    private static readonly string[] GroupAttributes = ["objectSid", "sAMAccountName"];
    private static readonly string[] PersonAttributes = ["objectGUID", "objectSid", "displayName", "sAMAccountName", "mail", "department", "userAccountControl"];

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
        var (domain, name) = login.Split('\\', 2) is [var before, var after] ? (before, after) : (null, login);
        if (domain is not null && !domain.Equals(Environment.UserDomainName, StringComparison.OrdinalIgnoreCase))
        {
            return null; // The same name in another domain is another person.
        }

        var attribute = name.Contains('@', StringComparison.Ordinal) ? "userPrincipalName" : "sAMAccountName";
        return await SearchAsync(
            $"(&(objectCategory=person)(objectClass=user)({attribute}={LdapFilter.Escape(name)}))", PersonAttributes, 1, ToPerson, cancellationToken) is [var found, ..]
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

    private static string? SidFilter(string sid)
    {
        try
        {
            var identifier = new SecurityIdentifier(sid);
            var bytes = new byte[identifier.BinaryLength];
            identifier.GetBinaryForm(bytes, 0);
            return $"(objectSid={LdapFilter.Escape(bytes)})";
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static DirectoryGroup ToGroup(SearchResultEntry entry) => new(Sid(entry), Text(entry, "sAMAccountName")!);

    private static DirectoryPerson ToPerson(SearchResultEntry entry) => new(
        new Guid(Bytes(entry, "objectGUID")), Sid(entry), Text(entry, "displayName") ?? Text(entry, "sAMAccountName")!, Text(entry, "mail"), Text(entry, "department"),
        (int.Parse(Text(entry, "userAccountControl") ?? "0", CultureInfo.InvariantCulture) & AccountDisabled) == 0);

    private static string Sid(SearchResultEntry entry) => new SecurityIdentifier(Bytes(entry, "objectSid"), 0).Value;

    private static byte[] Bytes(SearchResultEntry entry, string name) => (byte[])entry.Attributes[name].GetValues(typeof(byte[]))[0];

    private static string? Text(SearchResultEntry entry, string name) =>
        entry.Attributes[name]?.GetValues(typeof(string)) is [string value, ..] && value.Length > 0 ? value : null;

    private static Task<List<T>> SearchAsync<T>(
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

    private static async Task<T> RunAsync<T>(Func<LdapConnection, T> work, CancellationToken cancellationToken)
    {
        var domain = IPGlobalProperties.GetIPGlobalProperties().DomainName;
        if (domain.Length == 0)
        {
            throw new DirectoryUnavailableException("This server is not in a domain.");
        }

        try
        {
            // The library has no asynchronous API: the request leaves its thread while it waits.
            return await Task.Run(() =>
            {
                using var connection = new LdapConnection(new LdapDirectoryIdentifier(domain)) { AuthType = AuthType.Kerberos, Timeout = Timeout };
                connection.SessionOptions.ProtocolVersion = 3;
                connection.SessionOptions.Signing = true;
                connection.SessionOptions.Sealing = true;
                connection.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
                connection.Bind();
                return work(connection);
            }, cancellationToken);
        }
        catch (Exception error) when (error is LdapException or DirectoryException)
        {
            throw new DirectoryUnavailableException("Active Directory does not answer.", error);
        }
    }
}
