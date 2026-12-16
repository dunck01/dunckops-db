using System;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;
using OtpNet;

namespace DunckOps.Application.Commands.Auth;

public record SetupMfaCommand(Guid UserId) : IRequest<SetupMfaResultDto>;

public record SetupMfaResultDto(string SecretKey, string QrCodeUri);

public class SetupMfaCommandHandler : IRequestHandler<SetupMfaCommand, SetupMfaResultDto>
{
    private readonly IApplicationDbContext _context;

    public SetupMfaCommandHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<SetupMfaResultDto> Handle(SetupMfaCommand request, CancellationToken cancellationToken)
    {
        var user = await _context.Users.FindAsync(new object[] { request.UserId }, cancellationToken);
        if (user == null)
            throw new DunckOps.Domain.Exceptions.BusinessException("User not found");

        if (user.IsMfaEnabled)
            throw new DunckOps.Domain.Exceptions.BusinessException("MFA is already enabled");

        // Generate a new base32 secret
        var key = KeyGeneration.GenerateRandomKey(20);
        var base32Secret = Base32Encoding.ToString(key);

        // We save it in the DB, but we do NOT set IsMfaEnabled = true yet.
        // It will only be set to true when they verify for the first time.
        // However, User.EnableMfa() currently sets it to true immediately.
        user.SetPendingMfaSecret(base32Secret);
        _context.Users.Update(user);
        await _context.SaveChangesAsync(cancellationToken);
        
        var qrCodeUri = $"otpauth://totp/DunckOps:{user.Email}?secret={base32Secret}&issuer=DunckOps";

        return new SetupMfaResultDto(base32Secret, qrCodeUri);
    }
}
