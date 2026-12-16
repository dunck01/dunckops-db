using FluentValidation;

namespace DunckOps.Application.Commands.Backups;

public class StartBackupCommandValidator : AbstractValidator<StartBackupCommand>
{
    public StartBackupCommandValidator()
    {
        RuleFor(x => x.DatabaseInstanceId)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("ID da instância de banco de dados é obrigatório.", "Database instance ID is required."));

        RuleFor(x => x.BackupType)
            .Must(x => string.IsNullOrWhiteSpace(x)
                || x.Equals("full", StringComparison.OrdinalIgnoreCase)
                || x.Equals("wal", StringComparison.OrdinalIgnoreCase))
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Tipo de backup deve ser 'full' ou 'wal'.", "Backup type must be 'full' or 'wal'."));
    }
}
