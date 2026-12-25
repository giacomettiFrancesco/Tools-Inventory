using System.Globalization;
using System.Text;

namespace ToolsInventory.DevAuth;

/// <summary>
/// An invented archive that looks like a real one, to show the application to people: written in the format of the import, so
/// the same files serve this machine and a trial server. Always the same, apart from the dates, which follow today.
/// </summary>
public static class DemoHistory
{
    private const int Seed = 20261224;
    private const int DueSoonDays = 30;

    /// <summary>The last ones only, as in an office that started to scan them some years ago.</summary>
    private const int CertificatesEach = 2;

    private sealed record Kind(string Prefix, string Type, string Description, string[] Sizes, string Range, string Resolution, int? Interval, int Count);

    private static readonly Kind[] Kinds =
    [
        new("CAL", "Calibro", "Calibro a corsoio {0} mm", ["150", "200", "300"], "0-{0} mm", "0,02 mm", 12, 62),
        new("MIC", "Micrometro", "Micrometro per esterni {0} mm", ["0-25", "25-50", "50-75"], "{0} mm", "0,001 mm", 12, 48),
        new("CMP", "Comparatore", "Comparatore centesimale {0} mm", ["10", "30"], "0-{0} mm", "0,01 mm", 12, 36),
        new("ALE", "Alesametro", "Alesametro {0} mm", ["18-35", "35-60", "50-150"], "{0} mm", "0,001 mm", 12, 22),
        new("CHI", "Chiave dinamometrica", "Chiave dinamometrica {0} Nm", ["5-25", "20-100", "40-200"], "{0} Nm", "1 Nm", 12, 40),
        new("MAN", "Manometro", "Manometro {0} bar", ["10", "16", "250"], "0-{0} bar", "0,1 bar", 12, 38),
        new("TER", "Termometro", "Termometro digitale a sonda {0} °C", ["200", "300"], "-50-{0} °C", "0,1 °C", 24, 18),
        new("BIL", "Bilancia", "Bilancia da banco {0} kg", ["6", "15", "30"], "0-{0} kg", "1 g", 12, 16),
        new("MUL", "Multimetro", "Multimetro digitale {0} V", ["600", "1000"], "0-{0} V", "0,1 mV", 24, 20),
        new("BLO", "Blocchetti di riscontro", "Serie di blocchetti di riscontro, {0} pezzi", ["47", "87"], "1-100 mm", "0,001 mm", 36, 8),
        new("LIV", "Livella", "Livella da officina {0} mm", ["200", "300"], "", "0,05 mm/m", null, 12),
    ];

    private static readonly string[] Makers = ["Alfa Misure", "Beta Strumenti", "Gamma & Figli", "Delta Metrologia"];
    private static readonly string[] Departments = ["Officina meccanica", "Montaggio", "Collaudo", "Qualità", "Manutenzione"];
    private static readonly string[] Locations = ["Armadio A1", "Armadio A2", "Armadio B1", "Banco 3", "Banco 7", "Sala metrologica", "Magazzino utensili"];
    private static readonly string[] Operators = ["S. Galli", "L. Moretti", "D. Costa"];
    private static readonly string[] Notes = ["Conservare all'asciutto", "Usare solo in sala metrologica", "Custodia da sostituire"];

    /// <summary>The usual interval of a type, for the lists of values. Null: it is not calibrated.</summary>
    public static int? IntervalOf(string type) => Kinds.FirstOrDefault(k => k.Type == type)?.Interval;

