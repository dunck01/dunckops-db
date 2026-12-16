using FluentValidation;

namespace DunckOps.Application.Commands.Restores;

public class CreateRestoreJobCommandValidator : AbstractValidator<CreateRestoreJobCommand>
{
    public CreateRestoreJobCommandValidator()
    {
        RuleFor(x => x.RestorePoint)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Ponto de restauração é obrigatório.", "Restore point is required."))
            .MaximumLength(50).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Ponto de restauração deve ter no máximo 50 caracteres.", "Restore point must contain at most 50 characters."));

        RuleFor(x => x.TargetName)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome do destino é obrigatório.", "Destination name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome do destino deve ter no máximo 160 caracteres.", "Destination name must contain at most 160 characters."));

        When(x => x.TargetConnectionString is not null, () =>
        {
            RuleFor(x => x.TargetConnectionString)
                .MaximumLength(2000).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Connection string deve ter no máximo 2000 caracteres.", "Connection string must contain at most 2000 characters."));
        });

        When(x => x.BranchDatabaseName is not null, () =>
        {
            RuleFor(x => x.BranchDatabaseName)
                .MaximumLength(63).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome do banco deve ter no máximo 63 caracteres.", "Database name must contain at most 63 characters."));
        });

        When(x => x.BranchUsername is not null, () =>
        {
            RuleFor(x => x.BranchUsername)
                .MaximumLength(63).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Usuário deve ter no máximo 63 caracteres.", "User must contain at most 63 characters."));
        });

        When(x => x.BranchPassword is not null, () =>
        {
            RuleFor(x => x.BranchPassword)
                .MinimumLength(8).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha deve ter no mínimo 8 caracteres.", "Password must contain at least 8 characters."))
                .MaximumLength(128).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha deve ter no máximo 128 caracteres.", "Password must contain at most 128 characters."));
        });
    }
}
