using System.Globalization;
using ToolsInventory.Application;
using ToolsInventory.Application.Export;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Infrastructure.Appearance;
using ToolsInventory.Infrastructure.Export;
using ToolsInventory.Infrastructure.Mail;
using ToolsInventory.Infrastructure.Persistence;
using ToolsInventory.TestData;
using Xunit;

namespace ToolsInventory.Tests.Integration;

/// <summary>The filters of the export against a calculation that shares nothing with them (FR-044).</summary>
[Trait("Req", "FR-044")]
public class ExportStoreTests(LargeDatabase large) : IClassFixture<LargeDatabase>
{
    private static readonly DateOnly Today = SyntheticInventory.ReferenceDate;

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Fifty_combinations_of_filters_give_the_rows_of_an_independent_calculation()
    {
        var facts = Facts();
#pragma warning disable CA5394 // Reproducible on purpose.
        var random = new Random(4);
        var combinations = Enumerable.Range(0, 50).Select(_ => Enumerable.Range(0, random.Next(1, 4)).Select(_ => Any(random, facts)).ToList()).ToList();
#pragma warning restore CA5394
        var found = 0;
        // SQL Server prepares a different plan for each one: that is what takes the time, and it can be done side by side.
        await Parallel.ForEachAsync(combinations, new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = Token }, async (conditions, _) =>
        {
            Assert.All(conditions, c => Assert.True(ExportRules.IsComplete(c)));
            var expected = facts.Where(f => conditions.All(c => Matches(f, c))).Select(f => f.Text[FieldCatalog.Code]).Order(StringComparer.Ordinal).ToList();

            await using var db = large.Value.NewContext();
            var store = new ExportStore(db);
            var definition = new ExportDefinition { Conditions = conditions };
            var rows = await store.ReadAsync(definition, null, 100_000, Today, Token);
            var what = string.Join("; ", conditions.Select(c => $"{c.Field} {c.Operator} {string.Join(',', c.Values)}"));
            Assert.True(expected.SequenceEqual(rows.Select(r => r.Code)), $"{what}: expected {expected.Count}, found {rows.Count}.");
            Assert.Equal(expected.Count, (await store.PreviewAsync(definition, 1, Today, Token)).Total);
            Interlocked.Add(ref found, expected.Count > 0 ? 1 : 0);
        });

