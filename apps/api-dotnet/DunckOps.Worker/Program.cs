using Hangfire;
using Hangfire.PostgreSql;
using DunckOps.Application;
using DunckOps.Infrastructure;
using DunckOps.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System.Net;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Prometheus;
using Serilog;
using System.Diagnostics.Metrics;
using DunckOps.Application.Common.Observability;
using DunckOps.Application.Interfaces;

Log.Logger = new LoggerConfiguration()
    .WriteTo.Console()
    .CreateBootstrapLogger();

var builder = WebApplication.CreateBuilder(args);
var remoteBackupOnly = string.Equals(builder.Configuration["REMOTE_POSTGRES_BACKUP_WORKER_ONLY"], "true", StringComparison.OrdinalIgnoreCase);
var remoteBackupEnabled = string.Equals(builder.Configuration["REMOTE_POSTGRES_BACKUPS_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);

// Configurar Serilog
builder.Host.UseSerilog((context, services, configuration) => configuration
    .ReadFrom.Configuration(context.Configuration)
    .ReadFrom.Services(services)
    .MinimumLevel.Override("Microsoft.EntityFrameworkCore.Database.Command", Serilog.Events.LogEventLevel.Warning)
    .Enrich.FromLogContext()
    .WriteTo.Console());

var connectionString = ResolvePostgresConnectionString(builder.Configuration, builder.Environment);

builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseNpgsql(connectionString));

builder.Services.AddApplication();
builder.Services.AddInfrastructure();
builder.Services.AddHostedService<DunckOps.Worker.Services.ServerAgentConnectionMonitor>();
builder.Services.AddEngineSourceRegistration();
builder.Services.AddEnginePersistence<DunckOps.Infrastructure.Services.EngineJobPersistence>();
if (!remoteBackupOnly) builder.Services.AddHostedService<DunckOps.Worker.Services.RealTimeHostMetricsService>();
if (remoteBackupEnabled) builder.Services.AddHostedService<DunckOps.Worker.Services.RemotePostgresBackupPump>();
if (remoteBackupEnabled && bool.TryParse(builder.Configuration["REMOTE_POSTGRES_PROTECTION_ENABLED"], out var protectionEnabled) && protectionEnabled)
{
    builder.Services.AddHostedService<DunckOps.Worker.Services.RemotePostgresProtectionPump>();
    builder.Services.AddHostedService<DunckOps.Worker.Services.RemotePostgresRecoveryPump>();
}
builder.Services.AddSingleton<ICurrentUserService, WorkerCurrentUserService>();

// Shared handlers require the Hangfire client registration, even in dedicated-only mode.
// Only the server below consumes queues; dedicated-only mode never starts that server.
builder.Services.AddHangfire(config => config
    .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
    .UseSimpleAssemblyNameTypeSerializer()
    .UseRecommendedSerializerSettings()
    .UsePostgreSqlStorage(c => c.UseNpgsqlConnection(connectionString)));

if (!remoteBackupOnly)
{
    builder.Services.AddHangfireServer(options =>
    {
        options.ServerName = $"worker-{Environment.MachineName}";
        var configuredWorkers = builder.Configuration["Hangfire:WorkerCount"];
        options.WorkerCount = int.TryParse(configuredWorkers, out var workers) && workers > 0
            ? workers
            : Math.Clamp(Environment.ProcessorCount, 2, 8);
        options.Queues = new[] { "critical", "restore", "backup", "replication", "default" };
    });
}

// Configurar OpenTelemetry
var otlpEndpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"];
// Console telemetry is opt-in even in Development: cumulative metric dumps and EF spans
// can exhaust small self-hosted disks. Structured application warnings remain enabled.
var consoleTelemetry = builder.Environment.IsDevelopment() &&
    string.Equals(builder.Configuration["OTEL_CONSOLE_EXPORTER_ENABLED"], "true", StringComparison.OrdinalIgnoreCase);
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing =>
    {
        tracing
            .AddSource("DunckOps.Worker")
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddEntityFrameworkCoreInstrumentation();

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
            tracing.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
        else if (consoleTelemetry)
            tracing.AddConsoleExporter();
    })
    .WithMetrics(metrics =>
    {
        metrics
            .AddAspNetCoreInstrumentation()
            .AddHttpClientInstrumentation()
            .AddMeter(DunckOpsMetrics.MeterName);

        if (!string.IsNullOrWhiteSpace(otlpEndpoint))
            metrics.AddOtlpExporter(o => o.Endpoint = new Uri(otlpEndpoint));
        else if (consoleTelemetry)
            metrics.AddConsoleExporter();
    });

