using DunckOps.Domain.Exceptions;
using System.Net;
using DunckOps.Application.Common.Exceptions;
using DunckOps.Application.Common.Interfaces;
using DunckOps.Application.Interfaces;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using DunckOps.Application.Common.Helpers;

namespace DunckOps.Application.Commands.ControlPlane;

public record TestTransientDatabaseConnectionCommand(Guid CompanyId, Guid UserId,
    MySqlConnectionParameters Connection) : IRequest<MySqlConnectionDiagnosticResult>, IAuditableCommand
{
    public string ActionName => "database.test_connection";
    public string EntityType => "DatabaseConnectionDiagnostic";
    public Guid? EntityId => null;
    public object AuditMetadata => new { Connection.Engine, Connection.TlsMode };
    public object? AuditResultMetadata(object? response) => response is MySqlConnectionDiagnosticResult result
        ? new { result.Success, result.ErrorCode } : null;
    public override string ToString() => nameof(TestTransientDatabaseConnectionCommand);
}

public class MySqlConnectionParametersValidator : AbstractValidator<MySqlConnectionParameters>
{
    public MySqlConnectionParametersValidator()
    {
        RuleFor(x => x.Engine).Must(x => x is "postgresql" or "mysql" or "mariadb" or "mongodb" or "cassandra");
        RuleFor(x => x.Host).NotEmpty().MaximumLength(253).Must(IsValidHost);
        RuleFor(x => x.Port).InclusiveBetween(1, 65535);
        RuleFor(x => x.DatabaseName).NotEmpty().MaximumLength(128).Must(NoControlCharacters);
        RuleFor(x => x.Username).NotNull().MaximumLength(128).Must(NoControlCharacters);
        RuleFor(x => x.Username).NotEmpty().When(x => x.Engine != "mongodb");
        RuleFor(x => x.Password).Empty().When(x => x.Engine == "mongodb" && string.IsNullOrEmpty(x.Username))
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Informe o usuário para autenticar com senha.", "Enter a username to authenticate with a password."));
        RuleFor(x => x.Password).NotNull().MaximumLength(4096).Must(NoControlCharacters);
        RuleFor(x => x.AuthenticationSource).MaximumLength(128).Must(NoControlCharacters).When(x => x.AuthenticationSource != null);
        RuleFor(x => x.AuthenticationSource).NotEmpty().When(x => x.Engine == "mongodb");
        RuleFor(x => x.TlsMode).Must(x => x is "verify-full" or "required" or "disabled");
        RuleFor(x => x.DatabaseName).Must(x => System.Text.RegularExpressions.Regex.IsMatch(x ?? "", @"\A[a-zA-Z][a-zA-Z0-9_]{0,47}\z")
                && !(x ?? "").StartsWith("system", StringComparison.OrdinalIgnoreCase))
            .When(x => x.Engine == "cassandra")
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Informe um keyspace Cassandra válido que não seja de sistema.", "Enter a valid non-system Cassandra keyspace."));
        RuleFor(x => x.TlsMode).Equal("disabled").When(x => x.Engine == "cassandra")
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("TLS do protocolo nativo Cassandra ainda não é suportado neste perfil. Use rede privada.", "Cassandra native protocol TLS is not supported by this profile yet. Use a private network."));
    }

    private static bool NoControlCharacters(string? value) => value != null && !value.Any(char.IsControl);

    private static bool IsValidHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host) || host != host.Trim()
            || host.IndexOfAny(['%', '[', ']']) >= 0) return false;
        if (IPAddress.TryParse(host, out var address))
            return host.Contains(':') || host == address.ToString();
        return host.Split('.').All(label => label.Length is > 0 and <= 63
            && char.IsAsciiLetterOrDigit(label[0]) && char.IsAsciiLetterOrDigit(label[^1])
            && label.All(c => char.IsAsciiLetterOrDigit(c) || c == '-'));
    }
}

public class TestTransientDatabaseConnectionCommandValidator : AbstractValidator<TestTransientDatabaseConnectionCommand>
{
    public TestTransientDatabaseConnectionCommandValidator()
    {
        RuleFor(x => x.Connection).NotNull().SetValidator(new MySqlConnectionParametersValidator());
    }
}

public class TestTransientDatabaseConnectionCommandHandler(IAuthorizationService authorization,
    IApplicationDbContext context, IMySqlConnectionDiagnostic diagnostic,
    Microsoft.Extensions.Configuration.IConfiguration configuration)
    : IRequestHandler<TestTransientDatabaseConnectionCommand, MySqlConnectionDiagnosticResult>
{
    public async Task<MySqlConnectionDiagnosticResult> Handle(TestTransientDatabaseConnectionCommand request, CancellationToken cancellationToken)
    {
        if (!await authorization.HasRoleAtLeastAsync(request.CompanyId, request.UserId, "admin", cancellationToken))
            throw new ForbiddenException();

        var company = await context.Companies.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == request.CompanyId, cancellationToken);
        if (company == null || !company.IsActive)
            throw new ForbiddenException();

        return await diagnostic.TestAsync(request.Connection, cancellationToken);
    }
}
