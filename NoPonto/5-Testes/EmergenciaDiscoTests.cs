using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using NoPonto.Application.GPS;
using NoPonto.Application.Services.BackgroundServices;
using NoPonto.Data.Configuration;
using NoPonto.Data.Repositories;
using Npgsql;
using Xunit;

namespace NoPonto.Tests;

public sealed class EmergenciaDiscoTests
{
    [Fact]
    public void IoDefaults_ReduceVerboseLogsAndWriteChurn()
    {
        var config = new ConfigurationBuilder().AddJsonFile("appsettings.json").Build();
        Assert.Equal("Warning", config["Logging:LogLevel:Microsoft.EntityFrameworkCore.Database.Command"]);
        Assert.Equal("Warning", config["Logging:LogLevel:System.Net.Http.HttpClient"]);
        Assert.Equal(600, new GpsPollingOptions().CheckpointViagemSegundos);
        Assert.Equal(600, config.GetValue<int>("GpsPolling:CheckpointViagemSegundos"));
        var outbox = new ViagemOutboxOptions();
        Assert.Equal(250, outbox.BatchSize);
        Assert.Equal(500, outbox.DelayEntreBatchesMs);
        Assert.Equal(2500, outbox.CleanupBatchSize);
        Assert.Equal(2500, config.GetValue<int>("ViagemOutbox:CleanupBatchSize"));
        Assert.Equal(100, outbox.CleanupDelayBetweenBatchesMs);
        Assert.Equal(24, outbox.CleanupAdaptiveMaxBatchesPerRun);
        Assert.Equal(24, config.GetValue<int>("ViagemOutbox:CleanupAdaptiveMaxBatchesPerRun"));
        Assert.Equal(45, outbox.CleanupMaxDurationSeconds);
        Assert.Equal(6000, outbox.CleanupSlowBatchThresholdMs);
        Assert.Equal(20, outbox.CleanupSaturatedIntervalSeconds);
        Assert.Equal(20, config.GetValue<int>("ViagemOutbox:CleanupSaturatedIntervalSeconds"));
        Assert.Equal(48, outbox.RetentionHoursEffective);
        Assert.Null(config["ViagemOutbox:RetentionDays"]);
        Assert.Null(config["ViagemOutbox:RetentionHours"]);
        Assert.Equal(300, config.GetValue<int>("SignalRTraffic:SummarySeconds"));
    }

    [Fact]
    public void GroupCommitViagem_LimitsDurableTransactionsAndKeepsSynchronousCommit()
    {
        var options = new GpsPollingOptions();
        Assert.Equal(20, options.GrauParalelismoViagemObservada);
        Assert.Equal(4, GroupCommitViagemPolicy.MaxTransacoes(options));
        Assert.Equal(10_000, GroupCommitViagemPolicy.CommitDelayMicrossegundos(options));
        Assert.Equal(2, GroupCommitViagemPolicy.CommitSiblings(options));
        Assert.Contains("set_config('synchronous_commit', 'on', true)",
            GroupCommitViagemPolicy.Sql, StringComparison.Ordinal);
        Assert.DoesNotContain("'off'", GroupCommitViagemPolicy.Sql, StringComparison.Ordinal);

        var exagerado = new GpsPollingOptions
        {
            MaxTransacoesDuraveisViagem = 100,
            CommitDelayViagemMicrossegundos = 999_999,
            CommitSiblingsViagem = 0
        };
        Assert.Equal(8, GroupCommitViagemPolicy.MaxTransacoes(exagerado));
        Assert.Equal(50_000, GroupCommitViagemPolicy.CommitDelayMicrossegundos(exagerado));
        Assert.Equal(1, GroupCommitViagemPolicy.CommitSiblings(exagerado));
        Assert.Equal(1, GroupCommitViagemPolicy.MaxTransacoes(
            new GpsPollingOptions { MaxTransacoesDuraveisViagem = 0 }));
        Assert.Equal(0, GroupCommitViagemPolicy.CommitDelayMicrossegundos(
            new GpsPollingOptions { CommitDelayViagemMicrossegundos = -1 }));
    }

