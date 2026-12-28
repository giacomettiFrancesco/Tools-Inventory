using System.Globalization;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Application.Instruments;

/// <summary>The meaning of a value, which decides its sign and colour. The words always say it too (brief §9).</summary>
public enum Tone
{
    Neutral = 1,
    Good,
    Warning,
    Error,
}

/// <summary>Italian words for the values of the domain, the same in pages, messages and documents.</summary>
public static class Labels
{
    /// <summary>Instead of the name of the responsible person: a blank would look like something forgotten.</summary>
    public const string Nobody = "Nessuno";

    public static string Of(InstrumentStatus status) => status switch
    {
        InstrumentStatus.Retired => "Dismesso",
        InstrumentStatus.OutOfService => "Fuori servizio",
        InstrumentStatus.NotSubject => "Non soggetto",
        InstrumentStatus.NotSuitable => "Non idoneo",
        InstrumentStatus.ToBeCalibrated => "Da tarare",
        InstrumentStatus.Expired => "Scaduto",
        InstrumentStatus.DueSoon => "In scadenza",
        _ => "Valido",
    };

    /// <summary>Beside a number: 18 scaduti.</summary>
    public static string Of(InstrumentStatus status, int count) => count == 1 ? Of(status) : status switch
    {
        InstrumentStatus.Retired => "Dismessi",
        InstrumentStatus.NotSubject => "Non soggetti",
        InstrumentStatus.NotSuitable => "Non idonei",
        InstrumentStatus.Expired => "Scaduti",
        InstrumentStatus.Valid => "Validi",
        _ => Of(status),
    };

    public static Tone ToneOf(InstrumentStatus status) => status switch
    {
        InstrumentStatus.Valid => Tone.Good,
        InstrumentStatus.DueSoon or InstrumentStatus.ToBeCalibrated => Tone.Warning,
        InstrumentStatus.Expired or InstrumentStatus.NotSuitable => Tone.Error,
        _ => Tone.Neutral,
    };

    public static string Of(InstrumentCondition condition) => condition switch
    {
        InstrumentCondition.InUse => "In uso",
        InstrumentCondition.InCalibration => "In taratura",
        InstrumentCondition.OnLoan => "In prestito",
        InstrumentCondition.Untraceable => "Non rintracciabile",
        InstrumentCondition.OutOfService => "Fuori servizio",
        _ => "Dismesso",
    };

    /// <summary>Where to look for an instrument that is not in its place: Armadio 1, in prestito dal 05/10/2026 a Cantiere Alfa, rientro previsto il 20/12/2026 (nota).</summary>
    public static string Place(string location, InstrumentCondition condition, DateOnly? since, string? loanTo, DateOnly? loanReturn, string? note) =>
        $"{location}, {Of(condition).ToLowerInvariant()}{(since is { } day ? $" dal {Day(day)}" : "")}{(loanTo is null ? "" : $" a {loanTo}")}{(loanReturn is { } back ? $", {Return(back)}" : "")}{(note is null ? "" : $" ({note})")}";

    /// <summary>A loan as the reason of a change of condition: A Cantiere Alfa, rientro previsto il 20/12/2026. Nota.</summary>
    public static string Loan(string? to, DateOnly? back, string? note)
    {
        var terms = (to, back) switch
        {
            (null, null) => null,
            (null, { } day) => $"R{Return(day)[1..]}",
            (_, null) => $"A {to}",
            (_, { } day) => $"A {to}, {Return(day)}",
        };
        return string.Join(". ", new[] { terms, note }.Where(part => !string.IsNullOrEmpty(part)));
    }

    private static string Return(DateOnly day) => $"rientro previsto il {Day(day)}";

    private static string Day(DateOnly day) => day.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture);

    public static string Of(InstrumentSort sort) => sort switch
    {
        InstrumentSort.Code => "Codice",
        InstrumentSort.Description => "Descrizione",
        InstrumentSort.Type => "Tipo",
        InstrumentSort.Department => "Reparto",
        InstrumentSort.Location => "Ubicazione",
        InstrumentSort.DueDate => "Scadenza",
        InstrumentSort.Responsible => "Responsabile",
        InstrumentSort.Urgency => "Urgenza",
        InstrumentSort.Relevance => "Pertinenza",
        _ => "Stato",
    };

    public static string Result(bool? inTolerance) => inTolerance switch
    {
        true => "In tolleranza",
        false => "Fuori tolleranza",
        _ => "Non registrato",
    };

    public static string Decision(bool? suitable) => suitable switch
    {
        true => "Idoneo",
        false => "Non idoneo",
        _ => "Non registrata",
    };
}
