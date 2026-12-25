using System.Globalization;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Import;

/// <summary>What can be imported and everything that is wrong. Rows with a blocking problem are not in the lists.</summary>
/// <param name="Facts">What the archive already has.</param>
/// <param name="Instruments">Instruments.</param>
/// <param name="Calibrations">Calibrations.</param>
/// <param name="Documents">Documents.</param>
/// <param name="DocumentsLeftOut">Rows of documents without mistakes that are not imported, each with its warning.</param>
/// <param name="People">Responsible people found in the directory, by login.</param>
/// <param name="Problems">Everything that is wrong.</param>
public sealed record ImportPlan(
    ImportFacts Facts, IReadOnlyList<LegacyInstrument> Instruments, IReadOnlyList<LegacyCalibration> Calibrations, IReadOnlyList<LegacyDocument> Documents,
    int DocumentsLeftOut, IReadOnlyDictionary<string, DirectoryPerson> People, IReadOnlyList<ImportProblem> Problems)
{
    public bool IsBlocked => Problems.Any(p => p.IsBlocking);
}

/// <summary>
/// Reads the whole folder and checks every row, without stopping at the first mistake and without writing anything: whoever
/// prepares the files corrects them all together (FR-050).
/// </summary>
public sealed class ImportAnalysis(ILegacySource source, IImportStore store, IPeopleDirectory? directory, DateOnly today)
{
    private const int LegacyIdMaximumLength = 100;
    private const int PersonMaximumLength = 200;
    private const int SuspiciousGap = 1_000;
    private static readonly DateOnly Oldest = new(1950, 1, 1);

    /// <summary>What the archive compares: two of these that are equal there must be found now, not by a failed import.</summary>
    private static readonly string[] Compared = ["legacy_id", "code", "type", "department", "location", "instrument_legacy_id", "calibration_legacy_id"];

    private readonly List<ImportProblem> _problems = [];

    public async Task<ImportPlan> RunAsync(CancellationToken cancellationToken)
    {
        if (source.ReadVersion(_problems) is { } version && version != LegacyFormat.Version)
        {
            _problems.Add(new ImportProblem("manifest.json", null, null, true, $"Versione {version} del formato: questo programma legge la {LegacyFormat.Version}."));
        }

        List<LegacyLine> instrumentLines = [.. source.Read(LegacyFormat.InstrumentsFile, LegacyFormat.InstrumentColumns, _problems)];
        List<LegacyLine> calibrationLines = [.. source.Read(LegacyFormat.CalibrationsFile, LegacyFormat.CalibrationColumns, _problems)];
        List<LegacyLine> documentLines = [.. source.Read(LegacyFormat.DocumentsFile, LegacyFormat.DocumentColumns, _problems)];
        var texts = instrumentLines.Concat(calibrationLines).Concat(documentLines).SelectMany(l => Compared.Where(l.Values.ContainsKey).Select(c => l.Values[c]));
        var facts = await store.ReadFactsAsync(texts, cancellationToken);

        var instruments = ReadInstruments(instrumentLines, facts);
        var calibrations = ReadCalibrations(calibrationLines, facts, instruments);
        var (documents, leftOut) = await ReadDocumentsAsync(documentLines, facts, calibrations, cancellationToken);
        var people = await FindPeopleAsync(instruments, cancellationToken);
        return new ImportPlan(facts, instruments, calibrations, documents, leftOut, people, _problems);
    }

