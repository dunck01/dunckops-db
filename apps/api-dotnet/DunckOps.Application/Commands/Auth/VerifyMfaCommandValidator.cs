using FluentValidation;

namespace DunckOps.Application.Commands.Auth;

public class VerifyMfaCommandValidator : AbstractValidator<VerifyMfaCommand>
{
    public VerifyMfaCommandValidator()
    {
        RuleFor(x => x.UserId)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Usuário é obrigatório.", "User is required."));

        RuleFor(x => x.Code)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Código de autenticação é obrigatório.", "Authentication code is required."))
            .Matches("^[0-9]{6}$").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Código de autenticação deve conter 6 dígitos.", "Authentication code must contain 6 digits."));
    }
}
