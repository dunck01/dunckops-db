using FluentValidation;

namespace DunckOps.Application.Commands.Companies;

public class UpdateMemberCommandValidator : AbstractValidator<UpdateMemberCommand>
{
    public UpdateMemberCommandValidator()
    {
        RuleFor(x => x.Role)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Perfil é obrigatório.", "Role is required."))
            .Must(x => x.Equals("owner", System.StringComparison.OrdinalIgnoreCase)
                || x.Equals("admin", System.StringComparison.OrdinalIgnoreCase)
                || x.Equals("user", System.StringComparison.OrdinalIgnoreCase))
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Perfil deve ser owner, admin ou user.", "Role must be owner, admin or user."));

        RuleFor(x => x.AccessScope)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Escopo de acesso é obrigatório.", "Access scope is required."))
            .Must(x => x.Equals("alldatabases", System.StringComparison.OrdinalIgnoreCase) || x.Equals("selecteddatabases", System.StringComparison.OrdinalIgnoreCase)).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Escopo de acesso deve ser AllDatabases ou SelectedDatabases.", "Access scope must be AllDatabases or SelectedDatabases."));
    }
}
