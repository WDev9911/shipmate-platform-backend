using System.Net.Http.Headers;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using ShipMate.Application.Interfaces.Repositories;
using ShipMate.Application.Interfaces.Services;
using ShipMate.Infrastructure.Persistence;
using ShipMate.Infrastructure.Persistence.Repositories;
using ShipMate.Infrastructure.Security;
using ShipMate.Infrastructure.Services;
using ShipMate.Infrastructure.Services.Ai;
using ShipMate.Infrastructure.Services.GitHub;
using ShipMate.Infrastructure.Services.Ship;

namespace ShipMate.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("DefaultConnection")));

        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IEmailVerificationTokenRepository, EmailVerificationTokenRepository>();
        services.AddScoped<IPasswordResetTokenRepository, PasswordResetTokenRepository>();
        services.AddScoped<IRefreshTokenRepository, RefreshTokenRepository>();
        services.AddScoped<IGitHubConnectionRepository, GitHubConnectionRepository>();
        services.AddScoped<IAdminActionLogRepository, AdminActionLogRepository>();
        services.AddScoped<IPlatformSettingsRepository, PlatformSettingsRepository>();
        services.AddScoped<IPlatformReportRepository, PlatformReportRepository>();
        services.AddSingleton<IAiCallLogWriter, AiCallLogWriter>();
        services.AddScoped<IWorkspaceRepository, WorkspaceRepository>();
        services.AddScoped<IWorkspaceMemberRepository, WorkspaceMemberRepository>();
        services.AddScoped<IProductDefinitionRepository, ProductDefinitionRepository>();
        services.AddScoped<IFeatureAssignmentRepository, FeatureAssignmentRepository>();
        services.AddScoped<IFeatureChallengeRepository, FeatureChallengeRepository>();
        services.AddScoped<IBuildSubmissionRepository, BuildSubmissionRepository>();
        services.AddScoped<IDriftAlertRepository, DriftAlertRepository>();
        services.AddScoped<IVerificationChecklistRepository, VerificationChecklistRepository>();
        services.AddScoped<IVerificationNeedsFixRepository, VerificationNeedsFixRepository>();
        services.AddScoped<IShipAttemptRepository, ShipAttemptRepository>();
        services.AddScoped<IShipCardRepository, ShipCardRepository>();
        services.AddScoped<IAuditTrailRepository, AuditTrailRepository>();

        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddSingleton<IJwtTokenService, JwtTokenService>();
        services.AddSingleton<IEncryptionService, EncryptionService>();

        services.AddHttpContextAccessor();
        services.AddScoped<ICurrentUserService, CurrentUserService>();

        services.AddMemoryCache();
        services.AddSingleton<IOAuthHandoffStore, OAuthHandoffStore>();
        services.AddSingleton<IGitHubConnectStateStore, GitHubConnectStateStore>();

        services.AddHttpClient<IEmailSender, ResendEmailSender>(client =>
        {
            client.BaseAddress = new Uri("https://api.resend.com/");
            // Well under the frontend's 30 seconds, so it hears that the mail was not sent instead of timing out first.
            client.Timeout = TimeSpan.FromSeconds(10);
            client.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", configuration["Resend:ApiKey"]);
        });

        services.AddHttpClient<IGitHubOAuthService, GitHubOAuthService>();
        services.AddHttpClient<IGitHubAppService, GitHubAppService>();
        services.AddHostedService<BuildAnalysisWorker>();
        services.AddHostedService<VerificationCategorizationWorker>();
        services.AddHostedService<GitHubWebhookWorker>();

        // Not through IHttpClientFactory: each check needs its own handler, which only connects to public addresses
        // and records the certificates it sees.
        services.AddSingleton<IHostAddressResolver, DnsHostAddressResolver>();
        services.AddSingleton<IProductionUrlChecker>(sp => new ProductionUrlChecker(sp.GetRequiredService<IHostAddressResolver>()));

        services.TryAddSingleton(TimeProvider.System);
        services.Configure<GeminiOptions>(configuration.GetSection(GeminiOptions.SectionName));
        services.AddHttpClient<IAiGateway, GeminiAiGateway>((serviceProvider, client) =>
        {
            var geminiOptions = serviceProvider.GetRequiredService<IOptions<GeminiOptions>>().Value;
            client.BaseAddress = new Uri(geminiOptions.BaseUrl);
            client.Timeout = TimeSpan.FromSeconds(geminiOptions.TimeoutSeconds);
        });

        return services;
    }
}
