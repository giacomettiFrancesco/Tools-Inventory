using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Infrastructure.Persistence;

namespace ToolsInventory.Infrastructure.Mail;

/// <summary>Who can use the keys of the mail password (Allegato C.1).</summary>
/// <param name="GroupSid">Domain group with the two service accounts, so another server of the domain can read them too.</param>
/// <param name="ThisMachine">Development and test environments, without a domain.</param>
public sealed record KeyProtection(string? GroupSid, bool ThisMachine)
{
    public static KeyProtection For(HostSettings host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return new KeyProtection(host.SecretsGroupSid, host.TestEnvironment);
    }

    public bool IsAvailable => OperatingSystem.IsWindowsVersionAtLeast(6, 2) && (GroupSid is not null || ThisMachine);
}

/// <summary>ASP.NET Core Data Protection with the keys in the database, never in clear: without a way to protect them nothing is saved.</summary>
public sealed class SecretProtector(InventoryDbContext db, ICaller caller, ServerIdentity server, KeyProtection protection, TimeProvider time) : ISecretProtector
{
    private static readonly TimeSpan KeyLifetime = TimeSpan.FromDays(365 * 100);
    private const string Purpose = "ToolsInventory.MailServer.Password.v1";

    public byte[] Protect(string secret)
    {
        if (!protection.IsAvailable)
        {
            throw new SecretUnavailableException("Su questo server la password non si può cifrare, quindi non viene salvata: indica con Setup il gruppo dei due account di servizio, oppure usa un server di posta che non chiede password.");
        }

        try
        {
            return Use(mayAddKeys: true, protector => protector.Protect(Encoding.UTF8.GetBytes(secret)));
        }
        catch (CryptographicException error)
        {
            throw new SecretUnavailableException("Windows non è riuscito a cifrare la password, quindi non è stata salvata. Controlla il gruppo dei due account di servizio indicato con Setup.", error);
        }
    }

    public string Unprotect(byte[] secret)
    {
        try
        {
            return Encoding.UTF8.GetString(Use(mayAddKeys: false, protector => protector.Unprotect(secret)));
        }
        catch (Exception error) when (error is CryptographicException or PlatformNotSupportedException or InvalidOperationException)
        {
            throw new SecretUnavailableException("La password salvata non è leggibile su questo server: scrivila di nuovo dalla pagina Posta.", error);
        }
    }

    private byte[] Use(bool mayAddKeys, Func<IDataProtector, byte[]> work)
    {
        var services = new ServiceCollection();
        // The library changes key every 90 days, and without a current one it does not even read. Here nothing would create
        // the next one: these keys protect one password, which is written again when somebody wants to change it.
        var builder = services.AddDataProtection().SetApplicationName("ToolsInventory").SetDefaultKeyLifetime(KeyLifetime);
        services.Configure<KeyManagementOptions>(o => o.XmlRepository = new Repository(db, caller, server, time));
        if (!mayAddKeys)
        {
            builder.DisableAutomaticKeyGeneration(); // The jobs can only read.
        }

        if (OperatingSystem.IsWindowsVersionAtLeast(6, 2))
        {
            _ = protection.GroupSid is { } sid
                ? builder.ProtectKeysWithDpapiNG($"SID={sid}", DpapiNGProtectionDescriptorFlags.None)
                : builder.ProtectKeysWithDpapi(protectToLocalMachine: true);
        }

        using var provider = services.BuildServiceProvider();
        return work(provider.GetRequiredService<IDataProtectionProvider>().CreateProtector(Purpose));
    }

    /// <summary>
    /// The library only knows synchronous calls. A context of its own, because the caller may have a transaction open; the
    /// guard is the usual one.
    /// </summary>
    private sealed class Repository(InventoryDbContext db, ICaller caller, ServerIdentity server, TimeProvider time) : IXmlRepository
    {
        public IReadOnlyCollection<XElement> GetAllElements()
        {
            using var own = Open();
            return [.. own.DataProtectionKeys.Select(k => k.Xml).ToList().Select(XElement.Parse)];
        }

        public void StoreElement(XElement element, string friendlyName)
        {
            using var own = Open();
            new UnitOfWork(own, caller, server, time).RunAsync(
                Operation.Administer,
                _ =>
                {
                    own.DataProtectionKeys.Add(new DataProtectionKey
                    {
                        FriendlyName = friendlyName,
                        Xml = element.ToString(SaveOptions.DisableFormatting),
                        CreatedAt = time.GetUtcNow().UtcDateTime,
                    });
                    return Task.CompletedTask;
                },
                CancellationToken.None).GetAwaiter().GetResult();
        }

        private InventoryDbContext Open() => new(InventoryDbContext.OptionsFor(
            db.Database.GetConnectionString() ?? throw new InvalidOperationException("The database is not configured.")));
    }
}
