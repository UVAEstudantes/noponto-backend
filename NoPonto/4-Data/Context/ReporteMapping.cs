using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoPonto.Domain.Entities;

namespace NoPonto.Data;

public sealed class ReporteMapping : IEntityTypeConfiguration<Reporte>
{
    public void Configure(EntityTypeBuilder<Reporte> e)
    {
        e.ToTable("Reportes", t =>
        {
            t.HasCheckConstraint("CK_Reportes_Estado",
                "\"Estado\" IN ('novo','lido','resolvido')");
            t.HasCheckConstraint("CK_Reportes_Tipo",
                "\"Tipo\" IN ('problema','sugestao','outro')");
        });
        e.HasKey(x => x.Id);
        e.Property(x => x.Tipo).HasMaxLength(20).HasDefaultValue("problema").IsRequired();
        e.Property(x => x.Titulo).HasMaxLength(120).IsRequired();
        e.Property(x => x.Texto).HasMaxLength(1000).IsRequired();
        e.Property(x => x.VersaoApp).HasMaxLength(40);
        e.Property(x => x.Plataforma).HasMaxLength(40);
        e.Property(x => x.Contexto).HasMaxLength(500);
        e.Property(x => x.ModeloAparelho).HasMaxLength(80);
        e.Property(x => x.VersaoSistema).HasMaxLength(40);
        e.Property(x => x.TipoRede).HasMaxLength(20);
        e.Property(x => x.UltimaFuncionalidade).HasMaxLength(120);
        e.Property(x => x.FluxoLogs).HasMaxLength(4000);
        e.Property(x => x.PermissaoNotificacao).HasMaxLength(30);
        e.Property(x => x.Tema).HasMaxLength(10);
        e.Property(x => x.TamanhoTela).HasMaxLength(30);
        e.Property(x => x.Resposta).HasMaxLength(500);
        e.Property(x => x.Estado).HasMaxLength(20).HasDefaultValue("novo").IsRequired();
        e.HasIndex(x => new { x.Estado, x.CriadoEm });
    }
}
