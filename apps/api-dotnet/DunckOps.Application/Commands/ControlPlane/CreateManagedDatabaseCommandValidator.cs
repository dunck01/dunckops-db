using FluentValidation;

namespace DunckOps.Application.Commands.ControlPlane;

public class CreateManagedDatabaseCommandValidator : AbstractValidator<CreateManagedDatabaseCommand>
{
    public CreateManagedDatabaseCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome é obrigatório.", "Name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome deve ter no máximo 160 caracteres.", "Name must contain at most 160 characters."));

        RuleFor(x => x.NewUser)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Novo usuário é obrigatório.", "New user is required."))
            .MaximumLength(63).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Novo usuário deve ter no máximo 63 caracteres.", "New user must contain at most 63 characters."))
            .Matches("^[a-zA-Z_][a-zA-Z0-9_]*$").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Novo usuário deve ser um nome de usuário PostgreSQL válido.", "New user must be a valid PostgreSQL username."));

        RuleFor(x => x.NewPassword)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nova senha é obrigatória.", "New password is required."))
            .MinimumLength(8).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nova senha deve ter no mínimo 8 caracteres.", "New password must contain at least 8 characters."))
            .MaximumLength(128).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nova senha deve ter no máximo 128 caracteres.", "New password must contain at most 128 characters."));
    }
}
