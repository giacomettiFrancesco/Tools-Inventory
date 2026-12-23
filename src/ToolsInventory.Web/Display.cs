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

    public static string Label(InstrumentStatus status) => status switch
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

    /// <summary>Good, warning, error or neutral: decides sign and colour of a status.</summary>
    public static string Level(InstrumentStatus status) => status switch
    {
        InstrumentStatus.Valid => "good",
        InstrumentStatus.DueSoon or InstrumentStatus.ToBeCalibrated => "warning",
        InstrumentStatus.Expired or InstrumentStatus.NotSuitable => "error",
        _ => "neutral",
    };

    /// <summary>What must be said about the account of a responsible person. Null when all is well.</summary>
    public static string? Problem(AccountState? state) => state switch
    {
        AccountState.Disabled => "account disabilitato",
        AccountState.Missing => "non più in Active Directory",
        _ => null,
    };

    public static string Label(InstrumentCondition condition) => condition switch
    {
        InstrumentCondition.InUse => "In uso",
        InstrumentCondition.OutOfService => "Fuori servizio",
        _ => "Dismesso",
    };

    public static string Label(InstrumentSort sort) => sort switch
    {
        InstrumentSort.Code => "Codice",
        InstrumentSort.Description => "Descrizione",
        InstrumentSort.Type => "Tipo",
        InstrumentSort.Department => "Reparto",
        InstrumentSort.Location => "Ubicazione",
        InstrumentSort.DueDate => "Scadenza",
        InstrumentSort.Responsible => "Responsabile",
        _ => "Stato",
    };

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

    public static string Size(long bytes) => bytes < 1024 * 1024
        ? string.Create(Italian, $"{Math.Max(1, bytes / 1024)} KB")
        : string.Create(Italian, $"{bytes / (1024d * 1024d):0.0} MB");

    public static string Date(DateOnly? date) => date?.ToString("dd/MM/yyyy", Italian) ?? "";

    /// <summary>An instant of the database (UTC) in the time of Rome.</summary>
    public static string Time(DateTime? utc) => utc is null
        ? ""
        : TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc.Value, DateTimeKind.Utc), Rome).ToString("dd/MM/yyyy HH:mm", Italian);
}
