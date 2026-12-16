using FluentValidation;

namespace DunckOps.Application.Commands.Jobs;

public class TriggerJobCommandValidator : AbstractValidator<TriggerJobCommand>
{
    public TriggerJobCommandValidator()
    {
        RuleFor(x => x.Type)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Tipo é obrigatório.", "Type is required."))
            .MaximumLength(50).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Tipo deve ter no máximo 50 caracteres.", "Type must contain at most 50 characters."));

        RuleFor(x => x.PayloadJson)
            .MaximumLength(50000).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("PayloadJson deve ter no máximo 50000 caracteres.", "PayloadJson must contain at most 50000 characters."))
            .When(x => x.PayloadJson != null);

        RuleFor(x => x.QueueName)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("QueueName é obrigatório.", "QueueName is required."))
            .MaximumLength(50).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("QueueName deve ter no máximo 50 caracteres.", "QueueName must contain at most 50 characters."));

        RuleFor(x => x.MaxRetries)
            .InclusiveBetween(0, 10).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("MaxRetries deve estar entre 0 e 10.", "MaxRetries must be between 0 and 10."));
    }
}
