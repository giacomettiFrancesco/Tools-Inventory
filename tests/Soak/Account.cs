using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;

namespace ToolsInventory.Soak;

internal enum Outcome
{
    /// <summary>Not answered, or answered with an error: it may be there or not, but never by halves.</summary>
    Unknown,

    /// <summary>The page of the instrument said "saved": it must be there, once.</summary>
    Confirmed,

    /// <summary>The page said that nothing has been saved: it must not be there.</summary>
    Refused,
}

internal sealed record Sent(Guid Request, int Instrument, int Number, DateOnly Date, bool Suitable, string Sid, IReadOnlyList<string> Hashes)
{
    public Outcome Outcome { get; set; }

    /// <summary>How many times the form has been sent before an answer.</summary>
    public int Attempts { get; set; }

    public bool Voided { get; set; }
}

/// <summary>What the people have been told, kept apart from the site and compared at the end with what is in the database.</summary>
internal sealed class Account(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    private readonly ConcurrentDictionary<Guid, Sent> _sent = new();
    private readonly ConcurrentQueue<Sent> _confirmed = new();
    private readonly Lock _writing = new();

    public ICollection<Sent> All => _sent.Values;

    public void Add(Sent sent) => _sent[sent.Request] = sent;

    public void Settle(Sent sent, Outcome outcome)
    {
        sent.Outcome = outcome;
        if (outcome == Outcome.Confirmed)
        {
            _confirmed.Enqueue(sent);
        }

        lock (_writing)
        {
            File.AppendAllText(file, JsonSerializer.Serialize(sent, Json) + "\n");
        }
    }

    public Sent? AnyConfirmed(Random random)
    {
        var known = _confirmed.Count;
        return known == 0 ? null : _confirmed.ElementAt(random.Next(Math.Max(0, known - 200), known));
    }

    /// <summary>Returns the differences: none is the only good answer.</summary>
    public async Task<(IReadOnlyList<string> Differences, IReadOnlyList<string> Figures)> CompareAsync(string connectionString)
    {
        var differences = new List<string>();
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        // The documents are measured again from their content, by the database and not by the site.
        var found = new Dictionary<Guid, (int Id, int Instrument, int Number, DateOnly Date, bool Suitable, string Sid, bool Voided, List<string> Hashes)>();
        await using (var command = new SqlCommand(
            """
            SELECT c.RequestId, c.Id, c.InstrumentId, c.Number, c.Date, c.Suitable, c.OperatorSid, IIF(v.CalibrationId IS NULL, 0, 1),
                HASHBYTES('SHA2_256', d.Content), d.Sha256, d.Size, DATALENGTH(d.Content)
            FROM app.Calibration c LEFT JOIN app.CalibrationDocument d ON d.CalibrationId = c.Id LEFT JOIN app.CalibrationVoid v ON v.CalibrationId = c.Id
            WHERE c.Origin = 1 ORDER BY c.Id, d.Number;
            """, connection)
        { CommandTimeout = 600 })
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                var request = reader.GetGuid(0);
                if (!found.TryGetValue(request, out var row))
                {
                    found[request] = row = (reader.GetInt32(1), reader.GetInt32(2), reader.GetInt32(3), DateOnly.FromDateTime(reader.GetDateTime(4)),
                        reader.GetBoolean(5), reader.GetString(6), reader.GetInt32(7) == 1, []);
                }
                else if (row.Id != reader.GetInt32(1))
                {
                    differences.Add($"{request}: recorded twice.");
                }

                if (await reader.IsDBNullAsync(8))
                {
                    differences.Add($"{request}: no document.");
                    continue;
                }

                var hash = Convert.ToHexString((byte[])reader[8]);
                if (hash != Convert.ToHexString((byte[])reader[9]) || reader.GetInt64(10) != reader.GetInt64(11))
                {
                    differences.Add($"{request}: a document is not the one described by its row.");
                }

                row.Hashes.Add(hash);
            }
        }

        foreach (var sent in _sent.Values)
        {
            if (!found.TryGetValue(sent.Request, out var row))
            {
                if (sent.Outcome == Outcome.Confirmed)
                {
                    differences.Add($"{sent.Request}: confirmed and LOST.");
                }

                continue;
            }

            if (sent.Outcome == Outcome.Refused)
            {
                differences.Add($"{sent.Request}: refused and yet recorded.");
            }

            if ((row.Instrument, row.Number, row.Date, row.Suitable, row.Sid) != (sent.Instrument, sent.Number, sent.Date, sent.Suitable, sent.Sid)
                || !row.Hashes.SequenceEqual(sent.Hashes))
            {
                differences.Add($"{sent.Request}: recorded with other data.");
            }

            if (sent.Voided && !row.Voided)
            {
                differences.Add($"{sent.Request}: its voiding was confirmed and is lost.");
            }
        }

        differences.AddRange(found.Keys.Where(k => !_sent.ContainsKey(k)).Select(k => $"{k}: recorded, but nobody has sent it."));
        foreach (var (what, statement) in ((string, string)[])
            [
                ("numbers used twice", "SELECT COUNT(*) FROM (SELECT Number FROM app.Calibration WHERE Number IS NOT NULL GROUP BY Number HAVING COUNT(*) > 1) x"),
                ("calibrations without exactly one entry in the audit", "SELECT COUNT(*) FROM app.Calibration c WHERE c.Origin = 1 AND 1 <> (SELECT COUNT(*) FROM audit.Entry e WHERE e.Entity = 'Calibration' AND e.EntityId = CAST(c.Id AS nvarchar(20)))"),
                ("documents without exactly one entry in the audit", "SELECT COUNT(*) FROM app.CalibrationDocument d WHERE 1 <> (SELECT COUNT(*) FROM audit.Entry e WHERE e.Entity = 'CalibrationDocument' AND e.EntityId = CONCAT(d.CalibrationId, '/', d.Number))"),
                ("entries in the audit about calibrations that do not exist", "SELECT COUNT(*) FROM audit.Entry e WHERE e.Entity = 'Calibration' AND NOT EXISTS (SELECT 1 FROM app.Calibration c WHERE CAST(c.Id AS nvarchar(20)) = e.EntityId)"),
                ("notices about calibrations that do not exist", "SELECT COUNT(*) FROM ops.OutboxMail m WHERE m.DedupKey LIKE 'not-suitable:calibration:%' AND NOT EXISTS (SELECT 1 FROM app.Calibration c WHERE m.DedupKey LIKE CONCAT('not-suitable:calibration:', c.Id, ':%'))"),
            ])
        {
            await using var command = new SqlCommand(statement, connection) { CommandTimeout = 600 };
            if (await command.ExecuteScalarAsync() is int count and > 0)
            {
                differences.Add($"{count} {what}.");
            }
        }

        var unknown = _sent.Values.Where(s => s.Outcome == Outcome.Unknown).ToList();
        return (differences,
            [
                string.Create(CultureInfo.InvariantCulture, $"forms sent: {_sent.Count}; confirmed {_sent.Values.Count(s => s.Outcome == Outcome.Confirmed)}, refused {_sent.Values.Count(s => s.Outcome == Outcome.Refused)}, given up without an answer {unknown.Count} (of which recorded {unknown.Count(u => found.ContainsKey(u.Request))})"),
                string.Create(CultureInfo.InvariantCulture, $"confirmed after more than one attempt: {_sent.Values.Count(s => s.Outcome == Outcome.Confirmed && s.Attempts > 1)}"),
                string.Create(CultureInfo.InvariantCulture, $"in the database: {found.Count} calibrations, {found.Values.Sum(f => f.Hashes.Count)} documents, {found.Values.Count(f => f.Voided)} voided"),
            ]);
    }

    public static string HashOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content));
}
