namespace DunckOps.Application.Interfaces;

public sealed record RemotePostgresSeedResult(int RowCount, string ChecksumMd5);

public interface IRemotePostgresSeeder
{
    Task<RemotePostgresSeedResult?> SeedAsync(RemotePostgresTarget target, CancellationToken ct);
    Task<RemotePostgresSeedResult?> InspectFixtureAsync(RemotePostgresTarget target, CancellationToken ct);
}