    private List<LegacyInstrument> ReadInstruments(List<LegacyLine> lines, ImportFacts facts)
    {
        const string file = LegacyFormat.InstrumentsFile;
        var found = new List<LegacyInstrument>();
        var (ids, codes) = (new Dictionary<string, (int Line, string Text)>(facts.SameText), new Dictionary<string, (int Line, string Text)>(facts.SameText));
        foreach (var line in lines)
        {
            var row = new Row(file, line, _problems);
            var id = row.Text("legacy_id", LegacyIdMaximumLength, required: true);
            var code = row.Text("code", Instrument.CodeMaximumLength, required: true);
            row.Unique("legacy_id", id, ids);
            row.Unique("code", code, codes);
            if (code is not null && facts.Codes.TryGetValue(code, out var owner) && !facts.SameText.Equals(owner, id))
            {
                row.Block("code", $"Il codice {code} è già usato nell'archivio da uno strumento che non viene da questa riga.");
            }

            var condition = row.OneOf("condition", ("in_use", InstrumentCondition.InUse), ("in_calibration", InstrumentCondition.InCalibration), ("on_loan", InstrumentCondition.OnLoan),
                ("untraceable", InstrumentCondition.Untraceable), ("out_of_service", InstrumentCondition.OutOfService), ("retired", InstrumentCondition.Retired));
            var note = row.Text("condition_note", Instrument.ConditionNoteMaximumLength);
            var (borrower, back) = Loan(row, condition, note);
            var instrument = new LegacyInstrument
            {
                Line = line.Number,
                LegacyId = id ?? "",
                Code = code ?? "",
                Description = row.Text("description", Instrument.DescriptionMaximumLength, required: true) ?? "",
                Type = row.Text("type", Department.NameMaximumLength, required: true) ?? "",
                Manufacturer = row.Text("manufacturer", Instrument.NameMaximumLength),
                Model = row.Text("model", Instrument.NameMaximumLength),
                Serial = row.Text("serial", Instrument.NameMaximumLength),
                Range = row.Text("range", Instrument.DescriptionMaximumLength),
                Resolution = row.Text("resolution", Instrument.NameMaximumLength),
                Department = row.Text("department", Department.NameMaximumLength, required: true) ?? "",
                Location = row.Text("location", Department.NameMaximumLength, required: true) ?? "",
                IntervalMonths = row.Interval("interval_months"),
                Condition = condition,
                ConditionSince = row.PastDate("condition_since", today, Oldest),
                ConditionNote = note,
                LoanTo = borrower,
                LoanReturn = back,
                ResponsibleLogin = row.Text("responsible_login", PersonMaximumLength),
                Notes = row.Text("notes", Instrument.NotesMaximumLength, oneLine: false),
            };
            if (row.IsValid)
            {
                found.Add(instrument);
            }
        }

        return found;
    }

    /// <summary>The terms of a loan. Of an instrument that is not on loan they are what is left of an old one.</summary>
    private (string? Borrower, DateOnly? Return) Loan(Row row, InstrumentCondition condition, string? note)
    {
        var (borrower, back) = (row.Text("loan_to", Domain.Instruments.Loan.BorrowerMaximumLength), row.Date("loan_return"));
        if (back < Oldest || back > today.AddYears(Domain.Instruments.Loan.MaximumYears))
        {
            row.Block("loan_return", "Controlla l'anno.");
        }

        if (condition != InstrumentCondition.OnLoan && (borrower is not null || back is not null))
        {
            row.Warn(borrower is not null ? "loan_to" : "loan_return", "Lo strumento non è in prestito: il dato non viene importato.");
            return (null, null);
        }

        if (Labels.Loan(borrower, back, note).Length > Instrument.ConditionNoteMaximumLength)
        {
            row.Block("condition_note", $"Con i dati del prestito supera {Instrument.ConditionNoteMaximumLength} caratteri.");
        }

        return (borrower, back);
    }