// Configurar Health Checks
builder.Services.AddHealthChecks()
    .AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(), tags: new[] { "live", "ready" })
    .Add(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckRegistration(
        "postgres-main",
        new DunckOps.Infrastructure.Health.PostgresConnectionHealthCheck(connectionString),
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Unhealthy,
        new[] { "db", "postgresql", "ready" }))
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

// Configurar porta (Padrão 5099 para não conflitar com a API na 5000)
var port = builder.Configuration["PORT"] ?? "5099";
var bindAddress = builder.Configuration["WORKER_BIND_ADDRESS"];
builder.WebHost.ConfigureKestrel(options =>
{
    if (string.IsNullOrWhiteSpace(bindAddress) || bindAddress == "*")
        options.ListenAnyIP(int.Parse(port));
    else if (IPAddress.TryParse(bindAddress, out var address))
        options.Listen(address, int.Parse(port));
    else
        throw new InvalidOperationException("WORKER_BIND_ADDRESS must be an IP address or '*'.");
});

if (!remoteBackupOnly)
{
    builder.Services.AddHealthChecks().Add(new Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckRegistration(
        "hangfire", new DunckOps.Infrastructure.Health.HangfireHealthCheck(),
        Microsoft.Extensions.Diagnostics.HealthChecks.HealthStatus.Degraded, new[] { "hangfire", "background-jobs", "ready" }));
    builder.Services.AddHostedService<DunckOps.Worker.Services.RecurringJobRegistrationService>();
}
if (remoteBackupEnabled)
    builder.Services.AddHealthChecks().AddCheck<DunckOps.Worker.Services.RemotePostgresBackupWorkerHealth>("remote-postgres-backup-worker", tags: new[] { "ready" });
if (remoteBackupOnly && !remoteBackupEnabled) throw new InvalidOperationException("Dedicated remote backup worker mode requires remote backups enabled.");
var app = builder.Build();

var exposePrometheusMetrics = app.Environment.IsDevelopment() || string.Equals(app.Configuration["EXPOSE_PUBLIC_METRICS"], "true", StringComparison.OrdinalIgnoreCase);

app.UseSerilogRequestLogging();

if (exposePrometheusMetrics)
{
    app.UseHttpMetrics();
}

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

app.MapGet("/", () => $"DunckOps Worker Observability Endpoint active on port {port}");

app.Run();

static string ResolvePostgresConnectionString(IConfiguration configuration, IHostEnvironment environment)
{
    var configured = configuration.GetConnectionString("DefaultConnection");
    if (!string.IsNullOrWhiteSpace(configured))
    {
        return configured;
    }

    var databaseUrl = configuration["DATABASE_URL"];
    if (!string.IsNullOrWhiteSpace(databaseUrl))
    {
        return ConvertPostgresUrlToConnectionString(databaseUrl);
    }

    if (environment.IsProduction())
    {
        throw new InvalidOperationException("ConnectionStrings__DefaultConnection or DATABASE_URL must be configured in Production.");
    }

    return "Host=localhost;Port=54329;Database=pitr;Username=pitr;Password=pitr-local";
}

static string ConvertPostgresUrlToConnectionString(string value)
{
    if (!value.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
        !value.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
    {
        return value;
    }

    var uri = new Uri(value);
    var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(uri.Query);
    var parts = new List<string>
    {
        $"Host={uri.Host}",
        $"Port={(uri.IsDefaultPort ? 5432 : uri.Port)}",
        $"Database={Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'))}",
        $"Username={Uri.UnescapeDataString(uri.UserInfo.Split(':')[0])}"
    };

    var password = uri.UserInfo.Contains(':') ? uri.UserInfo.Split(':', 2)[1] : "";
    parts.Add($"Password={Uri.UnescapeDataString(password)}");

    if (query.TryGetValue("sslmode", out var sslMode))
    {
        parts.Add($"Ssl Mode={sslMode}");
    }

    return string.Join(';', parts) + ';';
}

sealed class WorkerCurrentUserService : DunckOps.Application.Interfaces.ICurrentUserService
{
    public Guid? UserId => null;
    public Guid? CompanyId => null;
}
