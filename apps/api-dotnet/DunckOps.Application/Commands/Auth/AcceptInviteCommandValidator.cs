using FluentValidation;

namespace DunckOps.Application.Commands.Auth;

public class AcceptInviteCommandValidator : AbstractValidator<AcceptInviteCommand>
{
    public AcceptInviteCommandValidator()
    {
        RuleFor(x => x.Token)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Token do convite é obrigatório.", "Invitation token is required."));

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha é obrigatória.", "Password is required."))
            .MinimumLength(8).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha deve ter pelo menos 8 caracteres.", "Password must contain at least 8 characters."));
    }
}
