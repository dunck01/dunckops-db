using DunckOps.Infrastructure.Services;
using FluentAssertions;

namespace DunckOps.Infrastructure.Tests.Services;

public sealed class BackupIntegrityServiceTests
{
    [Fact]
    public void ComputeManifestHash_IsStableRegardlessOfObjectOrder()
    {
        var first = new[]
        {
            new BackupIntegrityService.Artifact("backup/base.tar", 100, "aaa"),
            new BackupIntegrityService.Artifact("backup/metadata.json", 20, "bbb")
        };
        var reversed = first.Reverse();

        BackupIntegrityService.ComputeManifestHash(first)
            .Should().Be(BackupIntegrityService.ComputeManifestHash(reversed));
    }

    [Fact]
    public void ComputeManifestHash_ChangesWhenContentHashOrSizeChanges()
    {
        var baseline = new[] { new BackupIntegrityService.Artifact("backup/base.tar", 100, "aaa") };
        var changedHash = new[] { new BackupIntegrityService.Artifact("backup/base.tar", 100, "bbb") };
        var changedSize = new[] { new BackupIntegrityService.Artifact("backup/base.tar", 101, "aaa") };

        var hash = BackupIntegrityService.ComputeManifestHash(baseline);
        hash.Should().NotBe(BackupIntegrityService.ComputeManifestHash(changedHash));
        hash.Should().NotBe(BackupIntegrityService.ComputeManifestHash(changedSize));
        hash.Should().MatchRegex("^[0-9a-f]{64}$");
    }
}
