using FluentValidation;

namespace DunckOps.Application.Commands.ControlPlane;

public class CreateProjectCommandValidator : AbstractValidator<CreateProjectCommand>
{
    public CreateProjectCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome é obrigatório.", "Name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome deve ter no máximo 160 caracteres.", "Name must contain at most 160 characters."));

        RuleFor(x => x.Slug)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Slug é obrigatório.", "Slug is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Slug deve ter no máximo 160 caracteres.", "Slug must contain at most 160 characters."))
            .Matches("^[a-z0-9][a-z0-9-]*[a-z0-9]$").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Slug deve conter apenas letras minúsculas, números e hifens.", "Slug must contain lowercase letters, numbers and hyphens only."));
    }
}
