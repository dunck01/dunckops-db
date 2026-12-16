using FluentValidation;

namespace DunckOps.Application.Commands.ControlPlane;

public class CreateServerCommandValidator : AbstractValidator<CreateServerCommand>
{
    public CreateServerCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome é obrigatório.", "Name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome deve ter no máximo 160 caracteres.", "Name must contain at most 160 characters."));

        RuleFor(x => x.Host)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Host é obrigatório.", "Host is required."))
            .MaximumLength(255).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Host deve ter no máximo 255 caracteres.", "Host must contain at most 255 characters."));

        RuleFor(x => x.SshPort)
            .InclusiveBetween(1, 65535).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Porta SSH deve estar entre 1 e 65535.", "SSH port must be between 1 and 65535."));

        RuleFor(x => x.SshUser)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Usuário SSH é obrigatório.", "SSH user is required."))
            .MaximumLength(100).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Usuário SSH deve ter no máximo 100 caracteres.", "SSH user must contain at most 100 characters."));

        RuleFor(x => x.SshKey)
            .MaximumLength(10000).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Chave SSH deve ter no máximo 10000 caracteres.", "SSH key must contain at most 10000 characters."))
            .When(x => !string.IsNullOrEmpty(x.SshKey));

        RuleFor(x => x.SshPassword)
            .MaximumLength(500).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha SSH deve ter no máximo 500 caracteres.", "SSH password must contain at most 500 characters."))
            .When(x => !string.IsNullOrEmpty(x.SshPassword));

        RuleFor(x => x.ExpectedFingerprint)
            .Cascade(CascadeMode.Stop)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Confirme o fingerprint SSH antes de cadastrar o servidor.",
                "Confirm the SSH fingerprint before registering the server."))
            .Matches(@"\ASHA256:[A-Za-z0-9+/]{43}\z")
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select(
                "Fingerprint SSH inválido. Use o formato SHA256 exibido pelo SSH.",
                "Invalid SSH fingerprint. Use the SHA256 format displayed by SSH."));
    }
}
