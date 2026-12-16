using FluentValidation;

namespace DunckOps.Application.Commands.SqlClient;

public class ExecuteSqlCommandValidator : AbstractValidator<ExecuteSqlCommand>
{
    public ExecuteSqlCommandValidator()
    {
        RuleFor(x => x.Query)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Query é obrigatória.", "Query is required."))
            .MaximumLength(50000).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Query deve ter no máximo 50000 caracteres.", "Query must contain at most 50000 characters."));

        RuleFor(x => x.DatabaseId)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("DatabaseId é obrigatório.", "DatabaseId is required."));
    }
}
