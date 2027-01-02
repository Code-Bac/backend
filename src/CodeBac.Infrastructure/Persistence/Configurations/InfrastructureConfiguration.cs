using CodeBac.Domain.Entities;
using Microsoft.AspNetCore.DataProtection.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace CodeBac.Infrastructure.Persistence.Configurations;

public class RefreshTokenConfiguration : IEntityTypeConfiguration<RefreshToken>
{
    public void Configure(EntityTypeBuilder<RefreshToken> e)
    {
        e.ToTable("REFRESH_TOKENS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("token_id");
        e.Property(x => x.UserId).HasColumnName("user_id");
        e.Property(x => x.FamilyId).HasColumnName("family_id");
        e.Property(x => x.TokenHash).HasColumnName("token_hash").IsRequired();
        e.Property(x => x.IsRevoked).HasColumnName("is_revoked");
        e.Property(x => x.ExpiresAt).HasColumnName("expires_at");
        e.Property(x => x.FamilyExpiresAt).HasColumnName("family_expires_at");
        e.Property(x => x.CreatedAt).HasColumnName("created_at");
        e.HasIndex(x => x.TokenHash).IsUnique();
        e.HasIndex(x => x.FamilyId);
        e.HasOne(x => x.User).WithMany(x => x.RefreshTokens)
            .HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
    }
}

public class DataProtectionKeyConfiguration : IEntityTypeConfiguration<DataProtectionKey>
{
    public void Configure(EntityTypeBuilder<DataProtectionKey> e)
    {
        e.ToTable("DATA_PROTECTION_KEYS");
        e.HasKey(x => x.Id);
        e.Property(x => x.Id).HasColumnName("id");
        e.Property(x => x.FriendlyName).HasColumnName("friendly_name");
        e.Property(x => x.Xml).HasColumnName("xml");
    }
}
