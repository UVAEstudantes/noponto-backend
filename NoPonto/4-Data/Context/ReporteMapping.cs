using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoPonto.Domain.Entities;

namespace NoPonto.Data;

public sealed class ReporteMapping : IEntityTypeConfiguration<Reporte>
{
    public void Configure(EntityTypeBuilder<Reporte> e)
    {
        e.ToTable("Reportes", t =>
            t.HasCheckConstraint("CK_Reportes_Estado",
                "\"Estado\" IN ('novo','lido','resolvido')"));
        e.HasKey(x => x.Id);
        e.Property(x => x.Texto).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Contato).HasMaxLength(200);
        e.Property(x => x.VersaoApp).HasMaxLength(40);
        e.Property(x => x.Plataforma).HasMaxLength(40);
        e.Property(x => x.Contexto).HasMaxLength(500);
        e.Property(x => x.Estado).HasMaxLength(20).HasDefaultValue("novo").IsRequired();
        e.HasIndex(x => new { x.Estado, x.CriadoEm });
    }
}
