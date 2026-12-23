using System.Security.Cryptography;
using Microsoft.EntityFrameworkCore;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

[Trait("Req", "FR-021")]
public class DocumentStoreTests
{
    private const int Size = 25 * 1024 * 1024;

    [Fact]
    public async Task A_document_of_25_MB_comes_back_identical()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await InventoryDatabase.CreateAsync(SyntheticInventory.Create(instruments: 20, calibrations: 20), token);
        var content = RandomNumberGenerator.GetBytes(Size);
        var hash = SHA256.HashData(content);
        await using var db = database.NewContext();
        var store = new SqlDocumentStore(db);

        await TestCaller.UnitOfWork(db, AppRole.Operator).RunAsync(
            Operation.RecordCalibration, t => store.AddAsync(Document(1, hash), new MemoryStream(content), t), token);

        using var hashing = SHA256.Create();
        await using (var sink = new CryptoStream(Stream.Null, hashing, CryptoStreamMode.Write))
        {
            Assert.True(await store.CopyToAsync(1, 1, sink, token));
        }

        Assert.Equal(hash, hashing.Hash);
        Assert.False(await store.CopyToAsync(2, 1, Stream.Null, token));
        Assert.False(await store.CopyToAsync(1, 2, Stream.Null, token));

        var audit = await db.AuditEntries.SingleAsync(e => e.Entity == nameof(CalibrationDocument), token);
        Assert.Equal("1/1", audit.EntityId);
        Assert.Contains(Convert.ToHexStringLower(hash), audit.After!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_write_leaves_no_document()
    {
        var token = TestContext.Current.CancellationToken;
        await using var database = await InventoryDatabase.CreateAsync(SyntheticInventory.Create(instruments: 20, calibrations: 20), token);
        await using var db = database.NewContext();
        var store = new SqlDocumentStore(db);

        await Assert.ThrowsAsync<TimeoutException>(() => TestCaller.UnitOfWork(db, AppRole.Operator).RunAsync(
            Operation.RecordCalibration,
            async t =>
            {
                await store.AddAsync(Document(1, new byte[32]), new MemoryStream(new byte[1000]), t);
                throw new TimeoutException();
            },
            token));

        Assert.False(await store.CopyToAsync(1, 1, Stream.Null, token));
    }

    [Fact]
    public async Task Outside_a_unit_of_work_nothing_is_stored()
    {
        var token = TestContext.Current.CancellationToken;
        await using var db = new InventoryDbContext(InventoryDbContext.OptionsFor(TestDatabase.ServerConnectionString));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => new SqlDocumentStore(db).AddAsync(Document(1, new byte[32]), Stream.Null, token));
    }

    private static CalibrationDocument Document(int calibrationId, byte[] hash) => new()
    {
        CalibrationId = calibrationId,
        Number = 1,
        FileName = "taratura.pdf",
        ContentType = "application/pdf",
        Size = Size,
        Sha256 = hash,
    };
}
