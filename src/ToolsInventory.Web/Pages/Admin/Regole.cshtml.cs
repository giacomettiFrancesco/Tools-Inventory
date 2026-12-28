using System.Globalization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using ToolsInventory.Application;
using ToolsInventory.Application.Mail;
using ToolsInventory.Domain.Calibrations;

namespace ToolsInventory.Web.Pages.Admin;

/// <summary>The fields as typed: lists are written in one box.</summary>
public sealed record RulesInput
{
    public bool MailOn { get; init; }
    public string? ManagerAddresses { get; init; }
    public string? DueSoonDays { get; init; }
    public string? ReminderDaysBefore { get; init; }
    public string? ReminderRepeatDays { get; init; }
    public string? MaximumDocumentMegabytes { get; init; }

    public static RulesInput From(Rules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        return new RulesInput
        {
            MailOn = rules.MailOn,
            ManagerAddresses = string.Join('\n', rules.ManagerAddresses),
            DueSoonDays = Text(rules.DueSoonDays),
            ReminderDaysBefore = string.Join(", ", rules.ReminderDaysBefore.Select(Text)),
            ReminderRepeatDays = Text(rules.ReminderRepeatDays),
            MaximumDocumentMegabytes = Text(rules.MaximumDocumentMegabytes),
        };

        static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>What cannot be read as a number becomes one that no rule accepts, so it is reported beside its field.</summary>
    public Rules ToRules() => new()
    {
        MailOn = MailOn,
        ManagerAddresses = [.. (ManagerAddresses ?? "").Split(['\n', '\r', ';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)],
        DueSoonDays = Number(DueSoonDays),
        ReminderDaysBefore = [.. (ReminderDaysBefore ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Select(Number)],
        ReminderRepeatDays = Number(ReminderRepeatDays),
        MaximumDocumentMegabytes = Number(MaximumDocumentMegabytes),
    };

    private static int Number(string? text) => int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : -1;
}

public sealed class RegoleModel(ReadPanelSettings read, SaveRules save) : PageModel
{
    public RulesInput Input { get; private set; } = new();

    public string Version { get; private set; } = "";

    public bool Saved { get; private set; }

    public string? Problem { get; private set; }

    public IReadOnlyDictionary<string, string> Errors { get; private set; } = new Dictionary<string, string>();

    public IEnumerable<FormField> MailFields =>
    [
        Field(nameof(Input.ManagerAddresses), "Indirizzi per riepilogo e avvisi", Input.ManagerAddresses, "Uno per riga. Ricevono il riepilogo del lunedì, gli strumenti non idonei e i promemoria di chi non ha un responsabile a cui scrivere.")
            with { Type = "textarea", MaximumLength = 5_200 },
        Field(nameof(Input.ReminderDaysBefore), "Promemoria prima della scadenza, in giorni", Input.ReminderDaysBefore, "Separati da virgole. 0 è il giorno stesso.") with { MaximumLength = 60 },
        Field(nameof(Input.ReminderRepeatDays), "Dopo la scadenza, un promemoria ogni quanti giorni", Input.ReminderRepeatDays, "Finché lo strumento non viene tarato.") with { Type = "number", Minimum = 1, Maximum = 90 },
    ];

    public IEnumerable<FormField> CalibrationFields =>
    [
        Field(nameof(Input.DueSoonDays), "Giorni di \"In scadenza\"", Input.DueSoonDays, "Quanti giorni prima uno strumento passa da Valido a In scadenza.") with { Type = "number", Minimum = 1, Maximum = 365 },
        Field(nameof(Input.MaximumDocumentMegabytes), "Dimensione massima dei certificati di una taratura, in MB", Input.MaximumDocumentMegabytes, "Tutti insieme, se sono più di uno.")
            with { Type = "number", Minimum = 1, Maximum = (int)(CalibrationDocument.MaximumBytes / (1024 * 1024)) },
    ];

    public async Task OnGetAsync(bool salvato, CancellationToken cancellationToken)
    {
        var stored = await read.RulesAsync(cancellationToken);
        (Input, Version, Saved) = (RulesInput.From(stored.Value), stored.Version, salvato);
    }

    public async Task<IActionResult> OnPostAsync([FromForm(Name = "")] RulesInput input, [FromForm] string? version, CancellationToken cancellationToken)
    {
        (Input, Version) = (input, version ?? "");
        try
        {
            await save.ExecuteAsync(input.ToRules(), Version, cancellationToken);
            return RedirectToPage(new { salvato = true });
        }
        catch (InvalidFieldsException error)
        {
            Errors = error.Problems;
        }
        catch (BusinessRuleException error)
        {
            Problem = error.Message;
        }

        return Page();
    }

    private FormField Field(string name, string label, string? value, string? help) =>
        new(name, label, value) { Required = name != nameof(Input.ManagerAddresses), Help = help, Error = Errors.GetValueOrDefault(name) };
}
