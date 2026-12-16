using MediatR;
using System;

namespace DunckOps.Application.Commands.Companies;

public record UpdateCompanyCommand(
    Guid CompanyId,
    Guid UserId,
    string? Name,
    string? Slug,
    string? CoolifyUrl,
    string? CoolifyApiKey
) : IRequest<UpdateCompanyResult>;

public record UpdateCompanyResult(
    Guid Id,
    string Name,
    string Slug,
    string Status,
    string? CoolifyUrl
);
