using FluentValidation;

namespace DunckOps.Application.Commands.Jobs;

public class ReprocessJobsBulkCommandValidator : AbstractValidator<ReprocessJobsBulkCommand>
{
    public ReprocessJobsBulkCommandValidator()
    {
        RuleFor(x => x.JobIds)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("JobIds é obrigatório.", "JobIds is required."))
            .Must(x => x.Count <= 100).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("JobIds deve ter no máximo 100 itens.", "JobIds must contain at most 100 items."));
    }
}
