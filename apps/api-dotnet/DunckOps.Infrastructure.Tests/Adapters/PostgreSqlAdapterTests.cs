using System;
using System.Reflection;
using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using DunckOps.Infrastructure.Adapters;
using FluentAssertions;
using Npgsql;
using Xunit;

namespace DunckOps.Infrastructure.Tests.Adapters;

public class FakeEncryptionService : IEncryptionService
{
    public Func<string, string>? EncryptFunc { get; set; }
    public Func<string, string>? DecryptFunc { get; set; }

    public string Encrypt(string plainText) => EncryptFunc?.Invoke(plainText) ?? plainText;
    public string Decrypt(string cipherText) => DecryptFunc?.Invoke(cipherText) ?? cipherText;
}

public class PostgreSqlAdapterTests
{
    private readonly FakeEncryptionService _fakeEncryptionService;
    private readonly PostgreSqlAdapter _adapter;

    public PostgreSqlAdapterTests()
    {
        _fakeEncryptionService = new FakeEncryptionService();
        _adapter = new PostgreSqlAdapter(_fakeEncryptionService);
    }

    [Fact]
    public void BuildConnectionString_WithTraditionalHostFormat_ReturnsDecrypted()
    {
        // Arrange
        var connectionString = "Host=myhost;Port=5432;Database=mydb;Username=myuser;Password=mypass";
        _fakeEncryptionService.DecryptFunc = (val) => val == "encrypted-val" ? connectionString : val;

        var secret = new Secret { EncryptedValue = "encrypted-val" };
        var instance = DatabaseInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "test-db", DatabaseProvider.Docker, null, null,
            secret.Id, DatabaseEngine.Postgresql, "myhost", 5432, "mydb");
        
        // EF Core mapping setup
        typeof(DatabaseInstance).GetProperty(nameof(DatabaseInstance.ConnectionSecret))?.SetValue(instance, secret);

        // Act
        var method = typeof(PostgreSqlAdapter).GetMethod("BuildConnectionString", BindingFlags.NonPublic | BindingFlags.Instance);
        var result = method?.Invoke(_adapter, new object[] { instance }) as string;

        // Assert
        var parsed = new NpgsqlConnectionStringBuilder(result);
        parsed.Host.Should().Be("myhost");
        parsed.Port.Should().Be(5432);
        parsed.Database.Should().Be("mydb");
        parsed.Username.Should().Be("myuser");
        parsed.Password.Should().Be("mypass");
        parsed.Timeout.Should().Be(10);
        parsed.CommandTimeout.Should().Be(3);
    }

    [Fact]
    public void BuildConnectionString_WithUriFormat_ReturnsDecrypted()
    {
        // Arrange
        var uriConnString = "postgresql://user:pass@myhost:5432/mydb";
        _fakeEncryptionService.DecryptFunc = (val) => val == "encrypted-val" ? uriConnString : val;

        var secret = new Secret { EncryptedValue = "encrypted-val" };
        var instance = DatabaseInstance.Create(Guid.NewGuid(), Guid.NewGuid(), "test-db", DatabaseProvider.Docker, null, null,
            secret.Id, DatabaseEngine.Postgresql, "myhost", 5432, "mydb");
        
        // EF Core mapping setup
        typeof(DatabaseInstance).GetProperty(nameof(DatabaseInstance.ConnectionSecret))?.SetValue(instance, secret);

        // Act
        var method = typeof(PostgreSqlAdapter).GetMethod("BuildConnectionString", BindingFlags.NonPublic | BindingFlags.Instance);
        var result = method?.Invoke(_adapter, new object[] { instance }) as string;

        // Assert
        var parsed = new NpgsqlConnectionStringBuilder(result);
        parsed.Host.Should().Be("myhost");
        parsed.Port.Should().Be(5432);
        parsed.Database.Should().Be("mydb");
        parsed.Username.Should().Be("user");
        parsed.Password.Should().Be("pass");
        parsed.Timeout.Should().Be(10);
        parsed.CommandTimeout.Should().Be(3);
    }

    [Fact]
    public void BuildConnectionString_WithoutSecret_RejectsConnection()
    {
        // Arrange
        var instance = DatabaseInstance.Create(
            Guid.NewGuid(), 
            Guid.NewGuid(), 
            "test-db", 
            DatabaseProvider.Docker, 
            null, 
            null, 
            Guid.NewGuid(),
            DatabaseEngine.Postgresql,
            "fallback-host",
            9999,
            "fallback-db"
        );

        // Act
        var method = typeof(PostgreSqlAdapter).GetMethod("BuildConnectionString", BindingFlags.NonPublic | BindingFlags.Instance);
        var act = () => method?.Invoke(_adapter, new object[] { instance });

        act.Should().Throw<TargetInvocationException>().WithInnerException<ArgumentException>();
    }
}
