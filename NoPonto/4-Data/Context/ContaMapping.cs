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
        e.ToTable(t =>
        {
            t.HasCheckConstraint("CK_ContasUsuarios_AvatarTipo",
                "\"AvatarTipo\" IN ('iniciais','opcao')");
            t.HasCheckConstraint("CK_ContasUsuarios_AvatarOpcao",
                "\"AvatarOpcao\" IS NULL OR \"AvatarOpcao\" IN " +
                "('onibus','vlt','trem','barca','ponto')");
            t.HasCheckConstraint("CK_ContasUsuarios_Avatar",
                "(\"AvatarTipo\" = 'opcao') = (\"AvatarOpcao\" IS NOT NULL)");
            t.HasCheckConstraint("CK_ContasUsuarios_PerfilPublico",
                "\"PerfilPublico\" = FALSE OR \"NomePerfil\" IS NOT NULL");
            t.HasCheckConstraint("CK_ContasUsuarios_BannerPerfil",
                "\"BannerPerfil\" IN ('baia','ceu','busao','trilhos','farol')");
            t.HasCheckConstraint("CK_ContasUsuarios_CorBannerPerfil",
                "\"CorBannerPerfil\" IN " +
                "('dourado','azul','verde','turquesa','roxo','coral')");
        });
        e.Property(x => x.PerfilPublico).HasDefaultValue(false);
        e.Property(x => x.MostrarFavoritosPublico).HasDefaultValue(false);
        e.Property(x => x.NomePerfil).HasMaxLength(40);
        e.Property(x => x.Instagram).HasMaxLength(30);
        e.Property(x => x.AvatarTipo).HasMaxLength(10).IsRequired()
            .HasDefaultValue("iniciais");
        e.Property(x => x.AvatarCor).HasMaxLength(7);
        e.Property(x => x.AvatarOpcao).HasMaxLength(10);
        e.Property(x => x.BannerPerfil).HasMaxLength(10).IsRequired()
            .HasDefaultValue("baia");
        e.Property(x => x.CorBannerPerfil).HasMaxLength(10).IsRequired()
            .HasDefaultValue("dourado");
        e.HasIndex(x => x.SuspensaAte);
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

public sealed class ContaDenunciaMapping
    : IEntityTypeConfiguration<ContaDenuncia>
{
    public void Configure(EntityTypeBuilder<ContaDenuncia> e)
    {
        e.ToTable("ContasDenuncias", t =>
        {
            t.HasCheckConstraint("CK_ContasDenuncias_TipoAlvo",
                "\"TipoAlvo\" IN ('comentario','perfil')");
            t.HasCheckConstraint("CK_ContasDenuncias_Status",
                "\"Status\" IN ('pendente','recusada','resolvida')");
            t.HasCheckConstraint("CK_ContasDenuncias_Motivo",
                "\"Motivo\" IN ('spam','ofensivo','assedio'," +
                "'discurso_odio','dados_pessoais','informacao_falsa'," +
                "'nome_inadequado','instagram_inadequado'," +
                "'avatar_inadequado','impersonacao','outro')");
            t.HasCheckConstraint("CK_ContasDenuncias_AcaoDecisao",
                "\"AcaoDecisao\" IS NULL OR \"AcaoDecisao\" IN " +
                "('recusar','ocultar','obrigar_troca_nome'," +
                "'bloquear_avaliacoes','suspender','banir')");
            t.HasCheckConstraint("CK_ContasDenuncias_Decisao",
                "(\"Status\" = 'pendente' AND \"AcaoDecisao\" IS NULL " +
                "AND \"DecididoEm\" IS NULL) OR " +
                "(\"Status\" <> 'pendente' AND \"AcaoDecisao\" IS NOT NULL " +
                "AND \"DecididoEm\" IS NOT NULL)");
            t.HasCheckConstraint("CK_ContasDenuncias_Detalhe",
                "\"Detalhe\" IS NULL OR char_length(\"Detalhe\") <= 280");
        });
        e.HasKey(x => x.Id);
        e.Property(x => x.TipoAlvo).HasMaxLength(10).IsRequired();
        e.Property(x => x.Motivo).HasMaxLength(24).IsRequired();
        e.Property(x => x.Detalhe).HasMaxLength(280);
        e.Property(x => x.NomeExibicaoAlvo).HasMaxLength(20);
        e.Property(x => x.ComentarioAlvo).HasMaxLength(280);
        e.Property(x => x.Status).HasMaxLength(10).IsRequired()
            .HasDefaultValue("pendente");
        e.Property(x => x.AcaoDecisao).HasMaxLength(24);
        e.Property(x => x.ObservacaoDecisao).HasMaxLength(500);
        e.HasIndex(x => new { x.Status, x.CriadoEm });
        e.HasIndex(x => new { x.ContaAlvoId, x.CriadoEm });
        e.HasIndex(x => new { x.DenuncianteContaId, x.CriadoEm });
        // Idempotencia da duplicada: a mesma conta nao abre duas
        // denuncias pendentes do mesmo comentario nem do mesmo
        // perfil. Decidida a primeira, uma nova pode nascer.
        e.HasIndex(x => new { x.DenuncianteContaId, x.AvaliacaoId })
            .IsUnique()
            .HasFilter("\"Status\" = 'pendente' AND \"AvaliacaoId\" IS NOT NULL");
        e.HasIndex(x => new { x.DenuncianteContaId, x.ContaAlvoId })
            .IsUnique()
            .HasFilter("\"Status\" = 'pendente' AND \"TipoAlvo\" = 'perfil'");
        e.HasOne<ContaUsuario>().WithMany()
            .HasForeignKey(x => x.DenuncianteContaId)
            .OnDelete(DeleteBehavior.Restrict);
        e.HasOne<ContaUsuario>().WithMany()
            .HasForeignKey(x => x.ContaAlvoId)
            .OnDelete(DeleteBehavior.Restrict);
        e.HasOne<ContaAvaliacao>().WithMany()
            .HasForeignKey(x => x.AvaliacaoId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}

public sealed class ContaConquistaMapping
    : IEntityTypeConfiguration<ContaConquista>
{
    public void Configure(EntityTypeBuilder<ContaConquista> e)
    {
        e.ToTable("ContasConquistas", t => t.HasCheckConstraint(
            "CK_ContasConquistas_DestaqueOrdem",
            "\"DestaqueOrdem\" IS NULL OR " +
            "(\"DestaqueOrdem\" >= 0 AND \"DestaqueOrdem\" <= 2)"));
        e.HasKey(x => x.Id);
        e.Property(x => x.ConquistaId).HasMaxLength(60).IsRequired();
        // Uma linha por conta e conquista: sincronizar de novo, de
        // outro aparelho, nao duplica nem perde o desbloqueio.
        e.HasIndex(x => new { x.ContaId, x.ConquistaId }).IsUnique();
        // Raridade conta contas por conquista.
        e.HasIndex(x => x.ConquistaId);
        e.HasOne<ContaUsuario>().WithMany()
            .HasForeignKey(x => x.ContaId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
