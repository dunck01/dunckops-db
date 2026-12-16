using DunckOps.Application.Interfaces;
using DunckOps.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;

namespace DunckOps.Infrastructure;

public static class EnginePersistenceRegistration
{
    // Persistence implementation must own atomic transitions, outbox recovery and catalog publication.
    public static IServiceCollection AddEnginePersistence<TPersistence>(this IServiceCollection services)
        where TPersistence : class, IEngineJobPersistence
    {
        services.AddScoped<IEngineJobPersistence, TPersistence>();
        services.AddScoped<IEngineJobAdmission, EngineJobAdmission>();
        services.AddScoped<IEngineJobQueue, EngineJobQueue>();
        services.AddScoped<EngineJobExecutor>();
        services.AddScoped<IEngineArtifactTransport, EngineArtifactTransport>();
        services.AddScoped<IEngineArtifactStore, EngineArtifactStore>();
        services.AddScoped<IEngineCatalogService, EngineCatalogService>();
        return services;
    }
}
