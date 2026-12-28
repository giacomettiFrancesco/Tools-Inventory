using ToolsInventory.Application.Instruments;
using ToolsInventory.Domain.Instruments;
using Xunit;

namespace ToolsInventory.Tests.Unit;

/// <summary>What people type, and what they expect to see.</summary>
[Trait("Req", "FR-001")]
public class TextSearchTests
{
    private static readonly SearchedInstrument[] Instruments =
    [
        New(1, "CAL-001", "Calibro a corsoio 150 mm", "Calibro", serial: "SN 100-1", maker: "Alfa", department: "Collaudo", responsible: "Anna Serra"),
        New(2, "CAL-007", "Calibro centesimale 200 mm", "Calibro", serial: "ZX70", maker: "Beta", department: "Officina", responsible: "Nicolò Dalla Pietà"),
        New(3, "CAL-070", "Calibro di profondità 0,01 mm", "Calibro", maker: "Alfa", department: "Officina"),
        New(4, "CHI-010", "Chiave dinamometrica 20-100 Nm", "Chiave dinamometrica", maker: "Gamma", department: "Montaggio"),
        New(5, "MIC-002", "Micrometro per esterni 0-25 mm", "Micrometro", model: "M2 µm", department: "Collaudo"),
        New(6, "BIL-001", "Bilancia da banco 15 kg", "Bilancia", department: "Magazzino"),
        New(7, "SET-001", "Set di calibri passa non passa", "Tampone", department: "Collaudo"),
    ];

    [Theory]
    [InlineData("calibro", "1 2 3 7")]
    [InlineData("calibri", "7 1 2 3")] // The word that was written before its singular.
    [InlineData("CALIBRI officina", "2 3")]
    [InlineData("chiavi dinamometriche", "4")]
    [InlineData("bilance", "6")]
    [InlineData("corsoio cali", "1")] // Parts of words, in any order.
    [InlineData("profondita", "3")] // Without accents, on both sides.
    [InlineData("PROFONDITÀ", "3")]
    [InlineData("0.01", "3")]
    [InlineData("0,01", "3")]
    [InlineData("um", "5")]
    [InlineData("nicolo", "2")] // By who answers for it.
    [InlineData("serra", "1")]
    [InlineData("montaggio", "4")] // By where it is.
    [InlineData("chiave per montaggio", "4")] // The links between words do not count.
    [InlineData("calibro, alfa", "1 3")]
    [InlineData("c*soio", "1")]
    [InlineData("%corsoio%", "1")]
    [InlineData("*", "1 2 3 4 5 6 7")]
    [InlineData("\"passa non passa\"", "7")]
    [InlineData("rosso", "")]
    [InlineData("calibro gamma", "")]
    public void It_finds_what_people_mean(string text, string expected) => Assert.Equal(expected.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(), Found(text).Order());

    [Theory]
    [InlineData("Calibro.")]
    [InlineData("<b>calibro</b>")]
    [InlineData("n.3_calibro+asta")]
    [InlineData("Calibro®")]
    public void A_sign_beside_a_word_is_not_part_of_it(string description)
    {
        SearchedInstrument[] one = [New(1, "X-1", description, "x")];
        Assert.Single(TextSearch.Read("calibri", one).Scores!);
        Assert.Equal("calibro", Assert.Single(TextSearch.Read("calbri", one).Corrections).Used);
    }

    [Theory]
    [InlineData("cal7", "2")]
    [InlineData("CAL 007", "2")]
    [InlineData("cal-7", "2")]
    [InlineData("cal_007", "2")]
    [InlineData("chi10", "4")]
    [InlineData("zx70", "2")]
    [InlineData("sn1001", "1")] // The serial too.
    [InlineData("chi01", "4")] // Still being typed.
    [InlineData("cal999", "")]
    public void A_code_can_be_written_in_haste(string text, string expected) => Assert.Equal(expected, string.Join(' ', Found(text)));

    [Fact]
    public void The_best_come_first()
    {
        Assert.Equal(["2", "3"], Found("cal 7")); // Seven is the number of the first, and only a piece of the other.
        Assert.Equal("7", Found("calibri")[0]);
        Assert.Equal("5", Found("mic")[0]);
        Assert.Equal(["1", "6", "7"], Found("1").Take(3).Order());
    }

    [Theory]
    [InlineData("calbro", "calibro", 4)]
    [InlineData("clibro", "calibro", 4)]
    [InlineData("calbri", "calibro", 4)] // In the plural, too.
    [InlineData("bilnce", "bilancia", 1)]
    [InlineData("calirbo", "calibro", 4)] // Two letters exchanged.
    [InlineData("dinanometrica", "dinamometrica", 1)]
    [InlineData("micromtro", "micrometro", 1)]
    [InlineData("bilncia", "bilancia", 1)]
    [InlineData("officna", "officina", 2)]
    [InlineData("dinamomt", "dinamometrica", 1)] // Still being typed.
    public void A_slip_of_the_finger_is_corrected_and_said(string typed, string used, int count)
    {
        var reading = TextSearch.Read(typed, Instruments);
        var (written, corrected) = Assert.Single(reading.Corrections);
        Assert.Equal((typed, used, count), (written, corrected.Split(", ")[0], reading.Scores!.Count));
    }

    [Theory]
    [InlineData("calibro")]
    [InlineData("calibri")]
    [InlineData("cal7")]
    [InlineData("250")] // A number is never "nearly" another one.
    [InlineData("SN 100-2")]
    [InlineData("abc")] // Too short.
    [InlineData("\"calbro\"")]
    [InlineData("calb*ro")]
    public void Nothing_is_corrected_without_need(string text) => Assert.Empty(TextSearch.Read(text, Instruments).Corrections);