    private List<LegacyCalibration> ReadCalibrations(List<LegacyLine> lines, ImportFacts facts, List<LegacyInstrument> instruments)
    {
        const string file = LegacyFormat.CalibrationsFile;
        var found = new List<LegacyCalibration>();
        var ids = new Dictionary<string, (int Line, string Text)>(facts.SameText);
        var numbers = new Dictionary<string, (int Line, string Text)>(StringComparer.Ordinal);
        var known = instruments.Select(i => i.LegacyId).Concat(facts.Instruments.Keys).ToHashSet(facts.SameText);
        foreach (var line in lines)
        {
            var row = new Row(file, line, _problems);
            var id = row.Text("legacy_id", LegacyIdMaximumLength, required: true);
            row.Unique("legacy_id", id, ids);
            var instrument = row.Text("instrument_legacy_id", LegacyIdMaximumLength, required: true);
            if (instrument is not null && !known.Contains(instrument))
            {
                row.Block("instrument_legacy_id", $"Lo strumento {Row.Short(instrument)} non c'è, oppure la sua riga ha un errore.");
            }

            var date = row.PastDate("date", today, Oldest, required: true);
            var number = row.Number("number");
            row.Unique("number", number?.ToString(CultureInfo.InvariantCulture), numbers);
            if (id is not null && facts.Calibrations.TryGetValue(id, out var archived))
            {
                if (number is not null && number != archived.Number)
                {
                    row.Warn("number", $"Nell'archivio questa taratura {(archived.Number is { } other ? $"ha il numero {other}" : "non ha un numero")}: resta così.");
                }
            }
            else if (number is { } used && facts.Numbers.Contains(used))
            {
                row.Block("number", $"Il numero {used} è già di un'altra taratura dell'archivio.");
            }

            var calibration = new LegacyCalibration
            {
                Line = line.Number,
                LegacyId = id ?? "",
                InstrumentLegacyId = instrument ?? "",
                Number = number,
                Date = date ?? default,
                InTolerance = row.YesOrNo("in_tolerance"),
                Suitable = row.YesOrNo("suitable"),
                Operator = row.Text("operator_name", PersonMaximumLength),
                Notes = row.Text("notes", Calibration.NotesMaximumLength, oneLine: false),
                DueDate = row.Date("due_date"),
            };
            if (calibration is { InTolerance: { } tolerance, Suitable: { } suitable, Notes: null } && Calibration.IsContradictory(tolerance, suitable))
            {
                row.Warn("notes", "Esito e decisione sono in contrasto e mancano le note che lo spiegano. Viene importata così.");
            }

            if (row.IsValid)
            {
                found.Add(calibration);
            }
        }

        LegacyCalibration[] numbered = [.. found.Where(c => c.Number is not null).OrderByDescending(c => c.Number).Take(2)];
        if (numbered is [{ Number: { } highest } top, { Number: { } second }] && highest - second > SuspiciousGap)
        {
            _problems.Add(new ImportProblem(
                file, top.Line, "number", false, $"Il numero {highest} è molto più alto del precedente, {second}. Le nuove tarature ripartiranno da qui e non si potrà tornare indietro: controlla che non sia un errore."));
        }

        return found;
    }

