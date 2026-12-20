using DunckOps.Application.Common.Helpers;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application;
using DunckOps.Infrastructure;
using DunckOps.Api.Endpoints;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;
using System.Text;
using DunckOps.Api.Serialization;
using DunckOps.Api.Helpers;
using DunckOps.Api.Middlewares;
using Serilog;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using OpenTelemetry.Metrics;
using Prometheus;
using DunckOps.Application.Jobs;
using Microsoft.OpenApi;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Localization;
using System.Globalization;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

// `dunckops reset-password <email>` runs a one-off recovery command instead of the web server.
var recoveryCli = DunckOps.Api.Cli.PasswordRecoveryCli.Parse(args);
if (recoveryCli is { IsHelp: true })
{
    Environment.ExitCode = recoveryCli.PrintHelp();
    return;
}
var builder = WebApplication.CreateBuilder(recoveryCli is null ? args : Array.Empty<string>());

builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console());

// Add services to the container.
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Database PITR API",
        Version = "v1",
        Description = "Minimal API for self-hosted backup, PITR, restore and operational observability."
    });
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "Use: Bearer {accessToken}"
    });
});
builder.Services.AddProblemDetails();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    // Change display language only; retain server culture for operational parsing.
    options.DefaultRequestCulture = new RequestCulture(CultureInfo.CurrentCulture, CultureInfo.GetCultureInfo("en"));
    options.SupportedCultures = [options.DefaultRequestCulture.Culture];
    options.AddSupportedUICultures("en", "pt", "pt-BR");
    options.RequestCultureProviders = [new AcceptLanguageHeaderRequestCultureProvider()];
    options.ApplyCurrentCultureToResponseHeaders = true;
});
builder.Services.AddExceptionHandler<DunckOps.Api.Middlewares.GlobalExceptionHandler>();
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.Converters.Add(new NullableGuidJsonConverter());
});
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<DunckOps.Application.Interfaces.ICurrentUserService, DunckOps.Api.Services.CurrentUserService>();

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowAll", policy =>
    {
        var corsOrigins = builder.Configuration["CORS_ORIGINS"] ?? "http://localhost:5173";
        var origins = corsOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        policy.WithOrigins(origins)
              .AllowAnyMethod()
              .AllowAnyHeader()
              .AllowCredentials();
    });
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("operational-read", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirst("sub")?.Value ?? context.User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
            ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    options.OnRejected = (context, _) =>
    {
        context.HttpContext.Response.Headers.RetryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter)
            ? Math.Ceiling(retryAfter.TotalSeconds).ToString(CultureInfo.InvariantCulture) : "60";
        return ValueTask.CompletedTask;
    };
    options.AddFixedWindowLimiter("auth", limiterOptions =>
    {
        limiterOptions.PermitLimit = 10;
        limiterOptions.Window = TimeSpan.FromMinutes(1);
        limiterOptions.QueueLimit = 0;
        limiterOptions.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
    });
    options.AddFixedWindowLimiter("sensitive", limiterOptions =>
    {
        limiterOptions.PermitLimit = 30;
        limiterOptions.Window = TimeSpan.FromMinutes(1);
        limiterOptions.QueueLimit = 0;
        limiterOptions.QueueProcessingOrder = QueueProcessingOrder.OldestFirst;
    });
});

