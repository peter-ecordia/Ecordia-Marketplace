using EcordiaAssess.Data.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EcordiaAssess.Data;

public static class Setup
{
    /// <summary>The database, services, payments (Stripe, or simulated on a development copy with no key), email and jobs.</summary>
    public static IServiceCollection AddAssess(this IServiceCollection services, IConfiguration config, IHostEnvironment env)
    {
        services.AddSingleton<ScopeInterceptor>();
        services.AddDbContext<AssessDb>((sp, o) => o
            .UseSqlServer(config.GetConnectionString("Sql") ?? throw new InvalidOperationException("ConnectionStrings:Sql is not set."),
                sql => sql.EnableRetryOnFailure(3))
            .AddInterceptors(sp.GetRequiredService<ScopeInterceptor>()));

        services.Configure<SiteOptions>(config.GetSection("Site"));
        services.Configure<EmailOptions>(config.GetSection("Email"));
        services.Configure<JobOptions>(config.GetSection("Jobs"));
        services.Configure<RegisterFeedOptions>(config.GetSection(RegisterFeedOptions.Section));
        services.Configure<PaymentOptions>(config.GetSection(PaymentOptions.Section));
        services.Configure<MessagingOptions>(config.GetSection("Messaging"));
        services.PostConfigure<PaymentOptions>(o => o.TestMode = env.IsDevelopment() && string.IsNullOrWhiteSpace(o.SecretKey));

        services.AddHttpClient();
        services.AddHttpClient("webhooks", c => c.Timeout = TimeSpan.FromSeconds(15));
        services.AddHttpClient("registers", c => { c.Timeout = TimeSpan.FromMinutes(10); c.DefaultRequestHeaders.UserAgent.ParseAdd("EcordiaAssess/1.0"); });
        services.AddHttpClient<StripePayments>();
        services.AddHttpClient<SendGridEmailSender>();
        services.AddSingleton<FakePayments>();
        services.AddScoped<IPayments>(sp => sp.GetRequiredService<IOptions<PaymentOptions>>().Value.TestMode
            ? sp.GetRequiredService<FakePayments>() : sp.GetRequiredService<StripePayments>());
        services.AddScoped<IEmailSender>(sp => string.IsNullOrWhiteSpace(sp.GetRequiredService<IOptions<EmailOptions>>().Value.SendGridApiKey)
            ? ActivatorUtilities.CreateInstance<DevFolderEmailSender>(sp) : sp.GetRequiredService<SendGridEmailSender>());

        services.AddScoped<SettingsService>();
        services.AddScoped<Notifier>();
        services.AddScoped<BookingService>();
        services.AddScoped<AssessorService>();
        services.AddScoped<CentreService>();
        services.AddScoped<PlatformService>();
        services.AddScoped<PartnerService>();
        services.AddScoped<DisputeService>();
        services.AddScoped<IncentiveService>();
        services.AddScoped<RegisterSyncService>();
        services.AddScoped<MessagingService>();
        services.AddSingleton<IVirusScanner, VirusScanner>();
        services.AddHttpClient("push", c => c.Timeout = TimeSpan.FromSeconds(15));
        // Browser push: real Web Push when keys are configured; a development copy writes pushes to dev-emails/push.
        services.AddScoped<IPushSender>(sp =>
        {
            var o = sp.GetRequiredService<IOptions<MessagingOptions>>().Value;
            var keys = PushKeys ??= VapidKeys.LoadAsync(sp.GetRequiredService<AssessDb>(), o, env.IsDevelopment(), CancellationToken.None).GetAwaiter().GetResult();
            return env.IsDevelopment() || keys is null
                ? new DevPushSender(keys, sp.GetRequiredService<IOptions<EmailOptions>>(), sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DevPushSender>>())
                : new WebPushSender(sp.GetRequiredService<IHttpClientFactory>().CreateClient("push"), keys, o.PushSubject);
        });
        services.AddSingleton<AssessJobs>();
        return services;
    }

    private static VapidKeys? PushKeys;

    public static IServiceCollection AddAssessJobs(this IServiceCollection services) => services.AddHostedService<JobsHost>();
}
