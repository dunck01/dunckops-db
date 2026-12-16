using System.Text.RegularExpressions;
using FluentValidation;

namespace DunckOps.Application.Commands.BackupPolicies;

public class CreateBackupPolicyCommandValidator : AbstractValidator<CreateBackupPolicyCommand>
{
    private static readonly Regex CronRegex = new(
        @"^(\S+\s+){4,5}\S+$",
        RegexOptions.Compiled);

    public CreateBackupPolicyCommandValidator()
    {
        RuleFor(x => x.Schedule)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Schedule é obrigatório.", "Schedule is required."))
            .MaximumLength(100).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Schedule deve ter no máximo 100 caracteres.", "Schedule must contain at most 100 characters."))
            .Must(x => CronRegex.IsMatch(x)).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Schedule deve ser um cron válido com 5 ou 6 campos separados por espaços.", "Schedule must be a valid cron with 5 or 6 space-separated fields."));

        RuleFor(x => x.RetentionMode)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("RetentionMode é obrigatório.", "RetentionMode is required."))
            .Must(x => x == "days" || x == "count").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("RetentionMode deve ser 'days' ou 'count'.", "RetentionMode must be 'days' or 'count'."));

        RuleFor(x => x.RetentionValue)
            .InclusiveBetween(1, 3650).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("RetentionValue deve estar entre 1 e 3650.", "RetentionValue must be between 1 and 3650."));

        RuleFor(x => x.WalIntervalSeconds)
            .InclusiveBetween(60, 86400).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("WalIntervalSeconds deve estar entre 60 e 86400.", "WalIntervalSeconds must be between 60 and 86400."));
    }
}
