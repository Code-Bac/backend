using CodeBac.Domain.Entities;
using FluentAssertions;

namespace CodeBac.Domain.Tests;

public class ParentLinkingCodeTests
{
    [Fact]
    public void IsValidAt_EnforcesUsedRevokedAndNullableExpiry()
    {
        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);

        new ParentLinkingCode { IsUsed = false, RevokedAt = null, ExpiresAt = null }
            .IsValidAt(now).Should().BeTrue("unused, unrevoked codes never expire by default");

        new ParentLinkingCode { IsUsed = false, RevokedAt = null, ExpiresAt = now.AddMinutes(5) }
            .IsValidAt(now).Should().BeTrue();

        new ParentLinkingCode { IsUsed = true, RevokedAt = null, ExpiresAt = null }
            .IsValidAt(now).Should().BeFalse();

        new ParentLinkingCode { IsUsed = false, RevokedAt = now.AddMinutes(-1), ExpiresAt = null }
            .IsValidAt(now).Should().BeFalse();

        new ParentLinkingCode { IsUsed = false, RevokedAt = null, ExpiresAt = now.AddMinutes(-1) }
            .IsValidAt(now).Should().BeFalse();
    }
}

