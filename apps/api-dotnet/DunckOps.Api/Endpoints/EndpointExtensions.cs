using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using System.Reflection;

namespace DunckOps.Api.Endpoints;

public static class EndpointExtensions
{
    public static IServiceCollection AddEndpoints(this IServiceCollection services)
    {
        var endpointTypes = Assembly.GetExecutingAssembly().GetTypes()
            .Where(t => typeof(IEndpoint).IsAssignableFrom(t) && !t.IsInterface && !t.IsAbstract);

        foreach (var type in endpointTypes)
        {
            services.AddTransient(typeof(IEndpoint), type);
        }

        return services;
    }

    // Account, member, SSO and company management stay browser-session only: these handlers check the stored role,
    // so an API token (even one capped at "user") would otherwise act with its creator's full role.
    public static TBuilder DenyApiKeys<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
            context.HttpContext.User.FindFirst("apiKeyId") is null ? await next(context)
                : throw new DunckOps.Application.Common.Exceptions.ForbiddenException(
                    DunckOps.Application.Common.Helpers.LocalizedText.Select(
                        "Tokens de API não podem gerenciar conta, membros ou empresa. Use uma sessão no navegador.",
                        "API tokens cannot manage the account, members or company. Use a browser session."),
                    "api_key.session_required"));

    public static IApplicationBuilder MapEndpoints(this WebApplication app)
    {
        var endpoints = app.Services.GetServices<IEndpoint>();

        foreach (var endpoint in endpoints)
        {
            endpoint.MapEndpoint(app);
        }

        return app;
    }
}