// API tokens (Bearer dko_...) use their own scheme; everything else keeps the session-bound JWT.
builder.Services.AddScoped<DunckOps.Application.Interfaces.IApiKeyScope, DunckOps.Api.Services.HttpApiKeyScope>();
builder.Services.AddAuthentication("DunckOpsAuth")
    .AddPolicyScheme("DunckOpsAuth", "DunckOps", options => options.ForwardDefaultSelector = context =>
        DunckOps.Api.Services.ApiKeyAuthenticationHandler.IsApiKeyRequest(context.Request)
            ? DunckOps.Api.Services.ApiKeyAuthenticationHandler.SchemeName : JwtBearerDefaults.AuthenticationScheme)
    .AddScheme<Microsoft.AspNetCore.Authentication.AuthenticationSchemeOptions, DunckOps.Api.Services.ApiKeyAuthenticationHandler>(
        DunckOps.Api.Services.ApiKeyAuthenticationHandler.SchemeName, null)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = builder.Configuration["Jwt:Issuer"] ?? builder.Configuration["JWT_ISSUER"] ?? "pitr",
            ValidAudience = builder.Configuration["Jwt:Audience"] ?? builder.Configuration["JWT_AUDIENCE"] ?? "pitr",
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(
                builder.Configuration["Jwt:Key"] ?? builder.Configuration["JWT_SECRET"] ?? throw new InvalidOperationException("JWT_SECRET is not configured.")))
        };

        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (context.Request.Cookies.TryGetValue("dcp_access_token", out var token))
                {
                    context.Token = token;
                }
                return Task.CompletedTask;
            },
            OnTokenValidated = async context =>
            {
                var dbContext = context.HttpContext.RequestServices.GetRequiredService<DunckOps.Application.Interfaces.IApplicationDbContext>();

                var principal = context.Principal;
                var userIdString = principal?.FindFirst("userId")?.Value
                    ?? principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value
                    ?? principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Sub)?.Value;
                var companyIdString = principal?.FindFirst("companyId")?.Value;
                var memberIdString = principal?.FindFirst("memberId")?.Value;
                var sessionIdString = principal?.FindFirst("sessionId")?.Value;

                if (!Guid.TryParse(userIdString, out var userId) ||
                    userId == Guid.Empty)
                {
                    context.Fail("Token is missing required user claims.");
                    return;
                }

                if (principal?.FindFirst("mfa_pending")?.Value == "true")
                {
                    var isActiveMfaUser = await dbContext.Users
                        .AnyAsync(u => u.Id == userId && u.Status == DunckOps.Domain.Enums.UserStatus.Active, context.HttpContext.RequestAborted);
                    if (!isActiveMfaUser)
                    {
                        context.Fail("MFA token user is inactive or missing.");
                    }
                    return;
                }

                if (!Guid.TryParse(companyIdString, out var companyId) ||
                    !Guid.TryParse(memberIdString, out var memberId) ||
                    !Guid.TryParse(sessionIdString, out var sessionId))
                {
                    context.Fail("Token is missing required session claims.");
                    return;
                }

                var session = await dbContext.AuthSessions
                    .Include(s => s.User)
                    .Include(s => s.Company)
                    .Include(s => s.Member)
                    .FirstOrDefaultAsync(s => s.Id == sessionId, context.HttpContext.RequestAborted);

                if (session == null ||
                    session.RevokedAt != null ||
                    session.ExpiresAt <= DateTime.UtcNow ||
                    session.UserId != userId ||
                    session.CompanyId != companyId ||
                    session.MemberId != memberId ||
                    session.User.Status != DunckOps.Domain.Enums.UserStatus.Active ||
                    session.Company.Status != DunckOps.Domain.Enums.CompanyStatus.Active ||
                    session.Member.UserId != userId ||
                    session.Member.CompanyId != companyId)
                {
                    context.Fail("Session is invalid, expired or revoked.");
                    return;
                }

                var iatClaim = principal?.FindFirst(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.Iat)?.Value
                    ?? principal?.FindFirst("iat")?.Value;
                if (!long.TryParse(iatClaim, out var iat))
                {
                    context.Fail("Token is missing issued-at claim.");
                    return;
                }

                var tokenIssuedAt = DateTimeOffset.FromUnixTimeSeconds(iat).UtcDateTime;
                if (tokenIssuedAt < session.User.SessionsValidAfter.AddSeconds(-1))
                {
                    context.Fail("Session has been revoked globally.");
                }
            }
        };
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("RequireSystemAdmin", policy =>
        policy.RequireClaim("systemRole", DunckOps.Domain.Enums.SystemRole.SystemAdmin.ToString()));
});

// CSRF protection via ASP.NET Antiforgery
builder.Services.AddAntiforgery(options =>
{
    options.HeaderName = "X-CSRF-TOKEN";
    options.Cookie.HttpOnly = true;
    options.Cookie.SameSite = SameSiteMode.Strict;
    options.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
});

var connectionString = ConnectionStringHelper.ResolvePostgresConnectionString(builder.Configuration, builder.Environment);
if (recoveryCli is not null)
{
    // The control database never uses Kerberos: skip the GSS probe, which prints a missing-library warning in the command output.
    connectionString = new Npgsql.NpgsqlConnectionStringBuilder(connectionString) { GssEncryptionMode = Npgsql.GssEncryptionMode.Disable }.ConnectionString;
}

builder.Services.AddDbContext<ApplicationDbContext>(options =>
{
    options.UseNpgsql(connectionString);
});

