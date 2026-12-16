using FluentValidation;

namespace DunckOps.Application.Commands.ControlPlane;

public class UpdateStorageConfigCommandValidator : AbstractValidator<UpdateStorageConfigCommand>
{
    public UpdateStorageConfigCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome é obrigatório.", "Name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome deve ter no máximo 160 caracteres.", "Name must contain at most 160 characters."));

        RuleFor(x => x.Provider)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Provider é obrigatório.", "Provider is required."))
            .MaximumLength(50).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Provider deve ter no máximo 50 caracteres.", "Provider must contain at most 50 characters."));

        RuleFor(x => x).Custom((command, context) =>
        {
            var problem = StorageConfigRules.Check(command.Provider, command.Endpoint, command.Bucket, command.AccessKeyId,
                command.SecretAccessKey, command.HostKeyFingerprint, requireCredentials: false);
            if (problem != null) context.AddFailure(problem);
        });

        RuleFor(x => x.Region)
            .MaximumLength(50).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Region deve ter no máximo 50 caracteres.", "Region must contain at most 50 characters."))
            .When(x => !string.IsNullOrEmpty(x.Region));

        RuleFor(x => x.Prefix)
            .MaximumLength(200).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Prefix deve ter no máximo 200 caracteres.", "Prefix must contain at most 200 characters."))
            .When(x => !string.IsNullOrEmpty(x.Prefix));
    }
}
