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
                "\"Tipo\" IN ('problema','sugestao','pergunta','linha_faltando','outro')");
            t.HasCheckConstraint("CK_Reportes_Categoria",
                "\"Categoria\" IS NULL OR \"Categoria\" IN ('horario_eta','veiculo_nao_passou','parada_linha_errada','tarifa_pagamento','radar_notificacao','mapa','travou_fechou','linha_faltando','parada_faltando','informacao_errada','duvida_uso','melhoria','nova_funcao','outro')");
            t.HasCheckConstraint("CK_Reportes_Quando",
                "\"Quando\" IS NULL OR \"Quando\" IN ('agora','hoje','outro_dia')");
            t.HasCheckConstraint("CK_Reportes_Frequencia",
                "\"Frequencia\" IS NULL OR \"Frequencia\" IN ('uma_vez','as_vezes','sempre')");
            t.HasCheckConstraint("CK_Reportes_Impacto",
                "\"Impacto\" IS NULL OR \"Impacto\" IN ('impede','atrapalha','detalhe')");
            t.HasCheckConstraint("CK_Reportes_Nota",
                "\"Nota\" IS NULL OR (\"Nota\" >= 1 AND \"Nota\" <= 5)");
            t.HasCheckConstraint("CK_Reportes_Prioridade",
                "\"Prioridade\" IN ('baixa','media','alta')");
            t.HasCheckConstraint("CK_Reportes_Diagnostico",
                "\"Diagnostico\" IS NULL OR jsonb_typeof(\"Diagnostico\") = 'object'");
            t.HasCheckConstraint("CK_Reportes_ContextoEstruturado",
                "\"ContextoEstruturado\" IS NULL OR jsonb_typeof(\"ContextoEstruturado\") = 'object'");
            t.HasCheckConstraint("CK_Reportes_Tags",
                "\"Tags\" IS NULL OR jsonb_typeof(\"Tags\") = 'array'");
        });
        e.HasKey(x => x.Id);
        e.Property(x => x.Tipo).HasMaxLength(20).HasDefaultValue("problema").IsRequired();
        e.Property(x => x.Categoria).HasMaxLength(40);
        e.Property(x => x.Titulo).HasMaxLength(120).IsRequired();
        e.Property(x => x.Texto).HasMaxLength(1000).IsRequired();
        e.Property(x => x.Quando).HasMaxLength(20);
        e.Property(x => x.Frequencia).HasMaxLength(20);
        e.Property(x => x.Impacto).HasMaxLength(20);
        e.Property(x => x.VersaoApp).HasMaxLength(40);
        e.Property(x => x.Plataforma).HasMaxLength(40);
        e.Property(x => x.Contexto).HasMaxLength(500);
        e.Property(x => x.ContextoEstruturado).HasColumnType("jsonb");
        e.Property(x => x.ModalContexto).HasMaxLength(20);
        e.Property(x => x.LinhaCodigoContexto).HasMaxLength(20);
        e.Property(x => x.Diagnostico).HasColumnType("jsonb");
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
        e.Property(x => x.Prioridade).HasMaxLength(10).HasDefaultValue("media").IsRequired();
        e.Property(x => x.Tags).HasColumnType("jsonb");
        e.Property(x => x.NotaInterna).HasMaxLength(1000);
        e.HasIndex(x => new { x.Estado, x.CriadoEm });
        e.HasIndex(x => new { x.InstalacaoId, x.CriadoEm });
        e.HasIndex(x => new { x.Categoria, x.CriadoEm });
        e.HasIndex(x => new { x.Prioridade, x.Estado, x.CriadoEm });
    }
}

public sealed class ReporteMensagemMapping : IEntityTypeConfiguration<ReporteMensagem>
{
    public void Configure(EntityTypeBuilder<ReporteMensagem> e)
    {
        e.ToTable("ReporteMensagens", t =>
            t.HasCheckConstraint("CK_ReporteMensagens_Autor",
                "\"Autor\" IN ('usuario','equipe')"));
        e.HasKey(x => x.Id);
        e.Property(x => x.Autor).HasMaxLength(10).IsRequired();
        e.Property(x => x.Texto).HasMaxLength(1000).IsRequired();
        e.HasOne<Reporte>().WithMany().HasForeignKey(x => x.ReporteId)
            .OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => new { x.ReporteId, x.CriadoEm });
        // Retry do complemento com a mesma chave nao duplica a mensagem;
        // chave nula (resposta da equipe) nao entra na unicidade.
        e.HasIndex(x => new { x.ReporteId, x.ChaveIdempotencia }).IsUnique();
    }
}

public sealed class ReporteTambemAconteceuMapping
    : IEntityTypeConfiguration<ReporteTambemAconteceu>
{
    public void Configure(EntityTypeBuilder<ReporteTambemAconteceu> e)
    {
        e.ToTable("ReporteTambemAconteceu");
        e.HasKey(x => new { x.ReporteId, x.InstalacaoId });
        e.HasOne<Reporte>().WithMany().HasForeignKey(x => x.ReporteId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ReporteHistoricoMapping : IEntityTypeConfiguration<ReporteHistorico>
{
    public void Configure(EntityTypeBuilder<ReporteHistorico> e)
    {
        e.ToTable("ReporteHistorico", t =>
            t.HasCheckConstraint("CK_ReporteHistorico_TipoEvento",
                "\"TipoEvento\" IN ('criacao','estado','resposta','triagem','complemento')"));
        e.HasKey(x => x.Id);
        e.Property(x => x.TipoEvento).HasMaxLength(20).IsRequired();
        e.Property(x => x.Detalhe).HasMaxLength(500);
        e.HasOne<Reporte>().WithMany().HasForeignKey(x => x.ReporteId)
            .OnDelete(DeleteBehavior.Cascade);
        e.HasIndex(x => new { x.ReporteId, x.CriadoEm });
    }
}
