using DunckOps.Application.Interfaces;
using DunckOps.Application.Services;
using DunckOps.Infrastructure.Services;
using DunckOps.Infrastructure.Data;
using Microsoft.Extensions.DependencyInjection;

namespace DunckOps.Infrastructure;

public static class EngineSourceDependencyInjection
{
    public static IServiceCollection AddEngineSourceRegistration(this IServiceCollection services)
    {
        services.AddScoped<IEngineDbContext>(provider => provider.GetRequiredService<ApplicationDbContext>());
        services.AddScoped<ICompanyQuotaLock, CompanyQuotaLock>();
        services.AddScoped<IEngineSourceRegistry, EngineSourceRegistry>();
        services.AddScoped<IEnginePitrReader, EnginePitrReader>();
        services.AddScoped<EngineInitialProtectionJobs>();
        services.AddScoped<IEngineInitialProtectionJobs>(provider => provider.GetRequiredService<EngineInitialProtectionJobs>());
        services.AddScoped<IEngineDatabaseRestoreJobs, EngineDatabaseRestoreJobs>();
        services.AddHttpClient<IEngineRegistrationAgent, EngineRegistrationAgent>()
            .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
        return services;
    }
}