        var used = combinations.SelectMany(c => c).Select(c => (c.Field, c.Operator)).ToHashSet();
        Assert.True(found >= 25, $"Only {found} combinations found something: the comparison would prove little.");
        Assert.True(used.Count >= 45, $"Only {used.Count} pairs of field and operator have been tried.");
    }

    [Fact]
    public async Task Every_operator_of_every_field_agrees_too()
    {
        var facts = Facts();
#pragma warning disable CA5394 // Reproducible on purpose.
        var random = new Random(5);
        foreach (var field in FieldCatalog.All)
        {
            foreach (var filter in field.Operators)
            {
                var condition = With(random, facts, field, filter);
#pragma warning restore CA5394
                var expected = facts.Count(f => Matches(f, condition));
                await using var db = large.Value.NewContext();
                var count = await new ExportStore(db).CountAsync([condition], Today, Token);
                Assert.True(expected == count, $"{field.Key} {filter} {string.Join(',', condition.Values)}: expected {expected}, found {count}.");
            }
        }
    }

    [Fact]
    [Trait("Req", "SEC-05")]
    public async Task Special_characters_are_only_text()
    {
        await using var db = large.Value.NewContext();
        foreach (var text in (string[])["%", "_", "[a-z]", "' OR 1=1 --", "\\", "^"])
        {
            foreach (var filter in (FilterOperator[])[FilterOperator.Contains, FilterOperator.StartsWith, FilterOperator.Is])
            {
                Assert.Equal(0, await new ExportStore(db).CountAsync([new FilterCondition(FieldCatalog.Description, filter, [text])], Today, Token));
            }
        }
    }

    [Theory]
    [Trait("Req", "FR-041")]
    [InlineData(InstrumentSort.Code, false)]
    [InlineData(InstrumentSort.DueDate, true)]
    [InlineData(InstrumentSort.Responsible, false)]
    [InlineData(InstrumentSort.Status, true)]
    public async Task The_export_has_the_rows_and_the_order_of_the_list(InstrumentSort sort, bool descending)
    {
        var filter = new InstrumentFilter
        {
            Text = "metro",
            Departments = [1, 2, 3, 4],
            Responsible = [0, .. Enumerable.Range(1, 120)],
            Statuses = [InstrumentStatus.Valid, InstrumentStatus.Expired, InstrumentStatus.DueSoon],
        };
        await using var db = large.Value.NewContext();
        var store = new Infrastructure.Persistence.InstrumentStore(db);
        var list = new List<int>();
        var (number, last) = (1, 1);
        while (number <= last)
        {
            var page = await store.SearchAsync(filter, sort, descending, number++, Today, Token);
            list.AddRange(page.Items.Select(i => i.Id));
            last = page.Count;
        }

        var rows = await new ExportStore(db).ReadAsync(ExportDefinition.From("x", filter, sort, descending, Today), null, 100_000, Today, Token);
        Assert.True(list.Count > SearchInstruments.PageSize);
        Assert.Equal(list, rows.Select(r => r.Id));
    }

    [Fact]
    [Trait("Req", "FR-041")]
    [Trait("Req", "FR-003")]
    public async Task The_late_loans_are_the_same_in_the_list_in_the_count_and_in_the_export()
    {
        var expected = large.Data.Instruments.Where(i => i.Condition == InstrumentCondition.OnLoan && i.LoanReturn < Today).Select(i => i.Id).Order().ToList();
        Assert.Contains(large.Data.Instruments, i => i.LoanReturn == Today); // Still in time.
        var filter = new InstrumentFilter { LateLoans = true };
        await using var db = large.Value.NewContext();
        var store = new Infrastructure.Persistence.InstrumentStore(db);
        Assert.Equal(expected.Count, await store.CountLateLoansAsync(Today, Token));
        var list = await store.SearchAsync(filter, InstrumentSort.Code, false, 1, Today, Token);
        Assert.Equal(expected.Count, list.Total);
        Assert.All(list.Items, i => Assert.True(i.LoanReturn < Today && i.LoanTo is not null));
        var rows = await new ExportStore(db).ReadAsync(ExportDefinition.From("x", filter, InstrumentSort.Code, false, Today), null, 100_000, Today, Token);
        Assert.Equal(expected, rows.Select(r => r.Id).Order());
        Assert.NotEmpty(expected);
    }

    [Fact]
    public async Task The_history_has_every_calibration_of_the_chosen_instruments()
    {
        await using var db = large.Value.NewContext();
        var store = new ExportStore(db);
        int[] ids = [3, 7, 11, 500];
        var rows = new List<HistoryRow>();
        await foreach (var row in store.ReadHistoryAsync(ids).WithCancellation(Token))
        {
            rows.Add(row);
        }

        var expected = large.Data.Calibrations.Where(c => ids.Contains(c.InstrumentId)).ToList();
        Assert.Equal(expected.Count, rows.Count);
        Assert.Equal(expected.Count, await store.CountHistoryAsync(ids, Token));
        Assert.Equal(expected.Count(c => c.Void is not null), rows.Count(r => r.VoidReason is not null));
        Assert.Equal(rows.Select(r => r.Code).Order(StringComparer.Ordinal), rows.Select(r => r.Code));
        // Of the rows chosen by hand only those that the filters find.
        var chosen = await store.ReadAsync(
            new ExportDefinition { Conditions = [new FilterCondition(FieldCatalog.Code, FilterOperator.Is, ["str-00007"])] }, ids, 10, Today, Token);
        Assert.Equal([7], chosen.Select(r => r.Id));
    }

    [Theory]
    [Trait("Req", "FR-040")]
    [Trait("Req", "FR-041")]
    [Trait("Req", "FR-042")]
    [InlineData(FontChoice.SourceSans)]
    [InlineData(FontChoice.PlexSans)]
    public async Task On_paper_dates_numbers_and_codes_never_break(FontChoice font)
    {
        await using var db = large.Value.NewContext();
        var (caller, clock, writer) = (new TestCaller(AppRole.Reader), new Clock(), new Capture());
        var (store, people, calibrations) = (new ExportStore(db), new PeopleStore(db), new CalibrationStore(db));
        var maker = new DocumentMaker(
            caller, TestCaller.UnitOfWork(db, AppRole.Reader), store, writer, new AppearanceStore(db, TimeProvider.System), new PanelSettingsStore(db, caller, TimeProvider.System), TimeProvider.System);
        var generate = new GenerateExport(caller, store, new ReadExportChoices(caller, new LookupStore(db), people), maker, clock);
        FilterCondition[] some = [new(FieldCatalog.Code, FilterOperator.StartsWith, ["STR-0001"])];
        ExportDefinition[] definitions =
        [
            new() { Conditions = some, Landscape = false }, new() { Conditions = some, Content = ExportContent.History, Landscape = false },
            new() { Conditions = some, Columns = [.. FieldCatalog.Exportable.Select(f => f.Key)] }, new() { Conditions = some, Columns = [.. FieldCatalog.Exportable.Select(f => f.Key)], Landscape = false },
        ];
        foreach (var definition in definitions)
        {
            await generate.ExecuteAsync(definition, null, ExportFormat.Pdf, Stream.Null, Token);
        }

        var id = large.Data.Calibrations.First(c => c.Void is not null).InstrumentId;
        await new ExportInstrumentCard(caller, new InstrumentStore(db), calibrations, people, maker, clock).ExecuteAsync(id, Stream.Null, Token);

        using var pen = new PdfTableWriter.Pen(new() { Font = font });
        var cells = 0;
        foreach (var (document, sections) in writer.Documents)
        {
            foreach (var (columns, rows) in sections)
            {
                var table = PdfTableWriter.Arrange(columns, rows, document.Landscape ? 769.89f : 523.28f, pen);
                foreach (var (row, r) in table.Rows.Select((row, r) => (row, r)))
                {
                    for (var c = 0; c < columns.Count; c++)
                    {
                        // Every word with a digit is found whole in one of the lines.
                        var expected = (rows[r][c] is DateOnly day ? day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) : rows[r][c]?.ToString() ?? "").Split(' ').Where(w => w.Any(char.IsAsciiDigit));
                        Assert.All(expected, word => Assert.True(row.Cells[c].Any(line => line.Split(' ').Contains(word)), $"{document.Title}, {columns[c].Header}: {string.Join('|', row.Cells[c])}"));
                        Assert.True((columns[c].Kind == ColumnKind.Text && !columns[c].IsWhole) || row.Cells[c].Count == 1, $"{columns[c].Header}: {string.Join('|', row.Cells[c])}");
                        cells++;
                    }
                }
            }
        }

        Assert.True(cells > 1_000);
    }

    [Fact]
    [Trait("Req", "FR-041")]
    [Trait("Req", "FR-010")]
    public async Task Whoever_reads_the_list_by_person_finds_nobody_written()
    {
        await using var db = large.Value.NewContext();
        var rows = await new ExportStore(db).ReadAsync(new ExportDefinition { Sort = InstrumentSort.Responsible }, null, 100_000, Today, Token);
        var responsible = FieldCatalog.Find(FieldCatalog.Responsible)!.Value!;
        Assert.Equal("Nessuno", responsible(rows[^1]));
        Assert.Equal(rows.Count(r => r.Id % 10 == 0), rows.Count(r => responsible(r) is "Nessuno"));
        Assert.DoesNotContain(rows, r => string.IsNullOrEmpty(responsible(r) as string));
    }

    private sealed class Clock : IClock
    {
        public DateOnly Today => SyntheticInventory.ReferenceDate;
    }

    /// <summary>Keeps what would be written, instead of writing it.</summary>
    private sealed class Capture : ITableWriter
    {
        public List<(TableDocument Document, List<(IReadOnlyList<TableColumn> Columns, List<IReadOnlyList<object?>> Rows)> Sections)> Documents { get; } = [];

        public async Task WriteAsync(TableDocument document, ExportFormat format, Stream output, CancellationToken cancellationToken)
        {
            var sections = new List<(IReadOnlyList<TableColumn>, List<IReadOnlyList<object?>>)>();
            foreach (var section in document.Sections)
            {
                sections.Add((section.Columns, await section.Rows.ToListAsync(cancellationToken)));
            }

            Documents.Add((document, sections));
        }
    }

    /// <summary>One instrument, with its values worked out here from the data of the generator.</summary>
    private sealed record Fact(
        Dictionary<string, string?> Text, Dictionary<string, string?> Choice, Dictionary<string, DateOnly?> Date, int? Interval);

    /// <summary>Searched, and not a text field of its own.</summary>
    private const string TypeName = "typeName";

    private List<Fact> Facts()
    {
        var last = large.Data.Calibrations.Where(c => c.Void is null).GroupBy(c => c.InstrumentId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(c => c.Date).ThenByDescending(c => c.Id).First());
        var types = large.Data.Types.ToDictionary(t => t.Id, t => t.Name);
        return [.. large.Data.Instruments.Select(i =>
        {
            Calibration? calibration = last.GetValueOrDefault(i.Id);
            var expected = large.Data.ExpectedByInstrument[i.Id];
            return new Fact(
                new()
                {
                    [FieldCatalog.Code] = i.Code, [FieldCatalog.Description] = i.Description, [FieldCatalog.Manufacturer] = i.Manufacturer, [FieldCatalog.Model] = i.Model,
                    [FieldCatalog.Serial] = i.Serial, [FieldCatalog.Range] = i.Range, [FieldCatalog.Resolution] = i.Resolution, [FieldCatalog.Notes] = i.Notes,
                    [FieldCatalog.ConditionNote] = i.ConditionNote, [FieldCatalog.LoanTo] = i.LoanTo, [TypeName] = types[i.TypeId],
                },
                new()
                {
                    [FieldCatalog.Type] = $"{i.TypeId}", [FieldCatalog.Department] = $"{i.DepartmentId}", [FieldCatalog.Location] = $"{i.LocationId}",
                    [FieldCatalog.Responsible] = i.Id % 10 == 0 ? null : $"{1 + (i.Id % LargeDatabase.People)}",
                    [FieldCatalog.Status] = expected.Status.ToString(), [FieldCatalog.Condition] = i.Condition.ToString(),
                    [FieldCatalog.Subject] = YesNo(i.SubjectToCalibration), [FieldCatalog.LastResult] = YesNo(calibration?.InTolerance), [FieldCatalog.LastDecision] = YesNo(calibration?.Suitable),
                },
                new() { [FieldCatalog.ConditionSince] = i.ConditionSince, [FieldCatalog.LoanReturn] = i.LoanReturn, [FieldCatalog.FirstDueDate] = i.FirstDueDate, [FieldCatalog.LastCalibration] = calibration?.Date, [FieldCatalog.DueDate] = Due(i, calibration) },
                i.IntervalMonths);
        })];

        static string? YesNo(bool? value) => value switch { true => "true", false => "false", _ => null };

        // Also for the instruments out of use, whose due date the generator does not predict.
        static DateOnly? Due(Instrument i, Calibration? c)
        {
            if (!i.SubjectToCalibration || c?.Suitable == false)
            {
                return null;
            }

            if (c is null)
            {
                return i.FirstDueDate;
            }

            var months = (c.Date.Year * 12) + c.Date.Month - 1 + i.IntervalMonths!.Value;
            var (year, month) = (months / 12, (months % 12) + 1);
            return new DateOnly(year, month, Math.Min(c.Date.Day, DateTime.DaysInMonth(year, month)));
        }
    }

    private static bool Matches(Fact fact, FilterCondition c)
    {
        var value = c.Values.ElementAtOrDefault(0) ?? "";
        if (c.Field == FieldCatalog.Search)
        {
            string[] searched = [FieldCatalog.Code, FieldCatalog.Description, FieldCatalog.Serial, FieldCatalog.Manufacturer, FieldCatalog.Model, FieldCatalog.Range, TypeName];
            return value.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(word => searched.Any(f => fact.Text[f]?.Contains(word, StringComparison.OrdinalIgnoreCase) == true));
        }

        if (fact.Text.TryGetValue(c.Field, out var text))
        {
            return c.Operator switch
            {
                FilterOperator.Contains => text?.Contains(value, StringComparison.OrdinalIgnoreCase) == true,
                FilterOperator.StartsWith => text?.StartsWith(value, StringComparison.OrdinalIgnoreCase) == true,
                FilterOperator.Is => string.Equals(text, value, StringComparison.OrdinalIgnoreCase),
                FilterOperator.IsNot => !string.Equals(text, value, StringComparison.OrdinalIgnoreCase),
                FilterOperator.Empty => string.IsNullOrEmpty(text),
                _ => !string.IsNullOrEmpty(text),
            };
        }

        if (fact.Choice.TryGetValue(c.Field, out var choice))
        {
            var one = choice is not null ? c.Values.Contains(choice) : c.Field == FieldCatalog.Responsible && c.Values.Any(v => v is "0" or "-1");
            return c.Operator switch { FilterOperator.AnyOf => one, FilterOperator.NoneOf => !one, _ => choice is null };
        }

        if (fact.Date.TryGetValue(c.Field, out var date))
        {
            return c.Operator switch
            {
                FilterOperator.Empty => date is null,
                FilterOperator.NotEmpty => date is not null,
                _ when date is null => false,
                FilterOperator.Before => date < Day(value),
                FilterOperator.After => date > Day(value),
                FilterOperator.Between => date >= Day(value) && date <= Day(c.Values[1]),
                FilterOperator.NextDays => date.Value.DayNumber - Today.DayNumber is var ahead && ahead >= 0 && ahead <= Number(value),
                _ => Today.DayNumber - date.Value.DayNumber is var ago && ago >= 0 && ago <= Number(value),
            };
        }

        return c.Operator switch
        {
            FilterOperator.Empty => fact.Interval is null,
            FilterOperator.NotEmpty => fact.Interval is not null,
            _ when fact.Interval is null => false,
            FilterOperator.Is => fact.Interval == Number(value),
            FilterOperator.Greater => fact.Interval > Number(value),
            FilterOperator.Less => fact.Interval < Number(value),
            _ => fact.Interval >= Number(value) && fact.Interval <= Number(c.Values[1]),
        };
    }

    private static DateOnly Day(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static int Number(string text) => int.Parse(text, CultureInfo.InvariantCulture);

#pragma warning disable CA5394 // Reproducible on purpose.
    private static FilterCondition Any(Random random, List<Fact> facts)
    {
        var field = FieldCatalog.All[random.Next(FieldCatalog.All.Count)];
        return With(random, facts, field, field.Operators[random.Next(field.Operators.Count)]);
    }

    /// <summary>Values taken from the data, so most conditions find something.</summary>
    private static FilterCondition With(Random random, List<Fact> facts, ExportField field, FilterOperator filter)
    {
        var fact = facts[random.Next(facts.Count)];
        string[] values = filter switch
        {
            FilterOperator.Empty or FilterOperator.NotEmpty => [],
            FilterOperator.NextDays or FilterOperator.LastDays => [$"{random.Next(0, 400)}"],
            _ when field.Kind == FieldKind.Choice =>
            [
                .. Enumerable.Range(0, random.Next(1, 4)).Select(_ => facts[random.Next(facts.Count)].Choice[field.Key] ?? (field.Key == FieldCatalog.Responsible ? "0" : "true")).Distinct(),
            ],
            _ when field.Kind == FieldKind.Date => Pair(() => Today.AddDays(random.Next(-500, 500)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)),
            _ when field.Kind == FieldKind.Number => Pair(() => $"{random.Next(1, 40):00}"),
            _ => [Part(fact.Text[field.Key == FieldCatalog.Search ? FieldCatalog.Description : field.Key] ?? "Alfa")],
        };
        return new FilterCondition(field.Key, filter, values);

        string[] Pair(Func<string> next)
        {
            string[] two = [next(), next()];
            return filter == FilterOperator.Between ? [.. two.Order(StringComparer.Ordinal)] : [two[0]];
        }

        // The whole value when equality is asked, otherwise a piece of it in another case.
        string Part(string text) => filter is FilterOperator.Is or FilterOperator.IsNot
            ? text.ToUpperInvariant()
            : text[..Math.Min(text.Length, random.Next(2, 9))].Trim().ToUpperInvariant();
    }
#pragma warning restore CA5394
}