    [Fact]
    public void BatchWriterViagem_DefaultsClampsERollback()
    {
        var options = new GpsPollingOptions();
        Assert.True(BatchViagemPolicy.Habilitado(options));
        Assert.Equal(50, BatchViagemPolicy.Tamanho(options));
        Assert.Equal(25, BatchViagemPolicy.JanelaMs(options));
        Assert.False(BatchViagemPolicy.Habilitado(
            new GpsPollingOptions { BatchViagemHabilitado = false }));
        Assert.False(BatchViagemPolicy.Habilitado(
            new GpsPollingOptions { TamanhoLoteViagem = 1 }));
        Assert.Equal(100, BatchViagemPolicy.Tamanho(
            new GpsPollingOptions { TamanhoLoteViagem = 999 }));
        Assert.Equal(0, BatchViagemPolicy.JanelaMs(
            new GpsPollingOptions { JanelaLoteViagemMs = -5 }));
        Assert.Equal(200, BatchViagemPolicy.JanelaMs(
            new GpsPollingOptions { JanelaLoteViagemMs = 9999 }));
    }

    [Fact]
    public void BatchWriterViagem_OrdemFixaSemDuplicadoNoLote()
    {
        var (lote, duplicados) = BatchViagemPolicy.OrdenarSemDuplicados(
            ["B2", "A1", "B2", "C3", "A1"], ordem => ordem);
        Assert.Equal(["A1", "B2", "C3"], lote);
        Assert.Equal(["A1", "B2"], duplicados);
    }

    [Fact]
    public void MotivoSemantico_ClassificaBreakdownSemMudarDecisao()
    {
        var agora = DateTimeOffset.UtcNow;
        var observada = new ViagemObservadaState(Guid.NewGuid(), "A1", Guid.NewGuid(),
            agora, agora, 0.5);
        var anterior = new ViagemOperacionalState(observada, "884", Guid.NewGuid(), Guid.NewGuid());
        var evento = new EventoViagem("e1", "PassagemParada", observada.ViagemId, "A1",
            "884", anterior.SentidoId, observada.PadraoVersaoId, agora);

        Assert.Equal(MotivoSemanticoViagem.Evento,
            PersistenciaViagemOperacional.ClassificarSemantico(anterior, anterior, [evento]));
        Assert.Equal(MotivoSemanticoViagem.Candidato,
            PersistenciaViagemOperacional.ClassificarSemantico(anterior,
                anterior with { Candidato = new CandidatoViagem(observada.PadraoVersaoId,
                    anterior.SentidoId, anterior.LinhaId, agora, 0.1) }, []));
        Assert.Equal(MotivoSemanticoViagem.Confirmacao,
            PersistenciaViagemOperacional.ClassificarSemantico(anterior,
                anterior with { ConfirmacoesPosTerminal = 1 }, []));
        // Confirmação junto de mudança de estado conta como estado.
        Assert.Equal(MotivoSemanticoViagem.Estado,
            PersistenciaViagemOperacional.ClassificarSemantico(anterior,
                anterior with { ConfirmacoesPosTerminal = 1, Estado = EstadoViagem.PossivelFim }, []));
        Assert.Equal(MotivoSemanticoViagem.Estado,
            PersistenciaViagemOperacional.ClassificarSemantico(anterior,
                anterior with { Estado = EstadoViagem.Finalizada, TimestampFim = agora }, []));
        Assert.Equal(MotivoSemanticoViagem.Outro,
            PersistenciaViagemOperacional.ClassificarSemantico(anterior, anterior, []));
        Assert.Equal(MotivoSemanticoViagem.Outro,
            PersistenciaViagemOperacional.ClassificarSemantico(null, anterior, []));

        // Decisão inalterada: sem mudança semântica e checkpoint vencido
        // continua Checkpoint; confirmação isolada continua Semantica.
        Assert.Equal(MotivoPersistenciaViagem.Checkpoint,
            PersistenciaViagemOperacional.DevePersistirDuravelmente(anterior, anterior,
                [], agora.AddSeconds(-601), agora, TimeSpan.FromSeconds(600)));
        Assert.Equal(MotivoPersistenciaViagem.Nenhum,
            PersistenciaViagemOperacional.DevePersistirDuravelmente(anterior, anterior,
                [], agora.AddSeconds(-599), agora, TimeSpan.FromSeconds(600)));
        Assert.Equal(MotivoPersistenciaViagem.Semantica,
            PersistenciaViagemOperacional.DevePersistirDuravelmente(anterior,
                anterior with { ConfirmacoesPosTerminal = 1 },
                [], agora, agora, TimeSpan.FromSeconds(600)));
    }

