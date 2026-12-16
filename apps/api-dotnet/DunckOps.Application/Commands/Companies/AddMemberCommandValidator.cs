using System;
using FluentValidation;

namespace DunckOps.Application.Commands.Companies;

public class AddMemberCommandValidator : AbstractValidator<AddMemberCommand>
{
    public AddMemberCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome é obrigatório.", "Name is required."))
            .MaximumLength(160).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Nome deve ter no máximo 160 caracteres.", "Name must contain at most 160 characters."));

        RuleFor(x => x.Email)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("E-mail é obrigatório.", "E-mail is required."))
            .EmailAddress().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("E-mail inválido.", "Invalid email."))
            .MaximumLength(255).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("E-mail deve ter no máximo 255 caracteres.", "E-mail must contain at most 255 characters."));

        RuleFor(x => x.Password)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha é obrigatória.", "Password is required."))
            .MinimumLength(6).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Senha deve ter no mínimo 6 caracteres.", "Password must contain at least 6 characters."));

        RuleFor(x => x.Role)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Perfil é obrigatório.", "Role is required."))
            .Must(x => x.Equals("owner", StringComparison.OrdinalIgnoreCase)
                || x.Equals("admin", StringComparison.OrdinalIgnoreCase)
                || x.Equals("user", StringComparison.OrdinalIgnoreCase))
            .WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Perfil deve ser owner, admin ou user.", "Role must be owner, admin or user."));

        RuleFor(x => x.AccessScope)
            .NotEmpty().WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Escopo de acesso é obrigatório.", "Access scope is required."))
            .Must(x => x.Equals("alldatabases", StringComparison.OrdinalIgnoreCase) || x.Equals("selecteddatabases", StringComparison.OrdinalIgnoreCase)).WithMessage(_ => DunckOps.Application.Common.Helpers.LocalizedText.Select("Escopo de acesso deve ser AllDatabases ou SelectedDatabases.", "Access scope must be AllDatabases or SelectedDatabases."));
    }
}
