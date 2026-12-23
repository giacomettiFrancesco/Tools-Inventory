using System.Globalization;
using ToolsInventory.Application.Instruments;
using ToolsInventory.Application.Mail;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;

namespace ToolsInventory.Web;

/// <summary>Italian words for the values of the domain, in one place for every page.</summary>
public static class Display
{
    private static readonly CultureInfo Italian = CultureInfo.GetCultureInfo("it-IT");
    private static readonly TimeZoneInfo Rome = TimeZoneInfo.FindSystemTimeZoneById("Europe/Rome");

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

    public static string Label(InstrumentSort sort) => Labels.Of(sort);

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

    public static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", Italian) ?? "";

    /// <summary>An instant of the database (UTC) in the time of Rome.</summary>
    public static string Time(DateTime? utc) => utc is null
        ? ""
        : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc), Rome).ToString("dd/MM/yyyy HH:mm", Italian);
}