    /// <param name="folder">Created if it is not there. Only the files of the demonstration are written again.</param>
    /// <param name="today">The day of the demonstration: due dates are around it.</param>
    /// <param name="withPeople">Without a directory that knows these people the import would stop.</param>
    public static void Write(string folder, DateOnly today, bool withPeople)
    {
        ArgumentException.ThrowIfNullOrEmpty(folder);
        Directory.CreateDirectory(Path.Combine(folder, "files"));

        // A seeded Random is reproducible, which is the point here: nothing in this class is a secret.
#pragma warning disable CA5394
        var random = new Random(Seed);
        string[] people = ["gestore", "operatore", .. SimulatedDirectory.DemoLogins];
        List<string> instruments = ["legacy_id;code;description;type;manufacturer;model;serial;range;resolution;department;location;interval_months;condition;condition_since;condition_note;loan_to;loan_return;responsible_login;notes"];
        List<(DateOnly Date, int Instrument, string Code, string Description, bool Good, DateOnly? Due, bool WithFile)> calibrations = [];
        var id = 0;
        foreach (var kind in Kinds)
        {
            for (var n = 1; n <= kind.Count; n++)
            {
                id++;
                var size = kind.Sizes[random.Next(kind.Sizes.Length)];
                var code = string.Create(CultureInfo.InvariantCulture, $"{kind.Prefix}-{n:000}");
                var description = string.Format(CultureInfo.InvariantCulture, kind.Description, size);
                var chance = random.Next(100);
                var (condition, since, note, expected) = chance switch
                {
                    < 3 => ("retired", today.AddDays(-random.Next(60, 700)), "Usura oltre i limiti", null),
                    < 5 => ("out_of_service", today.AddDays(-random.Next(5, 90)), "In attesa di ricambio", null),
                    < 9 => ("in_calibration", today.AddDays(-random.Next(2, 20)), "Al laboratorio esterno", null),
                    < 13 => ("on_loan", today.AddDays(-random.Next(12, 40)), "Con custodia", today.AddDays(random.Next(-6, 40))), // Some should already be back.
                    < 14 => ("untraceable", today.AddDays(-random.Next(10, 60)), "Non trovato all'ultimo inventario", null),
                    _ => ("in_use", (DateOnly?)null, "", (DateOnly?)null),
                };
                instruments.Add(Line(
                    id, code, description, kind.Type, Makers[random.Next(Makers.Length)], $"{kind.Prefix[0]}{random.Next(10, 99)}", $"SN{random.Next(100_000, 999_999)}",
                    string.Format(CultureInfo.InvariantCulture, kind.Range, size), kind.Resolution, Departments[random.Next(Departments.Length)], Locations[random.Next(Locations.Length)],
                    kind.Interval, condition, since, note, expected is null ? "" : "Cantiere Nord", expected, withPeople && random.Next(12) != 0 ? people[random.Next(people.Length)] : "", random.Next(6) == 0 ? Notes[random.Next(Notes.Length)] : ""));

                // Not all of them have been calibrated: some are new, some do not need it.
                if (kind.Interval is not { } months || random.Next(100) < 3)
                {
                    continue;
                }

                var due = random.Next(100) switch
                {
                    < 6 => today.AddDays(-random.Next(1, 75)),
                    < 17 => today.AddDays(random.Next(0, DueSoonDays + 1)),
                    _ => today.AddDays(random.Next(DueSoonDays + 1, months * 30)),
                };
                // Up to day 28 adding months never needs the correction of the end of a month.
                var last = new DateOnly(due.Year, due.Month, Math.Min(due.Day, 28)).AddMonths(-months);
                last = last > today ? today : last;
                var bad = random.Next(100) < 3;
                for (var back = random.Next(1, 6); back >= 0; back--)
                {
                    var date = last.AddMonths(-months * back);
                    var good = back > 0 || !bad;
                    calibrations.Add((date, id, code, description, good, good ? date.AddMonths(months) : null, back < CertificatesEach));
                }
            }
        }

        // Numbers grow with the dates, as when somebody writes them one after the other.
        List<string> rows = ["legacy_id;instrument_legacy_id;number;date;in_tolerance;suitable;operator_name;notes;due_date"];
        List<string> documents = ["calibration_legacy_id;relative_path;original_name"];
        var number = 1_000;
        foreach (var item in calibrations.OrderBy(c => c.Date).ThenBy(c => c.Instrument))
        {
            number++;
            var who = Operators[random.Next(Operators.Length)];
            rows.Add(Line(number, item.Instrument, number, item.Date, item.Good, item.Good, who, item.Good ? "" : "Errore oltre la tolleranza su due punti", item.Due));
            if (item.WithFile)
            {
                var year = item.Date.Year.ToString(CultureInfo.InvariantCulture);
                Directory.CreateDirectory(Path.Combine(folder, "files", year));
                File.WriteAllBytes(Path.Combine(folder, "files", year, $"{number}.pdf"), Certificate(number, item.Code, item.Description, item.Date, item.Good, who, random));
                documents.Add(Line(number, $"{year}/{number}.pdf", $"Certificato {number} {item.Code}.pdf"));
            }
        }
#pragma warning restore CA5394

        File.WriteAllText(Path.Combine(folder, "manifest.json"), "{ \"version\": 1 }\n");
        File.WriteAllLines(Path.Combine(folder, "instruments.csv"), instruments);
        File.WriteAllLines(Path.Combine(folder, "calibrations.csv"), rows);
        File.WriteAllLines(Path.Combine(folder, "documents.csv"), documents);
    }

