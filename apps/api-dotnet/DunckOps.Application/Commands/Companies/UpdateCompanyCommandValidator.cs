using FluentValidation;

namespace DunckOps.Application.Commands.Companies;

public class UpdateCompanyCommandValidator : AbstractValidator<UpdateCompanyCommand>
{
    public UpdateCompanyCommandValidator()
    {
        RuleFor(x => x.Name)
            .Must(name => !string.IsNullOrWhiteSpace(name)).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome é obrigatório.", "Name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome deve ter no máximo 160 caracteres.", "Name must contain at most 160 characters."))
            .When(x => x.Name != null);

        RuleFor(x => x.Slug)
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Slug deve ter no máximo 160 caracteres.", "Slug must contain at most 160 characters."))
            .Matches("^[a-z0-9][a-z0-9-]*[a-z0-9]$").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Slug deve conter apenas letras minúsculas, números e hífens.", "Slug must contain lowercase letters, numbers and hyphens only."))
            .When(x => x.Slug != null);

        RuleFor(x => x.CoolifyUrl)
            .MaximumLength(500).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("URL do Coolify deve ter no máximo 500 caracteres.", "Coolify URL must contain at most 500 characters."))
            .When(x => x.CoolifyUrl != null);

        RuleFor(x => x.CoolifyApiKey)
            .MaximumLength(500).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("API Key do Coolify deve ter no máximo 500 caracteres.", "Coolify API Key must contain at most 500 characters."))
            .When(x => x.CoolifyApiKey != null);
    }
}