    [Fact]
    public void Performance_RegistraBreakdownCommit()
    {
        var performance = new GpsCicloPerformance(DateTimeOffset.UtcNow, 15_000);
        performance.RegistrarViagemDurableWrite(false, 2, MotivoSemanticoViagem.Evento);
        performance.RegistrarViagemDurableWrite(false, 0, MotivoSemanticoViagem.Confirmacao);
        performance.RegistrarViagemDurableWrite(true, 0);
        performance.RegistrarViagemSemaforoEspera(TimeSpan.FromMilliseconds(100));
        performance.RegistrarViagemSemaforoEspera(TimeSpan.FromMilliseconds(300));
        performance.RegistrarViagemTransacaoDuracao(TimeSpan.FromMilliseconds(50));
        performance.RegistrarViagemCommitDelay(EstadoCommitDelayViagem.Efetivo);
        performance.RegistrarViagemCommitDelay(EstadoCommitDelayViagem.SemPrivilegio);
        performance.RegistrarViagemCommitDelay(EstadoCommitDelayViagem.DesligadoConfig);

        Assert.Equal(2, performance.ViagemSemanticWrites);
        Assert.Equal(1, performance.ViagemCheckpointWrites);
        Assert.Equal(1, performance.ViagemSemanticoEvento);
        Assert.Equal(1, performance.ViagemSemanticoConfirmacao);
        Assert.Equal(0, performance.ViagemSemanticoOutro);
        Assert.Equal(400, performance.ViagemSemaforoEsperaSomaMs);
        Assert.Equal(200, performance.ViagemSemaforoEsperaMediaMs);
        Assert.Equal(300, performance.ViagemSemaforoEsperaMaxMs);
        Assert.Equal(50, performance.ViagemTransacaoDuracaoMediaMs);
        Assert.Equal(1, performance.ViagemCommitDelayEfetivo);
        Assert.Equal(1, performance.ViagemCommitDelaySemPrivilegio);
        Assert.Equal(1, performance.ViagemCommitDelayDesligadoConfig);
    }

    [Fact]
    public void ShadowDatabasePersistence_DefaultOff_AndOptionsValid()
    {
        var options = new PositionCorrectionShadowPipelineOptions();
        Assert.False(options.DatabasePersistenceEnabled);
        Assert.False(options.TableRetentionEnabled);
        Assert.True(options.Valid());
        Assert.False(new PositionCorrectionShadowPipelineOptions
            { TableRetentionBatchSize = 0 }.Valid());
        Assert.False(new PositionCorrectionShadowPipelineOptions
            { TableRetentionDays = 0 }.Valid());
    }

    [Fact]
    public void ShadowPersistenceDropped_RegistersNoOpIngressAndNoWorkers()
    {
        // Tabela do shadow dropada: nem com todas as flags ligadas o
        // pipeline sobe, para nunca inserir numa tabela que nao existe.
        var services = new ServiceCollection();
        services.AddSingleton(new PositionCorrectionShadowPipelineOptions());
        services.AddPositionCorrectionShadowPipeline(
            shadowEnabled: true, retentionEnabled: true,
            databasePersistenceEnabled: true, tableRetentionEnabled: true);
        using var provider = services.BuildServiceProvider();
        Assert.IsType<NoOpPositionCorrectionShadowIngress>(
            provider.GetRequiredService<IPositionCorrectionShadowIngress>());
        Assert.Empty(provider.GetServices<IHostedService>());
    }

