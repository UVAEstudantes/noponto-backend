using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoPonto.Domain.Entities;

namespace NoPonto.Data;

public sealed class AvisoMapping : IEntityTypeConfiguration<Aviso>
{
    public void Configure(EntityTypeBuilder<Aviso> e)
    {
        e.ToTable("Avisos", t =>
            t.HasCheckConstraint("CK_Avisos_Nivel",
                "\"Nivel\" IN ('informativo','importante','obrigatorio')"));
        e.HasKey(x => x.Id);
        e.Property(x => x.Tipo).HasMaxLength(40).IsRequired();
        e.Property(x => x.Titulo).HasMaxLength(120).IsRequired();
        e.Property(x => x.Mensagem).HasMaxLength(500).IsRequired();
        e.Property(x => x.Url).HasMaxLength(500);
        e.Property(x => x.Nivel).HasMaxLength(20).HasDefaultValue("informativo").IsRequired();
        e.HasIndex(x => new { x.Inicio, x.Fim });
    }
}