    private async Task<(List<LegacyDocument> Found, int LeftOut)> ReadDocumentsAsync(
        List<LegacyLine> lines, ImportFacts facts, List<LegacyCalibration> calibrations, CancellationToken cancellationToken)
    {
        const string file = LegacyFormat.DocumentsFile;
        var (found, leftOut) = (new List<LegacyDocument>(), 0);
        // What will be stored for each calibration, by content.
        var (contents, paths) = (new Dictionary<string, HashSet<string>>(facts.SameText), new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        var known = calibrations.Select(c => c.LegacyId).Concat(facts.Calibrations.Keys).ToHashSet(facts.SameText);
        foreach (var line in lines)
        {
            var row = new Row(file, line, _problems);
            var calibration = row.Text("calibration_legacy_id", LegacyIdMaximumLength, required: true);
            if (calibration is not null && !known.Contains(calibration))
            {
                row.Block("calibration_legacy_id", $"La taratura {Row.Short(calibration)} non c'è, oppure la sua riga ha un errore.");
            }

            var path = row.Text("relative_path", 1_000, required: true);
            var name = row.Text("original_name", CalibrationDocument.FileNameMaximumLength, required: true);
            if (path is null || name is null)
            {
                continue;
            }

            paths.Add(path.Replace('\\', '/'));
            var examined = await source.ExamineAsync(path, cancellationToken);
            var extension = Path.GetExtension(name);
            if (examined.State != LegacyPathState.Found)
            {
                row.Block("relative_path", examined.State switch
                {
                    LegacyPathState.Missing => $"Il file {path} non c'è. Aggiungilo, oppure togli la riga: la taratura resta senza documento.",
                    LegacyPathState.Forbidden => $"Il percorso {path} non è ammesso: deve stare dentro {LegacyFormat.DocumentsFolder}, senza \"..\" e senza collegamenti.",
                    LegacyPathState.Unreadable => $"Il file {path} non si può leggere: controlla i permessi e che non sia aperto.",
                    _ => $"Il file {path} supera {CalibrationDocument.MaximumBytes / (1024 * 1024)} MB.",
                });
            }
            else if (examined.Size == 0)
            {
                row.Block("relative_path", $"Il file {path} è vuoto.");
            }
            else if (!LegacyFormat.ContentTypes.TryGetValue(extension, out var type))
            {
                row.Block("original_name", $"Il tipo {Row.Short(extension)} non è ammesso. Sono ammessi: {string.Join(", ", LegacyFormat.ContentTypes.Keys)}.");
            }
            else
            {
                if (type == CalibrationDocument.Pdf && !examined.StartsLikePdf)
                {
                    row.Warn("original_name", $"{name} si chiama PDF ma non lo è: si potrà solo scaricare.");
                    type = "application/octet-stream";
                }

                if (!row.IsValid)
                {
                    continue;
                }

                var fileName = Path.GetFileName(name.Replace('\\', '/'));
                var hash = Convert.ToHexString(examined.Sha256!);
                if (!contents.TryGetValue(calibration!, out var others))
                {
                    contents.Add(calibration!, others = []);
                }

                if (others.Contains(hash))
                {
                    leftOut++;
                    row.Warn("relative_path", $"Il documento {path} è identico a un altro della stessa taratura: ne viene importato uno solo.");
                }
                else if (facts.Calibrations.TryGetValue(calibration!, out var stored) && stored.HasAnother(fileName, examined.Sha256!))
                {
                    leftOut++;
                    row.Warn("relative_path", $"Il documento {path} è diverso da quello già importato con lo stesso nome: nell'archivio resta quello di prima. Se è un documento in più, cambia original_name.");
                }
                else if (others.Count == LegacyFormat.MaximumDocumentsOfCalibration)
                {
                    row.Block("calibration_legacy_id", $"La taratura {Row.Short(calibration!)} ha più di {LegacyFormat.MaximumDocumentsOfCalibration} documenti.");
                }
                else
                {
                    others.Add(hash);
                    found.Add(new LegacyDocument
                    {
                        CalibrationLegacyId = calibration!,
                        Path = path,
                        FileName = fileName,
                        ContentType = type,
                        Size = examined.Size,
                        Sha256 = examined.Sha256!,
                    });
                }
            }
        }

        foreach (var extra in source.ListDocuments(_problems).Where(p => !paths.Contains(p)))
        {
            _problems.Add(new ImportProblem(LegacyFormat.DocumentsFolder, null, null, false, $"Il file {extra} non è citato in {file}: non viene importato."));
        }

        return (found, leftOut);
    }

    private async Task<Dictionary<string, DirectoryPerson>> FindPeopleAsync(List<LegacyInstrument> instruments, CancellationToken cancellationToken)
    {
        const string file = LegacyFormat.InstrumentsFile;
        const string column = "responsible_login";
        var people = new Dictionary<string, DirectoryPerson>(StringComparer.OrdinalIgnoreCase);
        foreach (var some in instruments.Where(i => i.ResponsibleLogin is not null).GroupBy(i => i.ResponsibleLogin!, StringComparer.OrdinalIgnoreCase))
        {
            DirectoryPerson? person;
            try
            {
                person = directory is null ? throw new DirectoryUnavailableException("No directory here.") : await directory.FindByLoginAsync(some.Key, cancellationToken);
            }
            catch (DirectoryUnavailableException)
            {
                _problems.Add(new ImportProblem(file, null, column, true, "Active Directory non risponde: i responsabili non si possono riconoscere. Riprova più tardi."));
                return people;
            }

            var who = $"{some.Key} ({some.Count()} strumenti)";
            if (person is null)
            {
                _problems.Add(new ImportProblem(file, some.First().Line, column, false, $"{who} non si trova in Active Directory, o è di un altro dominio: gli strumenti restano senza responsabile."));
                continue;
            }

            if (!person.Enabled)
            {
                _problems.Add(new ImportProblem(file, some.First().Line, column, false, $"L'account di {who} è disabilitato: gli strumenti vanno riassegnati."));
            }

            people.Add(some.Key, person);
        }

        return people;
    }

    /// <summary>A row while it is being read: collects its own problems.</summary>
    private sealed class Row(string file, LegacyLine line, List<ImportProblem> problems)
    {
        public bool IsValid { get; private set; } = true;

        /// <summary>A wrong value can be a whole page: a message quotes its beginning.</summary>
        public static string Short(string text) => text.Length <= 80 ? text : text[..80] + "…";

        public void Block(string column, string message)
        {
            IsValid = false;
            problems.Add(new ImportProblem(file, line.Number, column, true, message));
        }

        public void Warn(string column, string message) => problems.Add(new ImportProblem(file, line.Number, column, false, message));

        public string? Text(string column, int maximum, bool required = false, bool oneLine = true)
        {
            var text = line.Values.GetValueOrDefault(column, "");
            if (text.Length == 0)
            {
                if (required)
                {
                    Block(column, "Obbligatorio.");
                }

                return null;
            }

            if (text.Length > maximum)
            {
                Block(column, $"{text.Length} caratteri: il massimo è {maximum}.");
            }
            else if (text.Any(c => char.IsControl(c) && (oneLine || c is not ('\n' or '\r' or '\t'))))
            {
                Block(column, oneLine ? "Contiene un a capo o un carattere non ammesso." : "Contiene un carattere non ammesso.");
            }

            return oneLine ? text : text.ReplaceLineEndings("\n");
        }

        public void Unique(string column, string? value, Dictionary<string, (int Line, string Text)> seen)
        {
            if (value is not null && !seen.TryAdd(value, (line.Number, value)))
            {
                var first = seen[value];
                Block(column, first.Text == value
                    ? $"{Short(value)} è già alla riga {first.Line}."
                    : $"{Short(value)} è già alla riga {first.Line}, scritto \"{Short(first.Text)}\": per l'archivio è lo stesso testo.");
            }
        }

        public DateOnly? Date(string column, bool required = false)
        {
            if (Text(column, 10, required) is not { } text)
            {
                return null;
            }

            if (DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                return date;
            }

            Block(column, $"\"{Short(text)}\" non è una data scritta come AAAA-MM-GG.");
            return null;
        }

        public DateOnly? PastDate(string column, DateOnly today, DateOnly oldest, bool required = false)
        {
            var date = Date(column, required);
            if (date > today || date < oldest)
            {
                Block(column, date > today ? "La data è futura." : "Controlla l'anno.");
            }

            return date;
        }

        public int? Number(string column)
        {
            if (Text(column, 10) is not { } text)
            {
                return null;
            }

            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is > 0 and <= Calibration.MaximumNumber)
            {
                return number;
            }

            Block(column, $"\"{Short(text)}\" non è un numero intero da 1 a {Calibration.MaximumNumber}.");
            return null;
        }

        public bool? YesOrNo(string column)
        {
            switch (Text(column, 10))
            {
                case null:
                    return null; // Not recorded in the previous application: it stays so.
                case "true":
                    return true;
                case "false":
                    return false;
                case var other:
                    Block(column, $"\"{Short(other)}\" non è ammesso: scrivi true, false o niente.");
                    return null;
            }
        }

        public int? Interval(string column)
        {
            if (Text(column, 10) is not { } text)
            {
                return null;
            }

            if (int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var months) && months is >= Instrument.MinimumInterval and <= Instrument.MaximumInterval)
            {
                return months;
            }

            Block(column, $"\"{Short(text)}\" non è un numero di mesi da {Instrument.MinimumInterval} a {Instrument.MaximumInterval}.");
            return null;
        }

        public T OneOf<T>(string column, params (string Text, T Value)[] choices)
            where T : struct
        {
            var text = Text(column, 50, required: true);
            var found = choices.Where(c => c.Text == text).Select(c => (T?)c.Value).FirstOrDefault();
            if (found is null && text is not null)
            {
                Block(column, $"\"{Short(text)}\" non è ammesso. Valori: {string.Join(", ", choices.Select(c => c.Text))}.");
            }

            return found ?? default;
        }
    }
}
