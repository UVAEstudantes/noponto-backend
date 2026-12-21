using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoPonto.Domain.Entities;

namespace NoPonto.Data;

public sealed class AppVersaoAnunciadaMapping : IEntityTypeConfiguration<AppVersaoAnunciada>
{
    public void Configure(EntityTypeBuilder<AppVersaoAnunciada> e)
    {
        e.ToTable("AppVersoesAnunciadas", t =>
        {
            t.HasCheckConstraint("CK_AppVersoesAnunciadas_Tamanho",
                "\"TamanhoBytes\" IS NULL OR \"TamanhoBytes\" > 0");
            t.HasCheckConstraint("CK_AppVersoesAnunciadas_Sha256",
                "\"Sha256\" IS NULL OR \"Sha256\" ~ '^[0-9a-f]{64}$'");
        });
        e.HasKey(x => x.Id);
        e.Property(x => x.Versao).HasMaxLength(40).IsRequired();
        e.Property(x => x.Url).HasMaxLength(1000).IsRequired();
        e.Property(x => x.UrlApk).HasMaxLength(1000);
        e.Property(x => x.Sha256).HasMaxLength(64);
        // Uma linha por versao: a trava da idempotencia do anuncio.
        e.HasIndex(x => x.Versao).IsUnique();
        e.HasIndex(x => x.CriadoEmUtc);
    }
}
