using Microsoft.EntityFrameworkCore;
using NetTopologySuite;
using NoPonto.Domain.Entities;

public class TransporteDbContext : DbContext
{
    public DbSet<Aviso> Avisos => Set<Aviso>();
    public DbSet<AppVersaoAnunciada> AppVersoesAnunciadas => Set<AppVersaoAnunciada>();
    public DbSet<Reporte> Reportes => Set<Reporte>();
    public DbSet<ReporteMensagem> ReporteMensagens => Set<ReporteMensagem>();
    public DbSet<ReporteTambemAconteceu> ReporteTambemAconteceu => Set<ReporteTambemAconteceu>();
    public DbSet<ReporteHistorico> ReporteHistorico => Set<ReporteHistorico>();
    public DbSet<RadarProgramacao> RadarProgramacoes => Set<RadarProgramacao>();
    public DbSet<RadarProgramacaoExecucao> RadarProgramacaoExecucoes => Set<RadarProgramacaoExecucao>();
    public DbSet<ContaUsuario> ContasUsuarios => Set<ContaUsuario>();
    public DbSet<ContaSessao> ContasSessoes => Set<ContaSessao>();
    public DbSet<NickReservado> NicksReservados => Set<NickReservado>();
    public DbSet<ContaCodigoRecuperacao> ContasCodigosRecuperacao => Set<ContaCodigoRecuperacao>();
    public DbSet<ContaFavorito> ContasFavoritos => Set<ContaFavorito>();
    public DbSet<ContaAvaliacao> ContasAvaliacoes => Set<ContaAvaliacao>();
    public DbSet<ContaDenuncia> ContasDenuncias => Set<ContaDenuncia>();
    public DbSet<ContaConquista> ContasConquistas => Set<ContaConquista>();

    public TransporteDbContext(
        DbContextOptions<TransporteDbContext> options
    ) : base(options)
    {
    }

    public DbSet<Modal> Modais => Set<Modal>();
    public DbSet<Linha> Linhas => Set<Linha>();
    public DbSet<Sentido> Sentidos => Set<Sentido>();
    public DbSet<Veiculo> Veiculos => Set<Veiculo>();
    public DbSet<PosicaoVeiculo> PosicoesVeiculo => Set<PosicaoVeiculo>();
    public DbSet<Parada> Paradas => Set<Parada>();
    public DbSet<Poi> Pois => Set<Poi>();
    public DbSet<HistoricoPassagem> HistoricoPassagens => Set<HistoricoPassagem>();
    public DbSet<EventoViagemPersistido> EventosViagem => Set<EventoViagemPersistido>();
    public DbSet<TelemetriaVeiculoMl> TelemetriasVeiculoMl => Set<TelemetriaVeiculoMl>();
    public DbSet<PrevisaoEtaV2> PrevisoesEtaV2 => Set<PrevisaoEtaV2>();
    public DbSet<PositionCorrectionShadowOrigin> PositionCorrectionShadowOrigins => Set<PositionCorrectionShadowOrigin>();
    public DbSet<PoiParada> PoiParadas => Set<PoiParada>();
    public DbSet<Tarifa> Tarifas => Set<Tarifa>();
    public DbSet<FormaPagamento> FormasPagamento => Set<FormaPagamento>();
    public DbSet<FormaPagamentoVinculo> FormasPagamentoVinculos => Set<FormaPagamentoVinculo>();
    public DbSet<FonteEstrutural> FontesEstruturais => Set<FonteEstrutural>();
    public DbSet<ImportacaoEstrutural> ImportacoesEstruturais => Set<ImportacaoEstrutural>();
    public DbSet<LinhaIdentidadeExterna> LinhasIdentidadesExternas => Set<LinhaIdentidadeExterna>();
    public DbSet<SentidoIdentidadeExterna> SentidosIdentidadesExternas => Set<SentidoIdentidadeExterna>();
    public DbSet<ParadaIdentidadeExterna> ParadasIdentidadesExternas => Set<ParadaIdentidadeExterna>();
    public DbSet<PadraoOperacional> PadroesOperacionais => Set<PadraoOperacional>();
    public DbSet<PadraoIdentidadeExterna> PadroesIdentidadesExternas => Set<PadraoIdentidadeExterna>();
    public DbSet<PadraoVersao> PadroesVersoes => Set<PadraoVersao>();
    public DbSet<PadraoVersaoImportacao> PadroesVersoesImportacoes => Set<PadraoVersaoImportacao>();
    public DbSet<OcorrenciaParadaPadrao> OcorrenciasParadasPadroes => Set<OcorrenciaParadaPadrao>();
    public DbSet<OverrideOcorrenciaPadrao> OverridesOcorrenciasPadroes => Set<OverrideOcorrenciaPadrao>();
    public DbSet<AuditoriaAdminEstrutura> AuditoriaAdminEstrutura => Set<AuditoriaAdminEstrutura>();
    public DbSet<AuditoriaTracadoExecucao> AuditoriaTracadoExecucoes => Set<AuditoriaTracadoExecucao>();
    public DbSet<AuditoriaTracadoProblema> AuditoriaTracadoProblemas => Set<AuditoriaTracadoProblema>();
    public DbSet<SemaforoTrecho> SemaforosTrecho => Set<SemaforoTrecho>();
    public DbSet<ImportacaoLoteAdmin> ImportacoesLoteAdmin => Set<ImportacaoLoteAdmin>();
    public DbSet<RailScheduleVersion> RailScheduleVersions => Set<RailScheduleVersion>();
    public DbSet<RailSchedulePattern> RailSchedulePatterns => Set<RailSchedulePattern>();
    public DbSet<RailScheduledRun> RailScheduledRuns => Set<RailScheduledRun>();
    public DbSet<RailScheduledStop> RailScheduledStops => Set<RailScheduledStop>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfiguration(new NoPonto.Data.AvisoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.AppVersaoAnunciadaMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ReporteMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ReporteMensagemMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ReporteTambemAconteceuMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ReporteHistoricoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.RadarProgramacaoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.RadarProgramacaoExecucaoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ContaUsuarioMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ContaSessaoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.NickReservadoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ContaCodigoRecuperacaoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ContaFavoritoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ContaAvaliacaoMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ContaDenunciaMapping());
        modelBuilder.ApplyConfiguration(new NoPonto.Data.ContaConquistaMapping());
        ConfigurarEstruturaTransporteV21(modelBuilder);
        ConfigurarRailSchedule(modelBuilder);
        ConfigurarAuditoriaAdminEstrutura(modelBuilder);
        ConfigurarAuditoriaTracadoEPois(modelBuilder);

