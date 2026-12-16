using FluentValidation;

namespace DunckOps.Application.Commands.Identity;

public class UpdateCompanyMemberCommandValidator : AbstractValidator<UpdateCompanyMemberCommand>
{
    public UpdateCompanyMemberCommandValidator()
    {
        When(x => x.Name is not null, () =>
        {
            RuleFor(x => x.Name)
                .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome deve ter no máximo 160 caracteres.", "Name must contain at most 160 characters."));
        });

        When(x => x.Role is not null, () =>
        {
            RuleFor(x => x.Role)
                .Must(x => x is "owner" or "admin" or "user").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Perfil deve ser owner, admin ou user.", "Role must be owner, admin or user."));
        });

        When(x => x.AccessScope is not null, () =>
        {
            RuleFor(x => x.AccessScope)
                .Must(x => x is "all" or "custom").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Escopo de acesso deve ser all ou custom.", "Access scope must be all or custom."));
        });

        When(x => x.Status is not null, () =>
        {
            RuleFor(x => x.Status)
                .Must(x => x is "active" or "inactive").WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Status deve ser active ou inactive.", "Status must be active or inactive."));
        });
    }
}
