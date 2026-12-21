using System;
using System.Collections.Generic;

namespace DunckOps.Domain.Entities;

public class User : Entity
{
    public string Name { get; private set; }
    public string Email { get; private set; }
    public string PasswordHash { get; private set; }
    public Enums.UserStatus Status { get; private set; }
    public Enums.SystemRole SystemRole { get; private set; }

    private User() { } // For EF Core

    public static User Create(string name, string email, string passwordHash, Enums.SystemRole systemRole = Enums.SystemRole.Customer)
    {
        return new User
        {
            Name = name,
            Email = email,
            PasswordHash = passwordHash,
            Status = Enums.UserStatus.Active,
            SystemRole = systemRole
        };
    }

    public void UpdateStatus(Enums.UserStatus newStatus)
    {
        Status = newStatus;
        MarkAsUpdated();
    }

    public void PromoteToSystemAdmin()
    {
        if (SystemRole == Enums.SystemRole.SystemAdmin) return;
        SystemRole = Enums.SystemRole.SystemAdmin;
        MarkAsUpdated();
    }

    public void UpdateName(string newName)
    {
        Name = newName;
        MarkAsUpdated();
    }



    public void UpdateEmail(string newEmail)
    {
        Email = newEmail;
        MarkAsUpdated();
    }

    public void UpdatePassword(string newPasswordHash)
    {
        PasswordHash = newPasswordHash;
        RevokeAllSessions();
        MarkAsUpdated();
    }

    public bool IsMfaEnabled { get; private set; }
    public string? MfaSecret { get; private set; }
    public int FailedLoginAttempts { get; private set; }
    public DateTime? LockedOutUntil { get; private set; }
    public DateTime SessionsValidAfter { get; private set; } = DateTime.UtcNow;

    public void EnableMfa(string secret)
    {
        IsMfaEnabled = true;
        MfaSecret = secret;
        MarkAsUpdated();
    }

    public void DisableMfa()
    {
        IsMfaEnabled = false;
        MfaSecret = null;
        MarkAsUpdated();
    }

    public void SetPendingMfaSecret(string secret)
    {
        MfaSecret = secret;
        MarkAsUpdated();
    }

    public void RecordFailedLogin(int maxAttempts, int lockoutMinutesBase)
    {
        FailedLoginAttempts++;
        if (FailedLoginAttempts >= maxAttempts)
        {
            int multiplier = (int)Math.Pow(2, FailedLoginAttempts - maxAttempts);
            LockedOutUntil = DateTime.UtcNow.AddMinutes(lockoutMinutesBase * multiplier);
        }
        MarkAsUpdated();
    }

    public void RecordSuccessfulLogin()
    {
        FailedLoginAttempts = 0;
        LockedOutUntil = null;
        MarkAsUpdated();
    }

    public void RevokeAllSessions()
    {
        SessionsValidAfter = DateTime.UtcNow;
        MarkAsUpdated();
    }

    public ICollection<CompanyMember> Memberships { get; set; } = new List<CompanyMember>();
    public ICollection<AuditLog> AuditLogs { get; set; } = new List<AuditLog>();
    public ICollection<DatabaseAccess> DatabaseAccess { get; set; } = new List<DatabaseAccess>();
    public ICollection<AuthSession> AuthSessions { get; set; } = new List<AuthSession>();
    public ICollection<PasswordResetToken> PasswordResetTokens { get; set; } = new List<PasswordResetToken>();
}
