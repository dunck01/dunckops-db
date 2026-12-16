using DunckOps.Api.Helpers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using FluentAssertions;
using Xunit;

namespace DunckOps.Api.Tests.Helpers;

public class ConnectionStringHelperTests
{
    private class TestHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "Test";
        public string ContentRootPath { get; set; } = "";
        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }

    private static IConfiguration CreateConfig(Dictionary<string, string?>? values = null)
    {
        var builder = new ConfigurationBuilder();
        if (values != null)
            builder.AddInMemoryCollection(values);
        return builder.Build();
    }

    [Fact]
    public void Resolve_WithConfig_ReturnsConfig()
    {
        var config = CreateConfig(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=db;Database=mydb;Username=user;Password=pass"
        });
        var env = new TestHostEnvironment();

        var result = ConnectionStringHelper.ResolvePostgresConnectionString(config, env);

        result.Should().Be("Host=db;Database=mydb;Username=user;Password=pass");
    }

    [Fact]
    public void Resolve_WithDatabaseUrl_ReturnsConnectionString()
    {
        var config = CreateConfig(new Dictionary<string, string?>
        {
            ["DATABASE_URL"] = "postgresql://user:pass@host:5432/mydb"
        });
        var env = new TestHostEnvironment();

        var result = ConnectionStringHelper.ResolvePostgresConnectionString(config, env);

        result.Should().Contain("Host=host");
        result.Should().Contain("Database=mydb");
        result.Should().Contain("Username=user");
        result.Should().Contain("Password=pass");
    }

    [Fact]
    public void Resolve_NoConfigDev_ReturnsFallback()
    {
        var config = CreateConfig();
        var env = new TestHostEnvironment { EnvironmentName = "Development" };

        var result = ConnectionStringHelper.ResolvePostgresConnectionString(config, env);

        result.Should().Contain("Host=localhost");
        result.Should().Contain("Database=pitr");
    }

    [Fact]
    public void Resolve_NoConfigProduction_Throws()
    {
        var config = CreateConfig();
        var env = new TestHostEnvironment { EnvironmentName = "Production" };

        var act = () => ConnectionStringHelper.ResolvePostgresConnectionString(config, env);

        act.Should().Throw<InvalidOperationException>()
            .WithMessage("*must be configured*");
    }

    [Fact]
    public void Convert_PostgresUrl_ParsesCorrectly()
    {
        var result = ConnectionStringHelper.ConvertPostgresUrlToConnectionString(
            "postgresql://admin:secret@db.example.com:5432/appdb?sslmode=require");

        result.Should().Contain("Host=db.example.com");
        result.Should().Contain("Port=5432");
        result.Should().Contain("Database=appdb");
        result.Should().Contain("Username=admin");
        result.Should().Contain("Password=secret");
        result.Should().Contain("Ssl Mode=require");
    }

    [Fact]
    public void Convert_DefaultPort_Uses5432()
    {
        var result = ConnectionStringHelper.ConvertPostgresUrlToConnectionString(
            "postgresql://user:pass@localhost/appdb");

        result.Should().Contain("Port=5432");
    }

    [Fact]
    public void Convert_NonPostgresUrl_ReturnsAsIs()
    {
        var plain = "Host=localhost;Database=test";
        var result = ConnectionStringHelper.ConvertPostgresUrlToConnectionString(plain);

        result.Should().Be(plain);
    }

    [Fact]
    public void Resolve_ConfigTakesPrecedenceOverDatabaseUrl()
    {
        var config = CreateConfig(new Dictionary<string, string?>
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=config;Database=configdb",
            ["DATABASE_URL"] = "postgresql://user:pass@urlhost/db"
        });
        var env = new TestHostEnvironment();

        var result = ConnectionStringHelper.ResolvePostgresConnectionString(config, env);

        result.Should().Be("Host=config;Database=configdb");
    }
}