    [Fact]
    public void Words_of_the_pages_mean_what_they_say()
    {
        var reading = TextSearch.Read("calibri scaduti officina", Instruments);
        Assert.Equal([InstrumentStatus.Expired], reading.Statuses);
        Assert.Equal([2, 3], reading.Scores!.Keys.Order());

        Assert.Equal([InstrumentStatus.DueSoon], TextSearch.Read("In Scadenza", Instruments).Statuses);
        Assert.Null(TextSearch.Read("in scadenza", Instruments).Scores); // Nothing else to look for: all of them.
        Assert.Equal([InstrumentStatus.NotSuitable], TextSearch.Read("non idonei", Instruments).Statuses);
        Assert.Equal([InstrumentStatus.Expired, InstrumentStatus.DueSoon], TextSearch.Read("scaduti in scadenza", Instruments).Statuses);
        Assert.Equal([InstrumentCondition.OnLoan], TextSearch.Read("prestiti", Instruments).Conditions);
        var late = TextSearch.Read("prestiti in ritardo", Instruments);
        Assert.True(late.LateLoans && late.Conditions.Count == 0);
        Assert.True(TextSearch.Read("calibro senza responsabile", Instruments).WithoutResponsible);
        // Between quotation marks they are only words.
        var literal = TextSearch.Read("\"scaduti\"", Instruments);
        Assert.True(literal.Statuses.Count == 0 && literal.Scores is { Count: 0 });
    }

    [Theory]
    [InlineData("calbri scadti", InstrumentStatus.Expired, "scaduti")]
    [InlineData("calibri scadu", InstrumentStatus.Expired, "scaduto")] // Still being typed.
    [InlineData("calibri vlidi", InstrumentStatus.Valid, "validi")]
    public void Also_a_status_can_be_written_badly(string text, InstrumentStatus status, string used)
    {
        var reading = TextSearch.Read(text, Instruments);
        Assert.Equal([status], reading.Statuses);
        Assert.Equal((text.Split(' ')[1], used), reading.Corrections[0]);
        Assert.Equal(4, reading.Scores!.Count);
        // An instrument that has the word comes first; and "in scadenza" is another thing.
        Assert.Empty(TextSearch.Read(text.Split(' ')[1], [.. Instruments, New(9, "X-1", "Scadutizio scadti vlidi", "x")]).Statuses);
        Assert.Empty(TextSearch.Read("in scade", Instruments).Statuses);
    }

    [Fact]
    public void When_nothing_is_found_it_says_which_word_is_too_much()
    {
        Assert.Equal([("gamma", "calibro"), ("calibro", "gamma")], TextSearch.Read("calibro gamma", Instruments).WithoutOne.OrderBy(w => w.Word == "calibro"));
        Assert.Equal([("rosso", "calibro scaduti")], TextSearch.Read("calibro rosso scaduti", Instruments).WithoutOne);
        Assert.Empty(TextSearch.Read("rosso", Instruments).WithoutOne);
        Assert.Empty(TextSearch.Read("calibro", Instruments).WithoutOne);
    }

    [Theory]
    [InlineData("cal7", 2)]
    [InlineData("Cal 007", 2)]
    [InlineData("cal", null)]
    [InlineData("7", null)]
    [InlineData("calibro 7", null)]
    [InlineData("", null)]
    public void Only_one_code_written_in_haste_opens_its_card(string text, int? expected) => Assert.Equal(expected, TextSearch.Read(text, Instruments).OnlyCode);

    [Fact]
    public void Two_codes_that_are_said_in_the_same_way_open_none() =>
        Assert.Null(TextSearch.Read("cal7", [.. Instruments, New(8, "CAL-7", "x", "x")]).OnlyCode);

    [Theory]
    [InlineData("Profondità 0,01 µm, è", "profondita 0.01 um, e")]
    [InlineData("ÀÉÎÕÜ ß 😀", "aeiou ß 😀")]
    public void The_simplified_text_has_a_character_for_each_one(string text, string simple)
    {
        Assert.Equal(simple, TextSearch.Simplify(text));
        Assert.Equal(text.Length, TextSearch.Simplify(text).Length);
    }

    [Theory]
    [Trait("Req", "SEC-14")]
    [InlineData("a b c d e f g h i j k l m n o p q r s t u v w x y z")]
    [InlineData("\"\"\"\"\"\"")]
    [InlineData("\"")]
    [InlineData("%%%%%%*****")]
    [InlineData(" , ; ")]
    [InlineData("' OR 1=1 --")]
    [InlineData("[a-z]_\\")]
    [InlineData("\uD83D")]
    public void No_text_makes_it_fail(string text)
    {
        Assert.NotNull(TextSearch.Read(text, Instruments));
        Assert.NotNull(TextSearch.Read(string.Concat(Enumerable.Repeat(text, 200)), Instruments));
        Assert.NotNull(TextSearch.Read(text, []));
    }

    private static string[] Found(string text) => TextSearch.Read(text, Instruments) is { Scores: { } scores } ? [.. scores.OrderByDescending(s => s.Value).ThenBy(s => s.Key).Select(s => $"{s.Key}")] : [.. Instruments.Select(i => $"{i.Id}")];

    private static SearchedInstrument New(
        int id, string code, string description, string type, string? serial = null, string? maker = null, string? model = null, string? department = null, string? responsible = null) =>
        new(id, code, description, type, [serial, maker, model, null, department, "Armadio", responsible, null]);
}
