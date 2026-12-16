using FluentValidation;

namespace DunckOps.Application.Commands.Auth;

public class LoginCommandValidator : AbstractValidator<LoginCommand>
{
    public LoginCommandValidator()
    {
        RuleFor(x => x.Email)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("E-mail é obrigatório.", "E-mail is required."))
            .EmailAddress().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("E-mail inválido.", "Invalid email."));

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha é obrigatória.", "Password is required."));
    }
}