        modelBuilder.Entity<PositionCorrectionShadowOrigin>(e =>
        {
            e.ToTable("PositionCorrectionShadowOrigins");
            e.HasKey(x => x.ShadowOriginId);
            e.Property(x => x.ShadowOriginId).HasMaxLength(64).IsRequired();
            e.Property(x => x.ObservacaoId).HasMaxLength(64).IsRequired();
            e.Property(x => x.ContractVersion).HasMaxLength(40).IsRequired();
            e.Property(x => x.PolicyVersion).HasMaxLength(80).IsRequired();
            e.Property(x => x.PolicyFingerprint).HasMaxLength(64).IsRequired();
            e.Property(x => x.Modal).HasMaxLength(20).IsRequired();
            e.Property(x => x.Provedor).HasMaxLength(40).IsRequired();
            e.Property(x => x.OrdemVeiculo).HasMaxLength(80).IsRequired();
            e.Property(x => x.CodigoLinha).HasMaxLength(40).IsRequired();
            e.Property(x => x.EstadoMovimento).HasMaxLength(24).IsRequired();
            e.Property(x => x.TimestampGpsOrigemUtc).HasColumnType("timestamp with time zone");
            e.Property(x => x.RecebidoEmUtc).HasColumnType("timestamp with time zone");
            e.Property(x => x.PersistidoEmUtc).HasColumnType("timestamp with time zone");
            e.Property(x => x.AmostrasCausais).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.SinaisParada).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.CandidateResults).HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => x.TimestampGpsOrigemUtc);
            e.HasIndex(x => x.ObservacaoId);
            e.HasIndex(x => new { x.PolicyFingerprint, x.TimestampGpsOrigemUtc });
            e.HasOne<PadraoVersao>().WithMany().HasForeignKey(x => x.PadraoVersaoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OcorrenciaParadaPadrao>().WithMany().HasForeignKey(x => x.OcorrenciaParadaPadraoId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<PosicaoVeiculo>()
            .Property(x => x.Localizacao)
            .HasColumnType("geometry(Point,4326)");

        modelBuilder.Entity<Parada>()
            .Property(x => x.Localizacao)
            .HasColumnType("geometry(Point,4326)");

        modelBuilder.Entity<Poi>()
            .Property(x => x.Localizacao)
            .HasColumnType("geometry(Point,4326)");

        modelBuilder.Entity<Parada>()
            .HasIndex(x => x.Localizacao)
            .HasMethod("GIST");

        modelBuilder.Entity<Parada>(e =>
        {
            e.Property(x => x.ChaveCanonica).HasMaxLength(240);
            e.Property(x => x.TipoLocal).HasMaxLength(20).IsRequired();
            e.Property(x => x.Plataforma).HasMaxLength(80);
            e.HasIndex(x => x.ChaveCanonica).IsUnique().HasFilter("\"ChaveCanonica\" IS NOT NULL");
            e.ToTable(t => t.HasCheckConstraint("CK_Paradas_TipoLocal",
                "\"TipoLocal\" IN ('PARADA','PLATAFORMA','ESTACAO')"));
            e.HasOne(x => x.Modal).WithMany().HasForeignKey(x => x.ModalId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.ParadaPai).WithMany().HasForeignKey(x => x.ParadaPaiId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Poi>()
            .HasIndex(x => x.Localizacao)
            .HasMethod("GIST");

        modelBuilder.Entity<PoiParada>()
            .HasIndex(x => x.ParadaId);

        modelBuilder.Entity<PoiParada>()
            .HasIndex(x => x.PoiId);

        // Garante que um POI não aparece duas vezes na mesma parada
        modelBuilder.Entity<PoiParada>()
            .HasIndex(x => new { x.ParadaId, x.PoiId })
            .IsUnique();

        NoPonto.Data.Tarifas.TarifasModelConfiguration.Configure(modelBuilder);

        // Índices para consultas de ML e diagnóstico
        modelBuilder.Entity<HistoricoPassagem>()
            .HasIndex(h => new { h.CodigoLinha, h.PadraoVersaoId, h.TimestampGps });

        modelBuilder.Entity<HistoricoPassagem>()
            .HasIndex(h => new { h.Ordem, h.TimestampGps });

        modelBuilder.Entity<HistoricoPassagem>()
            .HasIndex(h => new { h.ParadaId, h.TimestampGps });

        // TimestampGps como índice para range queries (consultas por período)
        modelBuilder.Entity<HistoricoPassagem>()
            .HasIndex(h => h.TimestampGps);
        modelBuilder.Entity<HistoricoPassagem>()
            .HasIndex(h => new { h.ViagemId, h.OcorrenciaParadaPadraoId, h.Volta })
            .IsUnique().HasFilter("\"ViagemId\" IS NOT NULL AND \"OcorrenciaParadaPadraoId\" IS NOT NULL AND \"Volta\" IS NOT NULL");
        modelBuilder.Entity<HistoricoPassagem>().HasIndex(h => new { h.ViagemId, h.TimestampPassagem });
        modelBuilder.Entity<HistoricoPassagem>().HasIndex(h => new { h.SentidoId, h.TimestampPassagem });
        modelBuilder.Entity<HistoricoPassagem>().HasIndex(h => new { h.PadraoVersaoId, h.TimestampPassagem });
        modelBuilder.Entity<HistoricoPassagem>().HasIndex(h => new { h.Ordem, h.TimestampPassagem });
        modelBuilder.Entity<HistoricoPassagem>().HasIndex(h => new { h.CodigoLinha, h.TimestampPassagem });
        modelBuilder.Entity<HistoricoPassagem>().HasOne(h => h.Sentido).WithMany()
            .HasForeignKey(h => h.SentidoId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HistoricoPassagem>().HasOne<PadraoVersao>().WithMany()
            .HasForeignKey(h => h.PadraoVersaoId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<HistoricoPassagem>().HasOne<OcorrenciaParadaPadrao>().WithMany()
            .HasForeignKey(h => h.OcorrenciaParadaPadraoId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<EventoViagemPersistido>().HasKey(e => e.EventId);
        modelBuilder.Entity<EventoViagemPersistido>().Property(e => e.Payload).HasColumnType("jsonb");
        modelBuilder.Entity<EventoViagemPersistido>().HasIndex(e => e.TimestampEvento);
        modelBuilder.Entity<TelemetriaVeiculoMl>().Property(t => t.ObservacaoId).HasMaxLength(64);
        modelBuilder.Entity<TelemetriaVeiculoMl>().Property(t => t.Modal).HasMaxLength(20);
        modelBuilder.Entity<TelemetriaVeiculoMl>().Property(t => t.Provedor).HasMaxLength(40);
        modelBuilder.Entity<TelemetriaVeiculoMl>().Property(t => t.OrdemVeiculo).HasMaxLength(80);
        modelBuilder.Entity<TelemetriaVeiculoMl>().Property(t => t.CodigoLinha).HasMaxLength(40);
        modelBuilder.Entity<TelemetriaVeiculoMl>().Property(t => t.OrigemPosicao).HasMaxLength(20);
        modelBuilder.Entity<TelemetriaVeiculoMl>().HasIndex(t => t.ObservacaoId).IsUnique();
        modelBuilder.Entity<TelemetriaVeiculoMl>().HasIndex(t => new { t.OrdemVeiculo, t.TimestampGps });
        modelBuilder.Entity<TelemetriaVeiculoMl>().HasIndex(t => new { t.CodigoLinha, t.TimestampGps });
        modelBuilder.Entity<TelemetriaVeiculoMl>().HasIndex(t => new { t.ViagemId, t.TimestampGps })
            .HasFilter("\"ViagemId\" IS NOT NULL");
        modelBuilder.Entity<TelemetriaVeiculoMl>().HasOne<PadraoVersao>().WithMany()
            .HasForeignKey(t => t.PadraoVersaoId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<TelemetriaVeiculoMl>().HasOne<OcorrenciaParadaPadrao>().WithMany()
            .HasForeignKey(t => t.OcorrenciaParadaPadraoId).OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PrevisaoEtaV2>(e =>
        {
            e.ToTable("PrevisoesEtaV2", t =>
            {
                t.HasCheckConstraint("CK_PrevisoesEtaV2_Status",
                    "\"Status\" IN ('PENDENTE','REALIZADA','EXPIRADA','INVALIDADA')");
                t.HasCheckConstraint("CK_PrevisoesEtaV2_Contexto",
                    "\"OrdemOcorrencia\" > 0 AND \"Volta\" >= 0 AND " +
                    "\"PosicaoNaRota\" >= 0 AND \"PosicaoNaRota\" <= 1 AND " +
                    "\"DistanciaRestanteRotaMetros\" >= 0");
                t.HasCheckConstraint("CK_PrevisoesEtaV2_Predicao",
                    "(\"EtaPrevistoSegundos\" IS NULL) = (\"MotivoSemPrevisao\" IS NOT NULL) AND " +
                    "(\"EtaPrevistoSegundos\" IS NULL OR \"EtaPrevistoSegundos\" >= 0)");
                t.HasCheckConstraint("CK_PrevisoesEtaV2_GroundTruth",
                    "(\"Status\" = 'REALIZADA' AND \"TimestampPassagemReal\" IS NOT NULL " +
                    "AND \"EtaRealSegundos\" IS NOT NULL) OR " +
                    "(\"Status\" <> 'REALIZADA' AND \"TimestampPassagemReal\" IS NULL " +
                    "AND \"EtaRealSegundos\" IS NULL AND \"ErroSegundos\" IS NULL " +
                    "AND \"ErroAbsolutoSegundos\" IS NULL)");
            });
            e.Property(x => x.OrdemVeiculo).HasMaxLength(80).IsRequired();
            e.Property(x => x.Modal).HasMaxLength(20);
            e.Property(x => x.Provedor).HasMaxLength(40);
            e.Property(x => x.Preditor).HasMaxLength(80).IsRequired();
            e.Property(x => x.VersaoPreditor).HasMaxLength(40).IsRequired();
            e.Property(x => x.MotivoSemPrevisao).HasMaxLength(80);
            e.Property(x => x.Status).HasMaxLength(16).IsRequired();
            e.HasIndex(x => new { x.OrdemVeiculo, x.ViagemId, x.PadraoVersaoId,
                x.OcorrenciaParadaPadraoId, x.Volta, x.Status });
            e.HasIndex(x => new { x.OrdemVeiculo, x.ViagemId,
                x.OcorrenciaParadaPadraoId, x.Volta, x.TimestampPrevisao });
            e.HasIndex(x => x.TimestampPrevisao);
            e.HasIndex(x => new { x.LinhaId, x.TimestampPrevisao });
            e.HasIndex(x => new { x.Status, x.Preditor, x.VersaoPreditor, x.TimestampPrevisao });
            e.HasOne<Linha>().WithMany().HasForeignKey(x => x.LinhaId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Sentido>().WithMany().HasForeignKey(x => x.SentidoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PadraoOperacional>().WithMany().HasForeignKey(x => x.PadraoOperacionalId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PadraoVersao>().WithMany().HasForeignKey(x => x.PadraoVersaoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<OcorrenciaParadaPadrao>().WithMany().HasForeignKey(x => x.OcorrenciaParadaPadraoId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigurarRailSchedule(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<RailScheduleVersion>(e =>
        {
            e.ToTable("RailScheduleVersions", t => t.HasCheckConstraint(
                "CK_RailScheduleVersions_SchemaVersion", "\"SchemaVersion\" > 0"));
            e.HasKey(x => x.Id);
            e.Property(x => x.Provider).HasMaxLength(80).IsRequired();
            e.Property(x => x.SourceName).HasMaxLength(240).IsRequired();
            e.Property(x => x.BuilderVersion).HasMaxLength(80).IsRequired();
            e.Property(x => x.ContentHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.MetadataJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.LineId, x.ContentHash }).IsUnique();
            e.HasIndex(x => new { x.LineId, x.IsActive });
            e.HasIndex(x => x.LineId).IsUnique().HasFilter("\"IsActive\" = TRUE");
            e.HasOne<Linha>().WithMany().HasForeignKey(x => x.LineId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<RailSchedulePattern>(e =>
        {
            e.ToTable("RailSchedulePatterns", t => t.HasCheckConstraint(
                "CK_RailSchedulePatterns_MappingStatus",
                "\"MappingStatus\" IN ('EXACT','SUBSET_COMPATIBLE','UNRESOLVED','CONFLICT')"));
            e.HasKey(x => x.Id);
            e.Property(x => x.ExternalPatternId).HasMaxLength(120).IsRequired();
            e.Property(x => x.SignatureHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.MappingStatus).HasMaxLength(24).IsRequired();
            e.Property(x => x.MetadataJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.ScheduleVersionId, x.ExternalPatternId }).IsUnique();
            e.HasIndex(x => new { x.ScheduleVersionId, x.MappingStatus });
            e.HasOne<RailScheduleVersion>().WithMany().HasForeignKey(x => x.ScheduleVersionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Linha>().WithMany().HasForeignKey(x => x.LineId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Sentido>().WithMany().HasForeignKey(x => x.SentidoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<PadraoVersao>().WithMany().HasForeignKey(x => x.MappedPadraoVersaoId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<RailScheduledRun>(e =>
        {
            e.ToTable("RailScheduledRuns", t =>
            {
                t.HasCheckConstraint("CK_RailScheduledRuns_CalendarType",
                    "\"CalendarType\" IN ('WEEKDAY','SATURDAY','SUNDAY')");
                t.HasCheckConstraint("CK_RailScheduledRuns_DayOffsets",
                    "\"DepartureDayOffset\" >= 0 AND \"TerminalArrivalDayOffset\" >= \"DepartureDayOffset\"");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.ExternalScheduledRunId).HasMaxLength(120).IsRequired();
            e.Property(x => x.CalendarType).HasMaxLength(16).IsRequired();
            e.Property(x => x.Confidence).HasMaxLength(24).IsRequired();
            e.Property(x => x.Status).HasMaxLength(24).IsRequired();
            e.Property(x => x.MetadataJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.ScheduleVersionId, x.ExternalScheduledRunId }).IsUnique();
            e.HasIndex(x => new { x.ScheduleVersionId, x.CalendarType, x.SentidoId });
            e.HasIndex(x => new { x.CalendarType, x.DepartureTime });
            e.HasOne<RailScheduleVersion>().WithMany().HasForeignKey(x => x.ScheduleVersionId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<RailSchedulePattern>().WithMany().HasForeignKey(x => x.SchedulePatternId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Linha>().WithMany().HasForeignKey(x => x.LineId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Sentido>().WithMany().HasForeignKey(x => x.SentidoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Parada>().WithMany().HasForeignKey(x => x.FirstStationId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Parada>().WithMany().HasForeignKey(x => x.TerminalStationId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<RailScheduledStop>(e =>
        {
            e.ToTable("RailScheduledStops", t => t.HasCheckConstraint(
                "CK_RailScheduledStops_Time",
                "\"StopSequence\" > 0 AND \"StationOrder\" > 0 AND \"DayOffset\" >= 0 AND " +
                "\"AbsoluteMinute\" = EXTRACT(HOUR FROM \"ScheduledTime\")::int * 60 + " +
                "EXTRACT(MINUTE FROM \"ScheduledTime\")::int + \"DayOffset\" * 1440"));
            e.HasKey(x => x.Id);
            e.Property(x => x.SourceRequestId).HasMaxLength(120);
            e.Property(x => x.MetadataJson).HasColumnType("jsonb");
            e.HasIndex(x => new { x.ScheduledRunId, x.StopSequence }).IsUnique();
            e.HasIndex(x => new { x.ScheduledRunId, x.ParadaId }).IsUnique();
            e.HasOne<RailScheduledRun>().WithMany().HasForeignKey(x => x.ScheduledRunId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne<Parada>().WithMany().HasForeignKey(x => x.ParadaId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigurarEstruturaTransporteV21(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<FonteEstrutural>(e =>
        {
            e.ToTable("FontesEstruturais");
            e.Property(x => x.Codigo).HasMaxLength(60).IsRequired();
            e.Property(x => x.Nome).HasMaxLength(160).IsRequired();
            e.HasIndex(x => x.Codigo).IsUnique();
        });

        modelBuilder.Entity<ImportacaoEstrutural>(e =>
        {
            e.ToTable("ImportacoesEstruturais");
            e.Property(x => x.Status).HasMaxLength(24).IsRequired();
            e.Property(x => x.VersaoFonte).HasMaxLength(160);
            e.Property(x => x.ConteudoHash).HasMaxLength(128).IsRequired();
            e.Property(x => x.RawUri).HasMaxLength(2048);
            e.Property(x => x.AlgoritmoVersao).HasMaxLength(80).IsRequired();
            e.Property(x => x.Relatorio).HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => new { x.FonteEstruturalId, x.IniciadaEmUtc });
            e.HasIndex(x => new { x.FonteEstruturalId, x.ConteudoHash, x.AlgoritmoVersao })
                .IsUnique().HasFilter("\"Status\" = 'CONCLUIDA'");
            e.ToTable(t => t.HasCheckConstraint("CK_ImportacoesEstruturais_Status",
                "\"Status\" IN ('EM_PROCESSAMENTO','CONCLUIDA','FALHOU')"));
            e.HasOne(x => x.FonteEstrutural).WithMany(x => x.Importacoes)
                .HasForeignKey(x => x.FonteEstruturalId).OnDelete(DeleteBehavior.Restrict);
        });

        ConfigurarIdentidadeExterna(modelBuilder.Entity<LinhaIdentidadeExterna>(), "LinhasIdentidadesExternas");
        ConfigurarIdentidadeExterna(modelBuilder.Entity<SentidoIdentidadeExterna>(), "SentidosIdentidadesExternas");
        ConfigurarIdentidadeExterna(modelBuilder.Entity<ParadaIdentidadeExterna>(), "ParadasIdentidadesExternas");
        ConfigurarIdentidadeExterna(modelBuilder.Entity<PadraoIdentidadeExterna>(), "PadroesIdentidadesExternas");

        modelBuilder.Entity<LinhaIdentidadeExterna>().HasOne(x => x.Linha).WithMany()
            .HasForeignKey(x => x.LinhaId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<SentidoIdentidadeExterna>().HasOne(x => x.Sentido).WithMany()
            .HasForeignKey(x => x.SentidoId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ParadaIdentidadeExterna>().HasOne(x => x.Parada).WithMany()
            .HasForeignKey(x => x.ParadaId).OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<PadraoOperacional>(e =>
        {
            e.ToTable("PadroesOperacionais", t => t.HasCheckConstraint(
                "CK_PadroesOperacionais_Teste",
                "(\"TesteVersaoId\" IS NULL AND \"TesteVersaoAnteriorId\" IS NULL " +
                "AND \"TesteIniciadoEmUtc\" IS NULL AND \"TesteExpiraEmUtc\" IS NULL) OR " +
                "(\"TesteVersaoId\" IS NOT NULL AND \"TesteIniciadoEmUtc\" IS NOT NULL " +
                "AND \"TesteExpiraEmUtc\" IS NOT NULL " +
                "AND \"TesteExpiraEmUtc\" > \"TesteIniciadoEmUtc\")"));
            e.Property(x => x.Chave).HasMaxLength(160).IsRequired();
            e.Property(x => x.TipoServico).HasMaxLength(40).IsRequired();
            e.Property(x => x.NomePublico).HasMaxLength(200);
            e.HasIndex(x => new { x.SentidoId, x.Chave }).IsUnique();
            // Indice parcial para a varredura de testes vencidos: so
            // linhas em teste entram, o restante da tabela fica fora.
            e.HasIndex(x => x.TesteExpiraEmUtc)
                .HasFilter("\"TesteExpiraEmUtc\" IS NOT NULL");
            e.HasOne(x => x.Sentido).WithMany().HasForeignKey(x => x.SentidoId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PadraoIdentidadeExterna>().HasOne(x => x.PadraoOperacional)
            .WithMany(x => x.IdentidadesExternas).HasForeignKey(x => x.PadraoOperacionalId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<PadraoVersao>(e =>
        {
            e.ToTable("PadroesVersoes", t =>
            {
                t.HasCheckConstraint("CK_PadroesVersoes_Numero", "\"Numero\" > 0");
                t.HasCheckConstraint("CK_PadroesVersoes_Comprimento", "\"ComprimentoMetros\" >= 0");
                t.HasCheckConstraint("CK_PadroesVersoes_Confianca", "\"Confianca\" >= 0 AND \"Confianca\" <= 1");
                t.HasCheckConstraint("CK_PadroesVersoes_Topologia", "\"Topologia\" IN ('LINEAR','CIRCULAR')");
            });
            e.Property(x => x.Geometria).HasColumnType("geometry(LineString,4326)").IsRequired();
            e.Property(x => x.Topologia).HasMaxLength(16).IsRequired();
            e.Property(x => x.HashEstrutural).HasMaxLength(64).IsRequired();
            e.Property(x => x.MetodoConstrucao).HasMaxLength(40).IsRequired();
            e.Property(x => x.AlgoritmoVersao).HasMaxLength(80).IsRequired();
            e.Property(x => x.ResultadoValidacao).HasMaxLength(20).IsRequired();
            e.Property(x => x.Relatorio).HasColumnType("jsonb").IsRequired();
            e.HasAlternateKey(x => new { x.PadraoOperacionalId, x.Id });
            e.HasIndex(x => new { x.PadraoOperacionalId, x.Numero }).IsUnique();
            e.HasIndex(x => new { x.PadraoOperacionalId, x.HashEstrutural }).IsUnique();
            e.HasIndex(x => x.Geometria).HasMethod("GIST");
            e.HasOne(x => x.PadraoOperacional).WithMany(x => x.Versoes)
                .HasForeignKey(x => x.PadraoOperacionalId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<PadraoOperacional>().HasOne(x => x.VersaoAtual).WithMany()
            .HasForeignKey(x => new { x.Id, x.VersaoAtualId })
            .HasPrincipalKey(x => new { x.PadraoOperacionalId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);

        // Versoes do teste com a mesma garantia da atual: FK composta
        // impede apontar para versao de outro padrao.
        modelBuilder.Entity<PadraoOperacional>().HasOne<PadraoVersao>().WithMany()
            .HasForeignKey(x => new { x.Id, x.TesteVersaoId })
            .HasPrincipalKey(x => new { x.PadraoOperacionalId, x.Id })
            .HasConstraintName("FK_PadroesOperacionais_PadroesVersoes_TesteVersaoId")
            .OnDelete(DeleteBehavior.Restrict);
        modelBuilder.Entity<PadraoOperacional>().HasOne<PadraoVersao>().WithMany()
            .HasForeignKey(x => new { x.Id, x.TesteVersaoAnteriorId })
            .HasPrincipalKey(x => new { x.PadraoOperacionalId, x.Id })
            .HasConstraintName("FK_PadroesOperacionais_PadroesVersoes_TesteVersaoAnteriorId")
            .OnDelete(DeleteBehavior.Restrict);

        modelBuilder.Entity<PadraoVersaoImportacao>(e =>
        {
            e.ToTable("PadroesVersoesImportacoes", t => t.HasCheckConstraint("CK_PadroesVersoesImportacoes_Papel",
                "\"Papel\" IN ('MEMBERSHIP','GEOMETRIA','PARADAS','METADADOS')"));
            e.HasKey(x => new { x.PadraoVersaoId, x.ImportacaoEstruturalId, x.Papel });
            e.Property(x => x.Papel).HasMaxLength(24);
            e.HasIndex(x => x.ImportacaoEstruturalId);
            e.HasOne(x => x.PadraoVersao).WithMany(x => x.Importacoes)
                .HasForeignKey(x => x.PadraoVersaoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.ImportacaoEstrutural).WithMany(x => x.PadroesVersoes)
                .HasForeignKey(x => x.ImportacaoEstruturalId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OcorrenciaParadaPadrao>(e =>
        {
            e.ToTable("OcorrenciasParadasPadroes", t =>
            {
                t.HasCheckConstraint("CK_OcorrenciasPadroes_Ordem", "\"Ordem\" > 0");
                t.HasCheckConstraint("CK_OcorrenciasPadroes_SourceSequence", "\"SourceSequence\" IS NULL OR \"SourceSequence\" >= 0");
                t.HasCheckConstraint("CK_OcorrenciasPadroes_Posicao", "\"PosicaoTracado\" >= 0 AND \"PosicaoTracado\" <= 1");
                t.HasCheckConstraint("CK_OcorrenciasPadroes_Distancias", "\"DistanciaAcumuladaMetros\" >= 0 AND \"DistanciaDaLinhaMetros\" >= 0");
            });
            e.HasIndex(x => new { x.PadraoVersaoId, x.Ordem }).IsUnique();
            e.HasIndex(x => new { x.PadraoVersaoId, x.PosicaoTracado });
            e.HasIndex(x => x.ParadaId);
            e.HasOne(x => x.PadraoVersao).WithMany(x => x.Ocorrencias)
                .HasForeignKey(x => x.PadraoVersaoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Parada).WithMany().HasForeignKey(x => x.ParadaId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OverrideOcorrenciaPadrao>(e =>
        {
            e.ToTable("OverridesOcorrenciasPadroes", t =>
                t.HasCheckConstraint("CK_OverridesOcorrencias_AcaoOrdem",
                    "(\"Acao\" = 'EXCLUIR' AND \"OrdemDesejada\" IS NULL) OR " +
                    "(\"Acao\" IN ('INCLUIR','MOVER') AND \"OrdemDesejada\" > 0)"));
            e.Property(x => x.Acao).HasMaxLength(16).IsRequired();
            e.Property(x => x.Justificativa).HasMaxLength(1000).IsRequired();
            e.Property(x => x.CriadoPor).HasMaxLength(160).IsRequired();
            e.HasIndex(x => new { x.PadraoOperacionalId, x.Ativo });
            e.HasOne(x => x.PadraoOperacional).WithMany().HasForeignKey(x => x.PadraoOperacionalId)
                .OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Parada).WithMany().HasForeignKey(x => x.ParadaId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    // Auditoria append-only das escritas de estrutura do painel admin.
    // Ids soltos, sem FK: o registro nao some se a entidade sumir.
    private static void ConfigurarAuditoriaAdminEstrutura(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AuditoriaAdminEstrutura>(e =>
        {
            e.ToTable("AuditoriaAdminEstrutura", t =>
            {
                t.HasCheckConstraint("CK_AuditoriaAdminEstrutura_Ator",
                    "\"Ator\" IN ('sessao','chave','sistema')");
                t.HasCheckConstraint("CK_AuditoriaAdminEstrutura_Justificativa",
                    "\"Justificativa\" IS NULL OR char_length(\"Justificativa\") <= 1000");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Ator).HasMaxLength(10).IsRequired();
            e.Property(x => x.Acao).HasMaxLength(60).IsRequired();
            e.Property(x => x.EntidadeTipo).HasMaxLength(40).IsRequired();
            e.Property(x => x.Antes).HasColumnType("jsonb");
            e.Property(x => x.Depois).HasColumnType("jsonb");
            e.Property(x => x.Justificativa).HasMaxLength(1000);
            e.HasIndex(x => x.CriadoEmUtc);
            e.HasIndex(x => x.LinhaId);
            e.HasIndex(x => x.PadraoOperacionalId);
            e.HasIndex(x => x.ParadaId);
        });
    }


    // Auditoria de tracado, semaforos por trecho, lote de importacao
    // em staging e colunas de origem/curadoria do POI. Tudo aditivo:
    // tabela nova ou coluna nova com padrao, sem tocar no existente.
    private static void ConfigurarAuditoriaTracadoEPois(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AuditoriaTracadoExecucao>(e =>
        {
            e.ToTable("AuditoriaTracadoExecucoes");
            e.HasKey(x => x.Id);
            e.Property(x => x.Fonte).HasMaxLength(160).IsRequired();
            e.Property(x => x.Criterio).HasMaxLength(1000).IsRequired();
            e.Property(x => x.ConteudoHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Relatorio).HasColumnType("jsonb").IsRequired();
            e.HasIndex(x => x.ConteudoHash).IsUnique();
            e.HasIndex(x => x.ImportadoEmUtc);
        });

        modelBuilder.Entity<AuditoriaTracadoProblema>(e =>
        {
            e.ToTable("AuditoriaTracadoProblemas", t =>
            {
                t.HasCheckConstraint("CK_AuditoriaTracadoProblemas_Gravidade",
                    "\"Gravidade\" IN ('FORTE','MEDIO','DETALHE')");
                t.HasCheckConstraint("CK_AuditoriaTracadoProblemas_Status",
                    "\"Status\" IN ('ABERTO','ACEITO')");
                t.HasCheckConstraint("CK_AuditoriaTracadoProblemas_Classe",
                    "\"Classe\" IN ('FORA_DA_RUA','CORTE_PROVAVEL','SEM_CONEXAO_NA_MALHA')");
                t.HasCheckConstraint("CK_AuditoriaTracadoProblemas_Medidas",
                    "\"DistanciaMaximaMetros\" >= 0 AND \"DistanciaMediaMetros\" >= 0 " +
                    "AND \"ExtensaoMetros\" >= 0 AND \"InicioMetros\" >= 0 " +
                    "AND \"FimMetros\" >= \"InicioMetros\"");
                t.HasCheckConstraint("CK_AuditoriaTracadoProblemas_FracaoViaInterna",
                    "\"FracaoViaInterna\" >= 0 AND \"FracaoViaInterna\" <= 1");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Hash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Gravidade).HasMaxLength(16).IsRequired();
            e.Property(x => x.Classe).HasMaxLength(24).IsRequired()
                .HasDefaultValue("FORA_DA_RUA");
            e.Property(x => x.LocalChave).HasMaxLength(32).IsRequired()
                .HasDefaultValue("");
            e.Property(x => x.Status).HasMaxLength(16).IsRequired();
            e.Property(x => x.Centro).HasColumnType("geometry(Point,4326)").IsRequired();
            e.Property(x => x.PiorPonto).HasColumnType("geometry(Point,4326)").IsRequired();
            e.Property(x => x.GeometriaTrecho).HasColumnType("geometry(LineString,4326)");
            e.Property(x => x.GeometriaRuaSugerida).HasColumnType("geometry(LineString,4326)");
            e.Property(x => x.RuaMaisProxima).HasMaxLength(240);
            e.Property(x => x.TipoRuaMaisProxima).HasMaxLength(60);
            e.Property(x => x.ParadaAnteriorNome).HasMaxLength(240);
            e.Property(x => x.ParadaSeguinteNome).HasMaxLength(240);
            e.Property(x => x.AceitoPor).HasMaxLength(10);
            e.Property(x => x.JustificativaAceite).HasMaxLength(1000);
            e.HasIndex(x => new { x.PadraoVersaoId, x.Hash }).IsUnique();
            e.HasIndex(x => new { x.Status, x.NivelGravidade, x.Score });
            e.HasIndex(x => new { x.LocalChave, x.Status });
            e.HasIndex(x => new { x.Classe, x.Status });
            e.HasIndex(x => x.ExecucaoId);
            e.HasIndex(x => x.Centro).HasMethod("GIST");
            e.HasOne(x => x.Execucao).WithMany(x => x.Problemas)
                .HasForeignKey(x => x.ExecucaoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.PadraoVersao).WithMany()
                .HasForeignKey(x => x.PadraoVersaoId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<SemaforoTrecho>(e =>
        {
            e.ToTable("SemaforosTrecho", t => t.HasCheckConstraint(
                "CK_SemaforosTrecho_Quantidade", "\"Quantidade\" >= 0"));
            e.HasKey(x => new { x.PadraoVersaoId, x.OcorrenciaOrigemId, x.OcorrenciaDestinoId });
            e.Property(x => x.Fonte).HasMaxLength(160).IsRequired();
            e.HasOne(x => x.PadraoVersao).WithMany()
                .HasForeignKey(x => x.PadraoVersaoId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.OcorrenciaOrigem).WithMany()
                .HasForeignKey(x => x.OcorrenciaOrigemId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.OcorrenciaDestino).WithMany()
                .HasForeignKey(x => x.OcorrenciaDestinoId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<ImportacaoLoteAdmin>(e =>
        {
            e.ToTable("ImportacoesLoteAdmin", t =>
            {
                t.HasCheckConstraint("CK_ImportacoesLoteAdmin_Tipo",
                    "\"Tipo\" IN ('AUDITORIA_TRACADO','SEMAFOROS','POIS')");
                t.HasCheckConstraint("CK_ImportacoesLoteAdmin_Status",
                    "\"Status\" IN ('PENDENTE','APLICADO','DESCARTADO')");
            });
            e.HasKey(x => x.Id);
            e.Property(x => x.Tipo).HasMaxLength(24).IsRequired();
            e.Property(x => x.Status).HasMaxLength(16).IsRequired();
            e.Property(x => x.ConteudoHash).HasMaxLength(64).IsRequired();
            e.Property(x => x.Payload).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.Relatorio).HasColumnType("jsonb").IsRequired();
            e.Property(x => x.CriadoPor).HasMaxLength(10).IsRequired();
            e.Property(x => x.AplicadoPor).HasMaxLength(10);
            e.HasIndex(x => new { x.Tipo, x.ConteudoHash }).IsUnique();
            e.HasIndex(x => new { x.Status, x.CriadoEmUtc });
        });

        modelBuilder.Entity<Poi>(e =>
        {
            e.ToTable(t =>
            {
                t.HasCheckConstraint("CK_Pois_Origem", "\"Origem\" IN ('OSM','MANUAL')");
                t.HasCheckConstraint("CK_Pois_StatusCuradoria",
                    "\"StatusCuradoria\" IN ('ATIVO','OCULTO','SUMIDO_OSM')");
                t.HasCheckConstraint("CK_Pois_Osm",
                    "(\"OsmTipo\" IS NULL AND \"OsmId\" IS NULL) OR " +
                    "(\"OsmTipo\" IN ('node','way','relation') AND \"OsmId\" > 0)");
            });
            // Nome e Categoria ja existiam como text: sem mudar o tipo
            // da coluna, o limite de tamanho vale na escrita do servico.
            e.Property(x => x.Origem).HasMaxLength(16).IsRequired().HasDefaultValue("OSM");
            e.Property(x => x.OsmTipo).HasMaxLength(16);
            e.Property(x => x.OsmNome).HasMaxLength(240);
            e.Property(x => x.OsmCategoria).HasMaxLength(40);
            e.Property(x => x.StatusCuradoria).HasMaxLength(16).IsRequired()
                .HasDefaultValue("ATIVO");
            // Dedupe da fonte: mesmo elemento OSM nunca vira dois POIs.
            e.HasIndex(x => new { x.OsmTipo, x.OsmId }).IsUnique()
                .HasFilter("\"OsmTipo\" IS NOT NULL AND \"OsmId\" IS NOT NULL");
            e.HasIndex(x => new { x.StatusCuradoria, x.Categoria });
        });

        modelBuilder.Entity<PoiParada>(e =>
        {
            e.ToTable(t => t.HasCheckConstraint("CK_PoiParadas_Distancias",
                "\"DistanciaMetros\" >= 0 AND " +
                "(\"DistanciaAPeMetros\" IS NULL OR \"DistanciaAPeMetros\" >= 0)"));
        });
    }

    private static void ConfigurarIdentidadeExterna<TEntity>(
        Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<TEntity> e, string tabela)
        where TEntity : BaseEntity
    {
        e.ToTable(tabela);
        e.Property("Tipo").HasMaxLength(40).IsRequired();
        e.Property("ExternalId").HasMaxLength(240).IsRequired();
        e.Property("OrigemMapeamento").HasMaxLength(16).IsRequired();
        e.Property("Justificativa").HasMaxLength(1000);
        e.ToTable(t => t.HasCheckConstraint($"CK_{tabela}_Confianca",
            "\"Confianca\" IS NULL OR (\"Confianca\" >= 0 AND \"Confianca\" <= 1)"));
        e.ToTable(t => t.HasCheckConstraint($"CK_{tabela}_OrigemMapeamento",
            "\"OrigemMapeamento\" IN ('FONTE','MANUAL')"));
        e.HasIndex("FonteEstruturalId", "Tipo", "ExternalId").IsUnique();
        e.HasOne(typeof(FonteEstrutural), "FonteEstrutural").WithMany()
            .HasForeignKey("FonteEstruturalId").OnDelete(DeleteBehavior.Restrict);
    }
}
