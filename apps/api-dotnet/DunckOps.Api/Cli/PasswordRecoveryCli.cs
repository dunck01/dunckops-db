using System;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using DunckOps.Application.Commands.Auth;
using DunckOps.Domain.Exceptions;
using MediatR;
using Microsoft.Extensions.DependencyInjection;

namespace DunckOps.Api.Cli;

// Server-side account recovery, run inside the API container by someone with root on the host:
//   sudo docker exec -it dunckops-api dunckops reset-password <email> [--disable-mfa] [--lang pt-BR|en]
// It prints a single-use code (and link) that lets the account owner choose a new password at /reset-password.
internal sealed class PasswordRecoveryCli
{
    private readonly string? _email;
    private readonly bool _disableMfa;
    private readonly bool _english;
    private readonly bool _help;

    private PasswordRecoveryCli(string? email, bool disableMfa, bool english, bool help)
    {
        _email = email;
        _disableMfa = disableMfa;
        _english = english;
        _help = help;
    }

    public static PasswordRecoveryCli? Parse(string[] args)
    {
        if (args.Length == 0 || !string.Equals(args[0], "reset-password", StringComparison.OrdinalIgnoreCase))
            return null;

        var rest = args.Skip(1).ToList();
        // Language chosen at install time (DUNCKOPS_LANG), else the container locale; Portuguese only when asked for.
        var language = Environment.GetEnvironmentVariable("DUNCKOPS_LANG");
        if (string.IsNullOrWhiteSpace(language)) language = Environment.GetEnvironmentVariable("LANG");
        var english = !(language ?? string.Empty).StartsWith("pt", StringComparison.OrdinalIgnoreCase);
        var langIndex = rest.FindIndex(a => a == "--lang");
        if (langIndex >= 0 && langIndex + 1 < rest.Count)
        {
            english = rest[langIndex + 1].StartsWith("en", StringComparison.OrdinalIgnoreCase);
            rest.RemoveRange(langIndex, 2);
        }

        var disableMfa = rest.Remove("--disable-mfa");
        var help = rest.Remove("--help") | rest.Remove("-h");
        var email = rest.FirstOrDefault(a => !a.StartsWith('-'));
        return new PasswordRecoveryCli(email, disableMfa, english, help || string.IsNullOrWhiteSpace(email));
    }

    private string L(string portuguese, string english) => _english ? english : portuguese;

    public bool IsHelp => _help;

    // Needs no configuration or database, so it also works outside a configured container.
    public int PrintHelp()
    {
        Console.WriteLine(L(
            "Uso: dunckops reset-password <email> [--disable-mfa] [--lang pt-BR|en]",
            "Usage: dunckops reset-password <email> [--disable-mfa] [--lang pt-BR|en]"));
        Console.WriteLine(L(
            "  Gera um codigo de uso unico (30 min) para a conta escolher uma senha nova em /reset-password.",
            "  Issues a single-use code (30 min) so the account can choose a new password at /reset-password."));
        Console.WriteLine(L(
            "  --disable-mfa  desliga o MFA da conta (quem perdeu o app autenticador configura de novo depois).",
            "  --disable-mfa  turns off the account's MFA (whoever lost the authenticator app sets it up again later)."));
        return string.IsNullOrWhiteSpace(_email) ? 2 : 0;
    }

    public async Task<int> RunAsync(IServiceProvider services)
    {
        var culture = CultureInfo.GetCultureInfo(_english ? "en" : "pt-BR");
        CultureInfo.CurrentCulture = culture;
        CultureInfo.CurrentUICulture = culture;

        try
        {
            using var scope = services.CreateScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var result = await mediator.Send(new IssuePasswordResetCommand(_email!, _disableMfa));

            Console.WriteLine();
            Console.WriteLine(L($"Redefinicao de senha para {result.UserName} ({_email!.Trim().ToLowerInvariant()})",
                $"Password reset for {result.UserName} ({_email!.Trim().ToLowerInvariant()})"));
            Console.WriteLine();
            Console.WriteLine(L("  Codigo: ", "  Code: ") + result.Token);
            Console.WriteLine();
            Console.WriteLine(L(
                "Abra o painel, clique em \"Esqueci minha senha\" e cole o codigo. Ou abra direto:",
                "Open the panel, click \"Forgot password\" and paste the code. Or open directly:"));
            Console.WriteLine($"  http://<{L("endereco-do-painel", "panel-address")}>/reset-password#token={result.Token}");
            Console.WriteLine();
            Console.WriteLine(L(
                $"Vale por {(int)PasswordRecovery.LinkLifetime.TotalMinutes} minutos e uma unica vez. Ao trocar a senha, todas as sessoes abertas desta conta sao encerradas.",
                $"Valid for {(int)PasswordRecovery.LinkLifetime.TotalMinutes} minutes and only once. Changing the password ends every open session of this account."));
            if (result.MfaDisabled)
                Console.WriteLine(L("MFA desligado para esta conta. Configure de novo depois de entrar.",
                    "MFA turned off for this account. Set it up again after signing in."));
            Console.WriteLine(L("Nao compartilhe este codigo: ele da acesso a conta.", "Do not share this code: it grants access to the account."));
            return 0;
        }
        catch (BusinessException ex)
        {
            Console.Error.WriteLine(L("ERRO: ", "ERROR: ") + ex.Message);
            return 1;
        }
    }
}
