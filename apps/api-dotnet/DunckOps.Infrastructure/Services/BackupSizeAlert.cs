using DunckOps.Application.Interfaces;
using DunckOps.Domain.Entities;
using DunckOps.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Infrastructure.Services;

internal static class BackupSizeAlert
{
    public static async Task UpdateAsync(IApplicationDbContext context, IAlertNotificationService notifications, Guid companyId,
        Guid databaseId, string databaseName, Guid? point, long? bytes, int? limitMiB, CancellationToken ct)
    {
        var alert = await context.Alerts.FirstOrDefaultAsync(a => a.CompanyId == companyId && a.ResourceId == databaseId &&
            a.ResourceType == "database" && a.Type == AlertType.BackupSizeExceeded && a.ResolvedAt == null, ct);
        if (point == null)
        {
            if (alert == null) return;
            alert.ResolvedAt = DateTime.UtcNow;
            await context.SaveChangesAsync(ct);
            return;
        }
        var pt = $"Retenção suspensa em {databaseName}. O backup {point} ocupa {bytes} bytes e excede o limite de {limitMiB} MiB. Aumente ou remova o limite na política para retomar a expiração.";
        var en = $"Retention suspended on {databaseName}. Backup {point} uses {bytes} bytes and exceeds the {limitMiB} MiB limit. Increase or clear the policy limit to resume expiration.";
        if (alert?.Message == pt) return;
        if (alert == null)
        {
            alert = new Alert { CompanyId = companyId, ResourceId = databaseId, ResourceType = "database",
                Type = AlertType.BackupSizeExceeded, Severity = AlertSeverity.Warning };
            context.Alerts.Add(alert);
        }
        alert.Message = pt;
        alert.MessageEn = en;
        await context.SaveChangesAsync(ct);
        await notifications.DispatchAlertNotificationAsync(alert, ct);
    }
}
