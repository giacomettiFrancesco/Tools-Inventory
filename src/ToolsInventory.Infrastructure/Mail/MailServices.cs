using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ToolsInventory.Application;
using ToolsInventory.Application.Appearance;
using ToolsInventory.Application.Mail;
using ToolsInventory.Infrastructure.Appearance;

namespace ToolsInventory.Infrastructure.Mail;

public static class MailServices
{
    /// <summary>The mail as the site and the jobs both need it. The caller, the database and the unit of work are theirs.</summary>
    public static IServiceCollection AddMail(this IServiceCollection services, MailOptions options, KeyProtection protection)
    {
        services.TryAddSingleton(options); // The tests bring their own.
        services.AddSingleton<IMailLimits>(s => s.GetRequiredService<MailOptions>());
        services.TryAddSingleton(protection);
        services.AddScoped<IPanelSettings, PanelSettingsStore>();
        services.AddScoped<ISecretProtector, SecretProtector>();
        services.AddScoped<IAppearanceStore, AppearanceStore>();
        services.AddScoped<INoticeStore, NoticeStore>();
        services.AddScoped<IOutbox, Outbox>();
        services.AddScoped<IMailTransport, SmtpTransport>();
        services.AddScoped<MailComposer>();
        services.AddScoped<SendReminders>();
        services.AddScoped<SendWeeklySummary>();
        services.AddScoped<DeliverMail>();
        services.AddScoped<NotSuitableNotice>();
        services.AddSingleton<IClock, RomeClock>();
        return services;
    }
}