builder.Services.AddHealthChecks()
    .AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(), tags: new[] { "live", "ready" })
    .Add(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckRegistration(
        "postgres",
        new DunckOps.Infrastructure.Health.PostgresConnectionHealthCheck(connectionString),
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
        new[] { "db", "postgresql", "ready" }))
    .Add(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckRegistration(
        "hangfire",
        new DunckOps.Infrastructure.Health.HangfireHealthCheck(),
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded,
        new[] { "hangfire", "background-jobs", "ready" }))
    .AddCheck<DunckOps.Infrastructure.Health.StorageHealthCheck>(
        "storage",
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
        new[] { "storage", "s3", "minio", "deep" })
    .AddCheck<DunckOps.Infrastructure.Health.DockerAgentHealthCheck>(
        "docker-agent",
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded,
        new[] { "docker", "vps", "deep" })
    .AddCheck<DunckOps.Infrastructure.Health.TargetDatabasesHealthCheck>(
        "target-databases",
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded,
        new[] { "monitoring", "databases", "deep" })
    .AddCheck<DunckOps.Infrastructure.Health.DiskSpaceHealthCheck>(
        "disk-space",
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded,
        new[] { "system", "infrastructure", "ready" });

builder.Services.AddApplication();
builder.Services.AddInfrastructure();
builder.Services.AddEngineSourceRegistration();
builder.Services.AddEnginePersistence<DunckOps.Infrastructure.Services.EngineJobPersistence>();
builder.Services.AddSignalR();
builder.Services.AddScoped<DunckOps.Application.Interfaces.IJobLogPublisher, DunckOps.Api.Services.JobLogPublisher>();
builder.Services.AddScoped<DunckOps.Application.Interfaces.IMonitoringPublisher, DunckOps.Api.Services.MonitoringPublisher>();

builder.Services.AddEndpoints();

var serviceName = "DunckOps.Api";
var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
var consoleTelemetry = builder.Environment.IsDevelopment() &&
    string.Equals(builder.Configuration["OTEL_CONSOLE_EXPORTER_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService(serviceName))
    .WithTracing(tracing =>
    {
        tracing
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddEntityFrameworkCoreInstrumentation();

        if (consoleTelemetry)
        {
            tracing.AddConsoleExporter();
        }

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            tracing.AddOtlpExporter(opt =>
            {
                opt.Endpoint = new Uri(otlpEndpoint);
            });
        }
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation();

        if (consoleTelemetry)
        {
            metrics.AddConsoleExporter();
        }

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
        {
            metrics.AddOtlpExporter(opt =>
            {
                opt.Endpoint = new Uri(otlpEndpoint);
            });
        }
    });

// Existing installations can publish application-only changes without implicitly
// applying pending EF or Hangfire schema changes during process startup.
var initializeDatabaseOnStartup = builder.Configuration.GetValue("Database:InitializeOnStartup", true);
builder.Services.AddHangfire(config => config
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(c => c.UseNpgsqlConnection(connectionString), new PostgreSqlStorageOptions
    {
        PrepareSchemaIfNecessary = initializeDatabaseOnStartup
    }));

// O Worker dedicado processara a fila do Hangfire

var app = builder.Build();
if (recoveryCli is not null)
{
    Environment.ExitCode = await recoveryCli.RunAsync(app.Services);
    return;
}
if (initializeDatabaseOnStartup)
{
    using var scope = app.Services.CreateScope();
    await DatabaseSeeder.SeedAsync(scope.ServiceProvider);
}
else
{
    app.Logger.LogInformation("Startup database initialization disabled; schema migration and seeding require an explicit operation.");
}

app.UseRequestLocalization();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseSerilogRequestLogging(options =>
{
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        var principal = httpContext.User;
        var userId = principal?.FindFirst("userId")?.Value
            ?? principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        var companyId = principal?.FindFirst("companyId")?.Value;
        var correlationId = httpContext.Items.TryGetValue("CorrelationId", out var cid) ? cid?.ToString() : null;

        if (userId != null) diagnosticContext.Set("UserId", userId);
        if (companyId != null) diagnosticContext.Set("CompanyId", companyId);
        if (correlationId != null) diagnosticContext.Set("CorrelationId", correlationId);
    };
});
app.UseExceptionHandler();
app.UseStatusCodePages(async statusCodeContext =>
{
    var httpContext = statusCodeContext.HttpContext;
    var statusCode = httpContext.Response.StatusCode;

    if (statusCode < 400 || httpContext.Response.HasStarted)
    {
        return;
    }

    var (title, detail, code) = statusCode switch
    {
        StatusCodes.Status400BadRequest => ("Requisição inválida", "A requisição enviada é inválida.", "bad_request"),
        StatusCodes.Status401Unauthorized => ("Não autorizado", "Autenticação necessária.", "unauthorized"),
        StatusCodes.Status403Forbidden => ("Acesso negado", "Você não possui permissão para executar esta ação.", "forbidden"),
        StatusCodes.Status404NotFound => ("Não encontrado", "O recurso solicitado não foi encontrado.", "not_found"),
        StatusCodes.Status429TooManyRequests => (LocalizedText.Select("Muitas requisições", "Too many requests"), LocalizedText.Select("Aguarde antes de tentar novamente.", "Wait before trying again."), "rate_limit.exceeded"),
        StatusCodes.Status409Conflict => ("Conflito", "A operação não pôde ser concluída por conflito de estado.", "conflict"),
        _ => ("Erro interno", "Ocorreu um erro inesperado.", "internal.server_error")
    };

    var problemDetails = new ProblemDetails
    {
        Status = statusCode,
        Title = ErrorLocalization.Title(title),
        Detail = ErrorLocalization.Detail(code, detail),
        Type = $"https://httpstatuses.com/{statusCode}"
    };
    problemDetails.Extensions["traceId"] = httpContext.TraceIdentifier;
    problemDetails.Extensions["code"] = code;

    httpContext.Response.ContentType = "application/problem+json";
    await httpContext.Response.WriteAsJsonAsync(problemDetails);
});

