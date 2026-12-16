using FluentValidation;
using MediatR;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;
using DunckOps.Application.Behaviors;
using DunckOps.Application.Interfaces;
using DunckOps.Application.Services;

namespace DunckOps.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        var assembly = Assembly.GetExecutingAssembly();

        services.AddValidatorsFromAssembly(assembly);
        
        services.AddMediatR(cfg => 
        {
            cfg.RegisterServicesFromAssembly(assembly);
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(CompanyQuotaBehavior<,>));
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(DunckOps.Application.Common.Behaviors.AuditBehavior<,>));
        });

        services.AddSingleton<IPasswordHasher, PasswordHasher>();
        services.AddScoped<IOperationAdmissionService, OperationAdmissionService>();
        services.AddScoped<DunckOps.Application.Commands.EngineSources.EngineSourceHandlers>();

        return services;
    }
}
