using System.Globalization;
using ToolsInventory.Application;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Application.Security;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;

namespace ToolsInventory.Web;

/// <summary>Italian words for the values of the domain, in one place for every page.</summary>
public static class Display
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");

    public static string Label(InstrumentStatus status) => Labels.Of(status);

    /// <summary>Good, warning, error or neutral: decides sign and colour of a status.</summary>
    public static string Level(InstrumentStatus status) => Labels.ToneOf(status).ToString().ToLowerInvariant();

    /// <summary>What must be said about the account of a responsible person. Null when all is well.</summary>
    public static string? Problem(AccountState? state) => state switch
    {
        AccountState.Disabled => "account disabilitato",
        AccountState.Missing => "non più in Active Directory",
        _ => null,
    };

    public static string Label(InstrumentCondition condition) => Labels.Of(condition);

    /// <summary>In prestito dal 05/10/2026.</summary>
    public static string Condition(InstrumentCondition condition, DateOnly? since) =>
        since is null ? Label(condition) : $"{Label(condition)} dal {Date(since)}";

    /// <summary>Where an instrument that is away is: in prestito fino al 20/12/2026, or oltre il 20/12/2026 when it is late.</summary>
    public static (string Text, string Level) Away(InstrumentCondition condition, DateOnly? since, DateOnly? loanReturn, DateOnly today) =>
        loanReturn is null ? (Condition(condition, since), "warning")
        : Loan.IsLate(loanReturn, today) ? ($"{Label(condition)} oltre il {Date(loanReturn)}", "error")
        : ($"{Label(condition)} fino al {Date(loanReturn)}", "warning");

    /// <summary>Beside a number: 18 scaduti.</summary>
    public static string Label(InstrumentStatus status, int count) => Labels.Of(status, count);

    /// <summary>
    /// What happens to an instrument, as a sentence. The day of the due date is still a good one, so an instrument has expired "il" that day
    /// and not "dal": the two would disagree by one day (brief §5.3).
    /// </summary>
    public static string Sentence(InstrumentStatus status, DateOnly? due) => status switch
    {
        InstrumentStatus.Retired => "Lo strumento è dismesso.",
        InstrumentStatus.OutOfService => "Lo strumento è fuori servizio.",
        InstrumentStatus.NotSubject => "Lo strumento non è soggetto a taratura.",
        InstrumentStatus.NotSuitable => "Lo strumento non è idoneo: non va usato.",
        InstrumentStatus.ToBeCalibrated => "Lo strumento è da tarare.",
        InstrumentStatus.Expired => $"Lo strumento è scaduto il {Date(due)}.",
        InstrumentStatus.DueSoon => $"Lo strumento è in scadenza: scade il {Date(due)}.",
        _ => $"Lo strumento è valido: scade il {Date(due)}.",
    };

    /// <summary>After the code of an instrument: è in prestito dal 05/10/2026.</summary>
    public static string Sentence(InstrumentCondition condition, DateOnly? since) =>
        (condition == InstrumentCondition.Untraceable ? "non è rintracciabile" : $"è {Label(condition).ToLowerInvariant()}") + (since is null ? "" : $" dal {Date(since)}");

    public static string Label(InstrumentSort sort) => Labels.Of(sort);

    public static string Label(AppRole role) => role switch
    {
        AppRole.Reader => "Lettore",
        AppRole.Operator => "Operatore",
        AppRole.Manager => "Gestore",
        _ => "Amministratore",
    };

    /// <summary>How often an instrument is calibrated.</summary>
    public static string Interval(Instrument instrument)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        return !instrument.SubjectToCalibration ? "Non soggetto a taratura" : instrument.IntervalMonths is { } months ? Count(months, "mese", "mesi") : "Non indicato";
    }

    public static string Label(MailKind kind) => kind switch
    {
        MailKind.Reminder => "Promemoria",
        MailKind.WeeklySummary => "Riepilogo",
        MailKind.NotSuitable => "Non idoneo",
        _ => "Prova",
    };

    public static string Label(MailState state) => state switch
    {
        MailState.Pending => "In attesa",
        MailState.Sent => "Inviata",
        MailState.Failed => "Non inviata",
        _ => "Trattenuta",
    };

    public static string Level(MailState state) => state switch
    {
        MailState.Sent => "good",
        MailState.Failed => "error",
        _ => "neutral",
    };

    public static string Result(bool? inTolerance) => Labels.Result(inTolerance);

    public static string Decision(bool? suitable) => Labels.Decision(suitable);

    public static string Size(long bytes) => bytes < 1024 * 1024
        ? string.Create(Italian, $"{Math.Max(1, bytes / 1024)} KB")
        : string.Create(Italian, $"{bytes / (1024d * 1024d):0.0} MB");

    /// <summary>A quantity with its noun, as it is written in Italian: 1 strumento, 5.000 strumenti.</summary>
    public static string Count(int count, string one, string many) => $"{Number(count)} {(count == 1 ? one : many)}";

    public static string Number(int count) => count.ToString("N0", Italian);

    public static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", Italian) ?? "";

    /// <summary>An instant of the database (UTC) in the time of Rome.</summary>
    public static string Time(DateTime? utc) => utc is null
        ? ""
        : RomeTime.FromUtc(utc.Value).ToString("dd/MM/yyyy HH:mm", Italian);
}
