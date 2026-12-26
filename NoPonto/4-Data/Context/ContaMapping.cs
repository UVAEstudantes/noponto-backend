using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using NoPonto.Domain.Entities;

namespace NoPonto.Data;

public sealed class ContaUsuarioMapping : IEntityTypeConfiguration<ContaUsuario>
{
    public void Configure(EntityTypeBuilder<ContaUsuario> e)
    {
        e.ToTable("ContasUsuarios");
        e.HasKey(x => x.Id);
        e.Property(x => x.Nick).HasMaxLength(20);
        e.Property(x => x.NickNormalizado).HasMaxLength(20);
        e.Property(x => x.NomeExibicao).HasMaxLength(20);
        e.Property(x => x.NomeExibicaoNormalizado).HasMaxLength(20);
        e.Property(x => x.SenhaHash).HasMaxLength(512);
        e.Property(x => x.PendenciaMotivo).HasMaxLength(40);
        e.HasIndex(x => x.PendenteAprovacaoAte);
        // Unicidade so entre contas vivas; conta apagada e anonima e
        // nao segura o nick (quem segura e NickReservado).
        e.HasIndex(x => x.NickNormalizado).IsUnique()
            .HasFilter("\"NickNormalizado\" IS NOT NULL AND \"ApagadaEm\" IS NULL");
        // Nome de exibicao unico entre contas vivas. Conta antiga sem
        // nome (null) nao entra no indice. A colisao cruzada login x
        // nome de exibicao nao cabe em indice de uma coluna so: quem
        // fecha e a trava por nome no servico, dentro da transacao.
        e.HasIndex(x => x.NomeExibicaoNormalizado).IsUnique()
            .HasFilter("\"NomeExibicaoNormalizado\" IS NOT NULL AND \"ApagadaEm\" IS NULL");
    }
}

public sealed class ContaSessaoMapping : IEntityTypeConfiguration<ContaSessao>
{
    public void Configure(EntityTypeBuilder<ContaSessao> e)
    {
        e.ToTable("ContasSessoes");
        e.HasKey(x => x.Id);
        e.Property(x => x.TokenHash).HasMaxLength(64).IsRequired();
        e.HasIndex(x => x.TokenHash).IsUnique();
        e.HasIndex(x => new { x.ContaId, x.ExpiraEm });
        e.HasOne<ContaUsuario>().WithMany().HasForeignKey(x => x.ContaId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class NickReservadoMapping : IEntityTypeConfiguration<NickReservado>
{
    public void Configure(EntityTypeBuilder<NickReservado> e)
    {
        e.ToTable("NicksReservados");
        e.HasKey(x => x.NickNormalizado);
        e.Property(x => x.NickNormalizado).HasMaxLength(20).IsRequired();
        e.HasIndex(x => x.ReservadoAte);
    }
}

public sealed class ContaCodigoRecuperacaoMapping
    : IEntityTypeConfiguration<ContaCodigoRecuperacao>
{
    public void Configure(EntityTypeBuilder<ContaCodigoRecuperacao> e)
    {
        e.ToTable("ContasCodigosRecuperacao");
        e.HasKey(x => x.Id);
        e.Property(x => x.CodigoHash).HasMaxLength(64).IsRequired();
        e.HasIndex(x => x.CodigoHash).IsUnique();
        e.HasIndex(x => new { x.ContaId, x.CriadoEm });
        e.HasOne<ContaUsuario>().WithMany().HasForeignKey(x => x.ContaId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ContaFavoritoMapping : IEntityTypeConfiguration<ContaFavorito>
{
    public void Configure(EntityTypeBuilder<ContaFavorito> e)
    {
        e.ToTable("ContasFavoritos", t => t.HasCheckConstraint(
            "CK_ContasFavoritos_TipoAlvo", "\"TipoAlvo\" IN ('linha','parada')"));
        e.HasKey(x => x.Id);
        e.Property(x => x.TipoAlvo).HasMaxLength(10).IsRequired();
        e.Property(x => x.AlvoId).HasMaxLength(120).IsRequired();
        e.Property(x => x.Codigo).HasMaxLength(40);
        e.Property(x => x.Nome).HasMaxLength(200);
        e.Property(x => x.Modal).HasMaxLength(20);
        e.Property(x => x.ModalId).HasMaxLength(80);
        e.HasIndex(x => new { x.ContaId, x.AlvoId }).IsUnique();
        e.HasIndex(x => new { x.ContaId, x.Ordem });
        e.HasOne<ContaUsuario>().WithMany().HasForeignKey(x => x.ContaId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public sealed class ContaAvaliacaoMapping : IEntityTypeConfiguration<ContaAvaliacao>
{
    public void Configure(EntityTypeBuilder<ContaAvaliacao> e)
    {
        e.ToTable("ContasAvaliacoes", t =>
        {
            t.HasCheckConstraint("CK_ContasAvaliacoes_TipoAlvo",
                "\"TipoAlvo\" IN ('linha','parada')");
            t.HasCheckConstraint("CK_ContasAvaliacoes_Nota",
                "\"Nota\" >= 1 AND \"Nota\" <= 5");
            t.HasCheckConstraint("CK_ContasAvaliacoes_Etiquetas",
                "\"Etiquetas\" IS NULL OR jsonb_typeof(\"Etiquetas\") = 'array'");
            t.HasCheckConstraint("CK_ContasAvaliacoes_Comentario",
                "\"Comentario\" IS NULL OR char_length(\"Comentario\") <= 280");
        });
        e.HasKey(x => x.Id);
        e.Property(x => x.TipoAlvo).HasMaxLength(10).IsRequired();
        e.Property(x => x.AlvoId).HasMaxLength(120).IsRequired();
        e.Property(x => x.Modal).HasMaxLength(20);
        e.Property(x => x.Etiquetas).HasColumnType("jsonb");
        e.Property(x => x.Comentario).HasMaxLength(280);
        // Uma avaliacao viva por conta, tipo e alvo: linha e parada
        // com o mesmo id nao se confundem.
        e.HasIndex(x => new { x.ContaId, x.TipoAlvo, x.AlvoId }).IsUnique()
            .HasFilter("\"ApagadoEm\" IS NULL");
        e.HasIndex(x => new { x.TipoAlvo, x.AlvoId, x.AtualizadoEm });
        e.HasOne<ContaUsuario>().WithMany().HasForeignKey(x => x.ContaId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
