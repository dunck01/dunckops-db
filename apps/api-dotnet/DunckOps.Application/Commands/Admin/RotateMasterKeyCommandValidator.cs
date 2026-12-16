using FluentValidation;

namespace DunckOps.Application.Commands.Admin;

public class RotateMasterKeyCommandValidator : AbstractValidator<RotateMasterKeyCommand>
{
    public RotateMasterKeyCommandValidator()
    {
        RuleFor(x => x.OldKey)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("OldKey é obrigatório.", "OldKey is required."))
            .MinimumLength(16).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("OldKey deve ter no mínimo 16 caracteres.", "OldKey must contain at least 16 characters."))
            .MaximumLength(500).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("OldKey deve ter no máximo 500 caracteres.", "OldKey must contain at most 500 characters."));

        RuleFor(x => x.NewKey)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("NewKey é obrigatório.", "NewKey is required."))
            .MinimumLength(16).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("NewKey deve ter no mínimo 16 caracteres.", "NewKey must contain at least 16 characters."))
            .MaximumLength(500).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("NewKey deve ter no máximo 500 caracteres.", "NewKey must contain at most 500 characters."));
    }
}