    private static string Line(params object?[] values) => string.Join(';', values.Select(value => value switch
    {
        null => "",
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        bool yes => yes ? "true" : "false",
        string text when text.Contains(';', StringComparison.Ordinal) || text.StartsWith('"') => $"\"{text.Replace("\"", "\"\"", StringComparison.Ordinal)}\"",
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    }));

#pragma warning disable CA5394 // Invented measures.
    private static byte[] Certificate(int number, string code, string description, DateOnly date, bool good, string who, Random random)
    {
        var content = new StringBuilder();
        void Text(int x, int y, int size, string text, bool bold = false) => content.Append(CultureInfo.InvariantCulture, $"BT /F{(bold ? 2 : 1)} {size} Tf {x} {y} Td ({Escape(text)}) Tj ET\n");
        void Rule(int y) => content.Append(CultureInfo.InvariantCulture, $"0.7 w 60 {y} m 535 {y} l S\n");

        Text(60, 780, 20, "Certificato di taratura", bold: true);
        Text(60, 758, 10, "DOCUMENTO DIMOSTRATIVO - dati inventati, senza alcun valore");
        Rule(745);
        var y = 715;
        foreach (var (label, value) in new[] { ("Numero", number.ToString(CultureInfo.InvariantCulture)), ("Strumento", code), ("Descrizione", description), ("Data", date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture)), ("Operatore", who) })
        {
            Text(60, y, 11, label, bold: true);
            Text(180, y, 11, value);
            y -= 22;
        }

        Rule(y);
        y -= 25;
        Text(60, y, 11, "Punto", bold: true);
        Text(180, y, 11, "Errore rilevato", bold: true);
        Text(320, y, 11, "Errore ammesso", bold: true);
        for (var point = 1; point <= 5; point++)
        {
            y -= 20;
            var error = !good && point is 3 or 4 ? random.Next(31, 60) : random.Next(0, 25);
            Text(60, y, 11, $"{point * 20}%");
            Text(180, y, 11, $"0,0{error:00}");
            Text(320, y, 11, "0,030");
        }

        y -= 20;
        Rule(y);
        Text(60, y - 30, 13, good ? "Esito: in tolleranza. Strumento idoneo." : "Esito: fuori tolleranza. Strumento non idoneo.", bold: true);

        // Written by hand: a library only for five invented lines would weigh more than they do.
        string[] objects =
        [
            "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R /F2 6 0 R >> >> >>",
            $"<< /Length {content.Length} >>\nstream\n{content}endstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>",
        ];
        var file = new StringBuilder("%PDF-1.4\n");
        var places = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            places.Add(file.Length);
            file.Append(CultureInfo.InvariantCulture, $"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }

        var table = file.Length;
        file.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        places.ForEach(place => file.Append(CultureInfo.InvariantCulture, $"{place:0000000000} 00000 n \n"));
        file.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{table}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(file.ToString()); // One byte for each character: the places above stay true.
    }
#pragma warning restore CA5394

    private static string Escape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("(", "\\(", StringComparison.Ordinal).Replace(")", "\\)", StringComparison.Ordinal);
}
