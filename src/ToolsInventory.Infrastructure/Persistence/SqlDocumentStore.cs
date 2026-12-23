using System.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using ToolsInventory.Application;
using ToolsInventory.Domain.Calibrations;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>
/// Streams documents with ADO.NET, because EF Core would load them in memory. It shares connection and
/// transaction with the DbContext, so a calibration and its documents are saved together or not at all.
/// </summary>
public sealed class SqlDocumentStore(InventoryDbContext db) : IDocumentStore
{
    private const int BufferSize = 81_920;

    // A slow network must not cut a large document.
    private const int TimeoutSeconds = 300;

    public async Task AddAsync(CalibrationDocument document, Stream content, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(content);
        // Inside a unit of work there is always a transaction, already checked by the guard.
        var transaction = (db.Scope is null ? null : db.Database.CurrentTransaction?.GetDbTransaction() as SqlTransaction)
            ?? throw new InvalidOperationException("A document can only be stored through IUnitOfWork.");

        await using var command = new SqlCommand(
            """
            INSERT INTO app.CalibrationDocument (CalibrationId, Number, FileName, ContentType, Size, Sha256, Content)
            VALUES (@id, @number, @fileName, @contentType, @size, @sha256, @content);
            """,
            (SqlConnection)db.Database.GetDbConnection(),
            transaction)
        { CommandTimeout = TimeoutSeconds };
        command.Parameters.Add("@id", SqlDbType.Int).Value = document.CalibrationId;
        command.Parameters.Add("@number", SqlDbType.Int).Value = document.Number;
        command.Parameters.Add("@fileName", SqlDbType.NVarChar, 260).Value = document.FileName;
        command.Parameters.Add("@contentType", SqlDbType.NVarChar, 100).Value = document.ContentType;
        command.Parameters.Add("@size", SqlDbType.BigInt).Value = document.Size;
        command.Parameters.Add("@sha256", SqlDbType.Binary, 32).Value = document.Sha256;
        command.Parameters.Add("@content", SqlDbType.VarBinary, -1).Value = content;
        await command.ExecuteNonQueryAsync(cancellationToken);
        db.AuditEntries.Add(AuditTrail.ForDocument(document, db.Scope!));
    }

    public async Task<bool> CopyToAsync(int calibrationId, int number, Stream destination, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(destination);
        await db.Database.OpenConnectionAsync(cancellationToken);
        try
        {
            await using var command = new SqlCommand(
                "SELECT Content FROM app.CalibrationDocument WHERE CalibrationId = @id AND Number = @number;",
                (SqlConnection)db.Database.GetDbConnection(),
                db.Database.CurrentTransaction?.GetDbTransaction() as SqlTransaction)
            { CommandTimeout = TimeoutSeconds };
            command.Parameters.Add("@id", SqlDbType.Int).Value = calibrationId;
            command.Parameters.Add("@number", SqlDbType.Int).Value = number;

            await using var reader = await command.ExecuteReaderAsync(
                CommandBehavior.SequentialAccess | CommandBehavior.SingleRow, cancellationToken);
            if (!await reader.ReadAsync(cancellationToken))
            {
                return false;
            }

            await using var content = reader.GetStream(0);
            await content.CopyToAsync(destination, BufferSize, cancellationToken);
            return true;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
