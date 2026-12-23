using System.DirectoryServices.Protocols;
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
public sealed class ActiveDirectory : IGroupDirectory
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public Task<IReadOnlyList<DirectoryGroup>> SearchGroupsAsync(string text, CancellationToken cancellationToken)
    {
        var value = LdapFilter.Escape(text);
        // Security groups only: distribution lists are never in a Windows ticket.
        return SearchAsync(
            $"(&(objectCategory=group)(groupType:1.2.840.113556.1.4.803:=2147483648)(|(cn=*{value}*)(sAMAccountName=*{value}*)))",
            DirectorySearch.MaximumResults, cancellationToken);
    }

    public async Task<DirectoryGroup?> FindGroupAsync(string sid, CancellationToken cancellationToken)
    {
        SecurityIdentifier identifier;
        try
        {
            identifier = new SecurityIdentifier(sid);
        }
        catch (ArgumentException)
        {
            return null;
        }

        var bytes = new byte[identifier.BinaryLength];
        identifier.GetBinaryForm(bytes, 0);
        return await SearchAsync($"(&(objectCategory=group)(objectSid={LdapFilter.Escape(bytes)}))", 1, cancellationToken) is [var found, ..] ? found : null;
    }

    public Task PingAsync(CancellationToken cancellationToken) => RunAsync(connection => NamingContext(connection), cancellationToken);

    private static Task<IReadOnlyList<DirectoryGroup>> SearchAsync(string filter, int limit, CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<DirectoryGroup>>(connection =>
        {
            var request = new SearchRequest(NamingContext(connection), filter, SearchScope.Subtree, "objectSid", "sAMAccountName", "cn") { SizeLimit = limit };
            SearchResponse response;
            try
            {
                response = (SearchResponse)connection.SendRequest(request, Timeout);
            }
            catch (DirectoryOperationException error) when (error.Response is SearchResponse { ResultCode: ResultCode.SizeLimitExceeded } partial)
            {
                response = partial; // More results than shown: the user refines the search.
            }

            return
            [
                .. response.Entries.Cast<SearchResultEntry>()
                    .Select(e => new DirectoryGroup(
                        new SecurityIdentifier((byte[])e.Attributes["objectSid"].GetValues(typeof(byte[]))[0], 0).Value,
                        (string)e.Attributes["sAMAccountName"].GetValues(typeof(string))[0]))
                    .OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase),
            ];
        }, cancellationToken);

    private static string NamingContext(LdapConnection connection)
    {
        var response = (SearchResponse)connection.SendRequest(
            new SearchRequest(null, "(objectClass=*)", SearchScope.Base, "defaultNamingContext"), Timeout);
        return (string)response.Entries[0].Attributes["defaultNamingContext"].GetValues(typeof(string))[0];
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
