using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using DunckOps.Application.Interfaces;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace DunckOps.Application.Queries.Metrics;

public record GetHostMetricsQuery(Guid CompanyId) : IRequest<GetHostMetricsResultDto>;

public record GetHostMetricsResultDto(
    HostMetricSnapshotDto? Latest,
    List<HostMetricSnapshotDto> History
);

public record HostMetricSnapshotDto(
    Guid Id,
    double CpuUsage,
    long MemoryTotal,
    long MemoryUsed,
    long MemoryFree,
    long DiskTotal,
    long DiskUsed,
    long DiskFree,
    DateTime CollectedAt
);

public class GetHostMetricsQueryHandler : IRequestHandler<GetHostMetricsQuery, GetHostMetricsResultDto>
{
    private readonly IApplicationDbContext _context;

    public GetHostMetricsQueryHandler(IApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<GetHostMetricsResultDto> Handle(GetHostMetricsQuery request, CancellationToken cancellationToken)
    {
        var cutoff = DateTime.UtcNow.AddHours(-2);
        var history = await _context.HostMetricSnapshots
            .AsNoTracking()
            .Where(m => m.CompanyId == request.CompanyId && m.CollectedAt >= cutoff)
            .OrderByDescending(m => m.CollectedAt)
            .ToListAsync(cancellationToken);

        var latest = history.FirstOrDefault();

        var latestDto = latest != null ? MapToDto(latest) : null;
        var historyDto = history.Select(MapToDto).ToList();

        return new GetHostMetricsResultDto(latestDto, historyDto);
    }

    private static HostMetricSnapshotDto MapToDto(Domain.Entities.HostMetricSnapshot m)
    {
        return new HostMetricSnapshotDto(
            m.Id,
            m.CpuUsage,
            m.MemoryTotal,
            m.MemoryUsed,
            m.MemoryFree,
            m.DiskTotal,
            m.DiskUsed,
            m.DiskFree,
            m.CollectedAt
        );
    }
}