    [Fact]
    public async Task ShadowTableRetention_DisabledByDefaultDeletesNothing()
    {
        await using var source = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=not-used;Username=not-used;Password=not-used");
        var deletes = 0;
        var worker = new ShadowPosicaoTableRetentionWorker(
            source, new PositionCorrectionShadowPipelineOptions(),
            NullLogger<ShadowPosicaoTableRetentionWorker>.Instance)
        {
            DeleteBatchOverride = (_, _, _) => { deletes++; return Task.FromResult(500); }
        };
        Assert.Equal(0, await worker.RunOnceAsync(default));
        Assert.Equal(0, deletes);
    }

    [Fact]
    public async Task ShadowTableRetention_BoundedBatchesWithCutoff()
    {
        await using var source = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=not-used;Username=not-used;Password=not-used");
        var now = new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);
        DateTimeOffset? cutoff = null;
        var worker = new ShadowPosicaoTableRetentionWorker(
            source, new PositionCorrectionShadowPipelineOptions
            {
                TableRetentionEnabled = true, TableRetentionDays = 14,
                TableRetentionBatchSize = 500, TableRetentionMaxBatchesPerRun = 2
            },
            NullLogger<ShadowPosicaoTableRetentionWorker>.Instance)
        {
            UtcNow = () => now,
            DeleteBatchOverride = (value, size, _) =>
            {
                cutoff = value;
                Assert.Equal(500, size);
                return Task.FromResult(500);
            },
            DelayOverride = (_, _) => Task.CompletedTask
        };
        Assert.Equal(1000, await worker.RunOnceAsync(default));
        Assert.Equal(now.AddDays(-14), cutoff);
    }

    [Fact]
    public void MonitoramentoDisco_AlertsCoverDiskGrowthAndIo()
    {
        var options = new MonitoramentoDiscoOptions();
        Assert.True(options.Valid());
        var alerts = MonitoramentoDiscoPolicy.Alerts(
            options, usedPercent: 87, freeGb: 15,
            growthGbPerDay: 4.3, daysToFull: 3.5, ioPressurePercent: 77.6);
        Assert.Contains(alerts, x => x.StartsWith("disco_alto", StringComparison.Ordinal));
        Assert.Contains(alerts, x => x.StartsWith("crescimento_alto", StringComparison.Ordinal));
        Assert.Contains(alerts, x => x.StartsWith("disco_enchendo", StringComparison.Ordinal));
        Assert.Contains(alerts, x => x.StartsWith("pressao_io_alta", StringComparison.Ordinal));
        Assert.Empty(MonitoramentoDiscoPolicy.Alerts(
            options, 50, 50, 0.1, 100, 5));
    }

    [Fact]
    public void MonitoramentoDisco_GrowthAndIoPressureParsing()
    {
        var previous = new MonitoramentoDiscoSnapshot(
            new DateTimeOffset(2026, 12, 28, 12, 0, 0, TimeSpan.Zero),
            112, 19.3, 82.8, null, null, null, null,
            new Dictionary<string, double>(), []);
        var (growth, days) = MonitoramentoDiscoPolicy.Growth(
            previous, previous.GeradoEmUtc.AddDays(1), freeGb: 15);
        Assert.Equal(4.3, growth!.Value, precision: 1);
        Assert.Equal(3.5, days!.Value, precision: 1);
        Assert.Equal(77.60, MonitoramentoDiscoPolicy.ParseIoPressureSomeAvg60(
            "some avg10=70.92 avg60=77.60 avg300=82.20 total=1\nfull avg60=64.05"));
        Assert.Null(MonitoramentoDiscoPolicy.ParseIoPressureSomeAvg60("lixo"));
        Assert.Null(MonitoramentoDiscoPolicy.ParseIoPressureSomeAvg60(null));
    }

    [Fact]
    public async Task MonitoramentoDisco_RunOnceRecordsSnapshotAndAlerts()
    {
        await using var source = NpgsqlDataSource.Create(
            "Host=127.0.0.1;Port=1;Database=not-used;Username=not-used;Password=not-used");
        var state = new MonitoramentoDiscoState();
        var worker = new MonitoramentoDiscoWorker(
            source, new MonitoramentoDiscoOptions(), state,
            NullLogger<MonitoramentoDiscoWorker>.Instance)
        {
            DiskOverride = () => (112, 15),
            IoPressureOverride = () => 77.6,
            DatabaseOverride = _ => Task.FromResult<(
                double?, IReadOnlyList<MonitoramentoTabelaSnapshot>)>(
                (71, [new MonitoramentoTabelaSnapshot("OutboxViagens", 18, null)]))
        };
        var snapshot = await worker.RunOnceAsync(default);
        Assert.Same(snapshot, state.Latest);
        Assert.Equal(71, snapshot.BancoGb);
        Assert.Equal(18, snapshot.TabelasGb["OutboxViagens"]);
        Assert.Single(snapshot.MaioresTabelas!);
        Assert.Contains(snapshot.Alertas,
            x => x.StartsWith("pressao_io_alta", StringComparison.Ordinal));
        // Conhecida grande nao gera alerta de tabela.
        Assert.DoesNotContain(snapshot.Alertas,
            x => x.StartsWith("tabela_", StringComparison.Ordinal));
    }

    [Fact]
    public void MonitoramentoDisco_TableAlertsCoverUnknownLargeAndGrowing()
    {
        var options = new MonitoramentoDiscoOptions();
        Assert.Equal(10, options.TopTablesCount);
        Assert.Equal(2, options.TableWarningGb);
        var alerts = MonitoramentoDiscoPolicy.TableAlerts(options, [
            new MonitoramentoTabelaSnapshot("OutboxViagens", 18, 5),
            new MonitoramentoTabelaSnapshot("HistoricoPassagens", 9, 2),
            new MonitoramentoTabelaSnapshot("TelemetriasVeiculoMl", 3.5, 0.1),
            new MonitoramentoTabelaSnapshot("PrevisoesEtaV2", 0.5, 1.4),
            new MonitoramentoTabelaSnapshot("PoiParadas", 0.03, 0),
        ]);
        Assert.Contains(alerts, x => x.StartsWith(
            "tabela_grande:TelemetriasVeiculoMl", StringComparison.Ordinal));
        Assert.Contains(alerts, x => x.StartsWith(
            "tabela_crescendo:PrevisoesEtaV2", StringComparison.Ordinal));
        Assert.DoesNotContain(alerts, x => x.Contains("OutboxViagens"));
        Assert.DoesNotContain(alerts, x => x.Contains("HistoricoPassagens"));
        Assert.DoesNotContain(alerts, x => x.Contains("PoiParadas"));
    }

    [Fact]
    public void MonitoramentoDisco_TableGrowthComparesPreviousSnapshot()
    {
        var previous = new MonitoramentoDiscoSnapshot(
            new DateTimeOffset(2026, 12, 29, 12, 0, 0, TimeSpan.Zero),
            112, 50, 55, null, null, null, 27,
            new Dictionary<string, double>(), [],
            [new MonitoramentoTabelaSnapshot("TelemetriasVeiculoMl", 1, null)]);
        var tables = MonitoramentoDiscoPolicy.TableGrowth(
            [new MonitoramentoTabelaSnapshot("TelemetriasVeiculoMl", 3, null),
             new MonitoramentoTabelaSnapshot("NovaTabela", 0.1, null)],
            previous, previous.GeradoEmUtc.AddDays(1));
        Assert.Equal(2, tables[0].CrescimentoGbPorDia);
        Assert.Null(tables[1].CrescimentoGbPorDia);
    }
}
