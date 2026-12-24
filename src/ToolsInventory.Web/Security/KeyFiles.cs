using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.Repositories;
using Microsoft.Extensions.Options;

namespace ToolsInventory.Web.Security;

/// <summary>
/// The keys of the forms, in files of this server that can be thrown away (DEC-002). The library stops at the first file it cannot
/// read: one left empty by a power cut would close every page with a form, also those that repair the installation, until somebody
/// deletes it by hand. Here that file is left aside, and if there is no other key a new one is made.
/// </summary>
public sealed partial class KeyFiles(DirectoryInfo directory, ILoggerFactory loggers) : FileSystemXmlRepository(directory, loggers), IConfigureOptions<KeyManagementOptions>
{
    private readonly ILogger _logger = loggers.CreateLogger<KeyFiles>();

    public void Configure(KeyManagementOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.XmlRepository = this;
    }

    public override IReadOnlyCollection<XElement> GetAllElements()
    {
        Directory.Create();
        var keys = new List<XElement>();
        foreach (var file in Directory.EnumerateFiles("*.xml"))
        {
            try
            {
                using var content = file.OpenRead();
                keys.Add(XElement.Load(content));
            }
            catch (Exception error) when (error is XmlException or IOException)
            {
                LogUnreadable(_logger, file.Name, error);
            }
        }

        return keys;
    }

    [LoggerMessage(LogLevel.Error, "The key {File} cannot be read and is not used. Forms already open will have to be opened again. If it is damaged, delete it.")]
    private static partial void LogUnreadable(ILogger logger, string file, Exception error);
}
