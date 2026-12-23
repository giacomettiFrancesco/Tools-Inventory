using Microsoft.AspNetCore.Mvc;
using ToolsInventory.Application.Export;

namespace ToolsInventory.Web;

/// <summary>Documents are written to a file that goes away by itself, and only then sent: an error never leaves half of one.</summary>
public static class FileResults
{
    public static FileStream NewTemporaryFile() => new(
        Path.Combine(Path.GetTempPath(), $"ti-{Path.GetRandomFileName()}"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 81_920,
        FileOptions.DeleteOnClose | FileOptions.Asynchronous);

    /// <summary>Always a download. The stream is closed, and the file removed, at the end of the response.</summary>
    public static FileStreamResult Download(FileStream file, ExportedFile document)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(document);
        file.Position = 0;
        return new FileStreamResult(file, document.ContentType) { FileDownloadName = document.Name };
    }
}
