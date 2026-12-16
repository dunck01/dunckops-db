using System.Text.RegularExpressions;
using FluentValidation;

namespace DunckOps.Application.Commands.BackupPolicies;

public class UpdateBackupPolicyCommandValidator : AbstractValidator<UpdateBackupPolicyCommand>
{
    private static readonly Regex CronRegex = new(
        @"^(\S+\s+){4,5}\S+$",
        RegexOptions.Compiled);

    public UpdateBackupPolicyCommandValidator()
    {
        RuleFor(x => x.Schedule)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Schedule é obrigatório.", "Schedule is required."))
            .MaximumLength(100).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Schedule deve ter no máximo 100 caracteres.", "Schedule must contain at most 100 characters."))
            .Must(x => CronRegex.IsMatch(x)).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Schedule deve ser um cron válido com 5 ou 6 campos separados por espaços.", "Schedule must be a valid cron with 5 or 6 space-separated fields."));

        RuleFor(x => x.RetentionMode)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("RetentionMode é obrigatório.", "RetentionMode is required."))
            .Must(x => x == "days" || x == "count" || x == "gfs").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("RetentionMode deve ser 'days', 'count' ou 'gfs'.", "RetentionMode must be 'days', 'count' or 'gfs'."));

        RuleFor(x => x.MaxBackupMiB).GreaterThan(0)
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("O limite por backup deve ser positivo.", "The per-backup limit must be positive."));
        RuleFor(x => x.GfsDaily).NotNull().InclusiveBetween(1, 90)
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("GFS: dias deve estar entre 1 e 90.", "GFS: days must be between 1 and 90."))
            .When(x => x.RetentionMode == "gfs");
        RuleFor(x => x.GfsWeekly).InclusiveBetween(0, 52)
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("GFS: semanas deve estar entre 0 e 52.", "GFS: weeks must be between 0 and 52."))
            .When(x => x.RetentionMode == "gfs" && x.GfsWeekly.HasValue);
        RuleFor(x => x.GfsMonthly).InclusiveBetween(0, 36)
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("GFS: meses deve estar entre 0 e 36.", "GFS: months must be between 0 and 36."))
            .When(x => x.RetentionMode == "gfs" && x.GfsMonthly.HasValue);
        RuleFor(x => x.GfsHourly).InclusiveBetween(0, 168)
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("GFS: horas deve estar entre 0 e 168.", "GFS: hours must be between 0 and 168."))
            .When(x => x.RetentionMode == "gfs" && x.GfsHourly.HasValue);
        RuleFor(x => x.GfsYearly).InclusiveBetween(0, 10)
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("GFS: anos deve estar entre 0 e 10.", "GFS: years must be between 0 and 10."))
            .When(x => x.RetentionMode == "gfs" && x.GfsYearly.HasValue);

        RuleFor(x => x.RetentionValue)
            .InclusiveBetween(1, 3650).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("RetentionValue deve estar entre 1 e 3650.", "RetentionValue must be between 1 and 3650."));

        RuleFor(x => x.WalIntervalSeconds)
            .InclusiveBetween(60, 86400).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("WalIntervalSeconds deve estar entre 60 e 86400.", "WalIntervalSeconds must be between 60 and 86400."));
    }
}
