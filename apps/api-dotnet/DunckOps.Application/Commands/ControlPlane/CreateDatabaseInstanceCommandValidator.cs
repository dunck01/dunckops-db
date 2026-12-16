using FluentValidation;

namespace DunckOps.Application.Commands.ControlPlane;

public class CreateDatabaseInstanceCommandValidator : AbstractValidator<CreateDatabaseInstanceCommand>
{
    public CreateDatabaseInstanceCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome é obrigatório.", "Name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome deve ter no máximo 160 caracteres.", "Name must contain at most 160 characters."));

        RuleFor(x => x.Provider)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Provider é obrigatório.", "Provider is required."))
            .MaximumLength(50).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Provider deve ter no máximo 50 caracteres.", "Provider must contain at most 50 characters."));

        RuleFor(x => x.ConnectionString)
            .MaximumLength(2000).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("ConnectionString deve ter no máximo 2000 caracteres.", "ConnectionString must contain at most 2000 characters."))
            .When(x => !string.IsNullOrEmpty(x.ConnectionString));

        RuleFor(x => x.Engine)
            .MaximumLength(50).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Engine deve ter no máximo 50 caracteres.", "Engine must contain at most 50 characters."))
            .When(x => !string.IsNullOrEmpty(x.Engine));
    }
}
