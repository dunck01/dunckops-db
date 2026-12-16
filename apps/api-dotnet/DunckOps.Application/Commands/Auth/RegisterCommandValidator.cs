using FluentValidation;

namespace DunckOps.Application.Commands.Auth;

public class RegisterCommandValidator : AbstractValidator<RegisterCommand>
{
    public RegisterCommandValidator()
    {
        RuleFor(x => x.CompanyName)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome da empresa é obrigatório.", "Company name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome da empresa deve ter no máximo 160 caracteres.", "Company name must contain at most 160 characters."));

        RuleFor(x => x.AdminName)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome do administrador é obrigatório.", "Administrator name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome do administrador deve ter no máximo 160 caracteres.", "Administrator name must contain at most 160 characters."));

        RuleFor(x => x.AdminEmail)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("E-mail é obrigatório.", "E-mail is required."))
            .EmailAddress().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("E-mail inválido.", "Invalid email."));

        RuleFor(x => x.AdminPassword)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha é obrigatória.", "Password is required."))
            .MinimumLength(8).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha deve ter pelo menos 8 caracteres.", "Password must contain at least 8 characters."));
    }
}