// Expose machine-readable OpenAPI in every environment. Keep the interactive UI development-only.
app.UseSwagger(c =>
{
    c.RouteTemplate = "swagger/{documentName}/swagger.json";
});

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseSwaggerUI();
    app.MapGet("/", (HttpContext context) => Results.Redirect("/swagger"));
}

var exposePrometheusMetrics = app.Environment.IsDevelopment() || string.Equals(app.Configuration["EXPOSE_PUBLIC_METRICS"], "true", StringComparison.OrdinalIgnoreCase);
if (exposePrometheusMetrics)
{
    app.UseHttpMetrics();
}
app.UseHttpsRedirection();
app.UseCors("AllowAll");
app.UseAuthentication();
app.UseRateLimiter();

app.Use(async (context, next) =>
{
    if (SecurityHelper.RequiresCsrfValidation(context.Request))
    {
        var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                title = ErrorLocalization.Title("CSRF inválido"),
                detail = ErrorLocalization.Detail("security.csrf_invalid", "Token CSRF ausente ou inválido."),
                code = "security.csrf_invalid",
                traceId = context.TraceIdentifier
            });
            return;
        }
    }

    await next();
});

app.UseAuthorization();

app.UseHangfireDashboard("/hangfire", new DashboardOptions
{
    Authorization = new[] { new HangfireAuthorizationFilter() }
});

app.MapEndpoints();
app.MapHub<DunckOps.Api.Hubs.JobLogHub>("/hubs/job-logs").RequireAuthorization();
app.MapHub<DunckOps.Api.Hubs.MonitoringHub>("/hubs/monitoring");
app.MapHealthChecks("/live", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live")
}).AllowAnonymous();
app.MapHealthChecks("/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();
app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
}).AllowAnonymous();
app.MapHealthChecks("/health/deep", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = _ => true
}).AllowAnonymous();
if (exposePrometheusMetrics)
{
    app.MapMetrics();
}


// Production guard: DOCKER_ALLOW_ANY_CONTAINER=true is not allowed in Production
if (app.Environment.IsProduction())
{
    var allowAny = app.Configuration["DockerAllowAnyContainer"] ?? app.Configuration["DOCKER_ALLOW_ANY_CONTAINER"];
    if (string.Equals(allowAny, "true", StringComparison.OrdinalIgnoreCase))
    {
        Log.Fatal("FATAL: DOCKER_ALLOW_ANY_CONTAINER=true is not permitted in Production. " +
                  "This setting grants unrestricted Docker access and is a critical security risk. " +
                  "Remove this variable or set it to 'false' before starting the application.");
        Environment.Exit(1);
    }
}

app.Run();
 
