using System.Linq;
using FluentValidation;

namespace DunckOps.Application.Commands.SqlClient;

public class MutateTableRowCommandValidator : AbstractValidator<MutateTableRowCommand>
{
    public MutateTableRowCommandValidator()
    {
        RuleFor(x => x.Operation)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Operação é obrigatória.", "Operation is required."))
            .Must(x => x is "insert" or "update" or "delete").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Operação deve ser insert, update ou delete.", "Operation must be insert, update or delete."));

        RuleFor(x => x.Schema)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Schema é obrigatório.", "Schema is required."))
            .MaximumLength(63).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Schema deve ter no máximo 63 caracteres.", "Schema must contain at most 63 characters."));

        RuleFor(x => x.Table)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Tabela é obrigatória.", "Table is required."))
            .MaximumLength(63).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Tabela deve ter no máximo 63 caracteres.", "Table must contain at most 63 characters."));

        RuleFor(x => x.DatabaseId)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("DatabaseId é obrigatório.", "DatabaseId is required."));

        RuleFor(x => x.Key)
            .NotNull().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Chave é obrigatória.", "Key is required."))
            .Must(key => key is null || key.Count <= 100 && key.Keys.All(IsValidColumnName))
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Chave deve conter no máximo 100 colunas com nomes de até 63 caracteres.", "Key must contain at most 100 columns with names up to 63 characters."))
            .Must((command, key) => command.Operation is not ("update" or "delete") || key is { Count: > 0 })
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Update e delete exigem chave não vazia.", "Update and delete require a non-empty key."));

        RuleFor(x => x.Values)
            .NotNull().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Valores são obrigatórios.", "Values are required."))
            .Must(values => values is null || values.Count <= 100 && values.Keys.All(IsValidColumnName))
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Valores devem conter no máximo 100 colunas com nomes de até 63 caracteres.", "Values must contain at most 100 columns with names up to 63 characters."))
            .Must((command, values) => command.Operation != "update" || values is { Count: > 0 })
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Update exige valores não vazios.", "Update requires non-empty values."));
    }

    private static bool IsValidColumnName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name.Length <= 63;
}
