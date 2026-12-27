using Microsoft.Extensions.Options;
using NoPonto.Application.EventosParada;
using NoPonto.Application.GPS;
using NoPonto.Application.Radar;
using Xunit;

namespace NoPonto.Tests;

public sealed class RadarSelectorTests
{
    private readonly RadarSelector selector = new(Options.Create(new PhysicalEtaOptions { MaxAgeSeconds = 90 }));

    [Theory]
    [InlineData("PhysicalCausal")]
    [InlineData("HybridFixed20")]
    [InlineData("HybridRecentEma")]
    public void ContractExpiryOverridesHttpFreshnessAndRemainingArrival(string source)
    {
        var e = Event(0, 600) with { Source = source, PredictionValidUntilUtc = RadarSamples.Now.AddSeconds(10) };
        var before = Select(RadarSamples.Session(), [e]);
        Assert.Single(before.Itens); Assert.Equal(e.PredictionValidUntilUtc, before.ValidoAte);
        var expired = selector.Selecionar(RadarSamples.Session(), "Test", [e],
            RadarSamples.Now.AddSeconds(11), RadarSamples.Now.AddSeconds(11), 45);
        Assert.Empty(expired.Itens);
    }

    [Fact]
    public void PrioridadeReservaVagaSemEsconderChegadaMaisProxima()
    {
        var s = RadarSamples.Session(RadarSamples.Stop, RadarSamples.Lines) with { LinhasPrioritarias = [RadarSamples.Lines[1]] };
        var output = Select(s, [Event(0, 120), Event(2, 180), Event(3, 240), Event(1, 600)]);
        Assert.Equal(new[] { RadarSamples.Lines[0], RadarSamples.Lines[2], RadarSamples.Lines[1] }, output.Itens.Select(i => i.LinhaId));
        Assert.Equal(1, output.Adicionais);
        Assert.True(output.Itens.Single(i => i.LinhaId == RadarSamples.Lines[1]).Prioritaria);
    }

    [Fact]
    public void TresPrioridadesPreservamAlternativaMuitoProxima()
    {
        var s = RadarSamples.Session(RadarSamples.Stop, RadarSamples.Lines) with { LinhasPrioritarias = RadarSamples.Lines[1..] };
        var output = Select(s, [Event(3, 420), Event(2, 360), Event(1, 300), Event(0, 120)]);
        Assert.Equal(new[] { 120L, 300L, 360L }, output.Itens.Select(i => i.EtaSegundos));
        Assert.False(output.Itens[0].Prioritaria);
    }

    [Fact]
    public void VariasPrioridadesNaoEliminamTodasAsAlternativasMaisDistantes()
    {
        var s = RadarSamples.Session(RadarSamples.Stop, RadarSamples.Lines) with { LinhasPrioritarias = RadarSamples.Lines[..3] };
        var output = Select(s, [Event(0, 120), Event(1, 180), Event(2, 240), Event(3, 300)]);
        Assert.Equal(new[] { 120L, 180L, 300L }, output.Itens.Select(i => i.EtaSegundos));
        Assert.Contains(output.Itens, i => !i.Prioritaria);
    }

    [Fact]
    public void VeiculosDiferentesDaMesmaLinhaPermanecemEDuplicadosSaoRemovidos()
    {
        var s = RadarSamples.Session();
        var a = Event(0, 120) with { EventId = "a", VehicleId = "bus-a" };
        var b = Event(0, 180) with { EventId = "b", VehicleId = "bus-b" };
        var duplicatedVehicle = a with { EventId = "another-a", EstimatedAt = RadarSamples.Now.AddSeconds(300) };
        var output = Select(s, [b, a, a, duplicatedVehicle]);
        Assert.Equal(new[] { "bus-a", "bus-b" }, output.Itens.Select(i => i.VeiculoId));
        Assert.Equal(0, output.Adicionais);
    }

    [Theory]
    [InlineData("ausente")] [InlineData("passado")] [InlineData("gpsAntigo")]
    [InlineData("gpsFuturo")] [InlineData("indisponivel")] [InlineData("qualityAntiga")]
    [InlineData("semEvidencia")] [InlineData("foraJanela")] [InlineData("duracaoNegativa")]
    [InlineData("sentido")] [InlineData("versao")] [InlineData("padrao")] [InlineData("parada")]
    [InlineData("presenca")] [InlineData("linhaNaoSelecionada")] [InlineData("fonteDesconhecida")]
    public void EtaInvalidoOuContextoIncompativelNaoGeraChegada(string partition)
    {
        var e = Event(0, 120);
        e = partition switch
        {
            "ausente" => e with { EstimatedAt = null, ScheduledAt = null, SecondsUntilEvent = null },
            "passado" => e with { EstimatedAt = RadarSamples.Now.AddSeconds(-1) },
            "gpsAntigo" => e with { LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-91) },
            "gpsFuturo" => e with { LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(1) },
            "indisponivel" => e with { Quality = "previsao_indisponivel" },
            "qualityAntiga" => e with { Quality = "StalePrediction" },
            "semEvidencia" => e with { LastRealtimeEvidenceUtc = null },
            "foraJanela" => e with { EstimatedAt = RadarSamples.Now.AddSeconds(601) },
            "duracaoNegativa" => e with { EstimatedAt = null, SecondsUntilEvent = -1 },
            "sentido" => e with { SentidoId = Guid.NewGuid() },
            "versao" => e with { PadraoVersaoId = Guid.NewGuid() },
            "padrao" => e with { PadraoOperacionalId = Guid.NewGuid() },
            "parada" => e with { ParadaId = Guid.NewGuid() },
            "presenca" => e with { EventType = "PRESENCE" },
            "linhaNaoSelecionada" => e with { LinhaId = RadarSamples.Lines[1] },
            _ => e with { Source = "Unknown" }
        };
        Assert.Empty(Select(RadarSamples.Session(), [e]).Itens);
    }

    [Fact]
    public void ConsultaVencidaNaoProduzCandidatos()
    {
        var result = selector.Selecionar(RadarSamples.Session(), "Test", [Event(0, 120)],
            RadarSamples.Now.AddSeconds(-301), RadarSamples.Now, 45);
        Assert.Empty(result.Itens);
    }

    [Fact]
    public void EventoDuplicadoNaoEstendeValidadeDaEvidenciaEscolhida()
    {
        var first = Event(0, 120) with { LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-80) };
        var duplicate = first with { LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-1), EstimatedAt = RadarSamples.Now.AddMinutes(3) };
        var content = Select(RadarSamples.Session(), [first, duplicate]);
        Assert.Equal(RadarSamples.Now.AddSeconds(10), content.ValidoAte);
        Assert.Equal(first.LastRealtimeEvidenceUtc, Assert.Single(content.Itens).EvidenciaEm);
    }

    [Fact]
    public void TerminalSemPrevisaoDeSaidaNaoViraChegada()
    {
        var departure = Event(0, 120) with { EventType = TiposEventoParada.Departure,
            StationRole = PapeisEstacaoEvento.Origin, NextVehiclesMode = ModosProximosVeiculos.Departures };
        var noForecast = departure with { EstimatedAt = null, ScheduledAt = null, SecondsUntilEvent = null };
        Assert.Empty(Select(RadarSamples.Session(), [noForecast]).Itens);
        var item = Assert.Single(Select(RadarSamples.Session(), [departure]).Itens);
        Assert.Equal(TiposEventoParada.Departure, item.TipoEvento);
        Assert.False(Select(RadarSamples.Session(), [departure]).PresencaTerminalDisponivel);
    }

    [Fact]
    public void ProgramacaoFerroviariaMantemOrigemEQualidadeSemFabricarEvidencia()
    {
        var scheduled = Event(0, 120) with { VehicleId = null, RailVehicleId = Guid.NewGuid(),
            Source = "ScheduledEstimated", Quality = "ScheduleOnly", LastRealtimeEvidenceUtc = null,
            EstimatedAt = null, ScheduledAt = RadarSamples.Now.AddMinutes(2) };
        var item = Assert.Single(Select(RadarSamples.Session(), [scheduled]).Itens);
        Assert.Equal("ScheduledEstimated", item.Source);
        Assert.Equal("ScheduleOnly", item.Quality);
        Assert.Null(item.EvidenciaEm);
    }

    [Fact]
    public void BarcaPelaGradeSemEvidenciaEhElegivelNaJanela()
    {
        // Regressão: saída programada em 6 min com Radar ligado não
        // notificava, porque a qualidade horario_programado não estava
        // entre as programações aceitas sem evidência em tempo real.
        var saida = RadarSamples.Now.AddMinutes(6);
        var barca = Event(0, 360) with
        {
            EventId = "barca:BARCA-ARARIBOIA:202611061806:origem",
            EventType = TiposEventoParada.Departure, Modal = "barca", TipoRota = "barca",
            CodigoLinha = "BARCA-ARARIBOIA", VehicleId = "estimado:BARCA-ARARIBOIA:202611061806",
            Source = "grade_programada", Quality = "horario_programado",
            LastRealtimeEvidenceUtc = null, ScheduledAt = saida, EstimatedAt = saida,
            OperationalStatus = "Scheduled", DestinationName = "Praça XV",
            LineName = "Arariboia"
        };
        var item = Assert.Single(Select(RadarSamples.Session(), [barca]).Itens);
        Assert.Equal(saida, item.PrevistoEm);
        Assert.Equal(360, item.EtaSegundos);
        Assert.Equal("grade_programada", item.Source);
        Assert.Equal("horario_programado", item.Quality);
        Assert.Null(item.EvidenciaEm);
        Assert.Equal("Praça XV", item.DestinationName);
        // Fora da janela de antecedência continua fora, como os demais.
        Assert.Empty(Select(RadarSamples.Session() with { AntecedenciaMinutos = 5 }, [barca]).Itens);
    }

    [Theory]
    [InlineData("onibus", "onibus", "grade_programada", "horario_programado")]
    [InlineData("barca", "barca", "ScheduledEstimated", "horario_programado")]
    [InlineData("barca", "barca", "grade_programada", "qualidade_desconhecida")]
    public void ExcecaoDaGradeDaBarcaNaoAbreParaOutroModalOuQualidade(
        string modal, string tipoRota, string source, string quality)
    {
        var evento = Event(0, 360) with
        {
            EventType = TiposEventoParada.Departure, Modal = modal, TipoRota = tipoRota,
            Source = source, Quality = quality, LastRealtimeEvidenceUtc = null,
            ScheduledAt = RadarSamples.Now.AddMinutes(6),
            EstimatedAt = RadarSamples.Now.AddMinutes(6)
        };
        Assert.Empty(Select(RadarSamples.Session(), [evento]).Itens);
    }

    [Fact]
    public void FerroviaPropagaIdentidadeEstruturalEEstadoSemDuplicarTransicoes()
    {
        var expectedRun = Guid.NewGuid();
        var scheduledStop = Guid.NewGuid();
        var railVehicle = Guid.NewGuid();
        var scheduled = Event(0, 120) with
        {
            EventId = $"rail:{expectedRun:D}:{scheduledStop:D}", Modal = "trem", TipoRota = "trem",
            VehicleId = null, RailVehicleId = railVehicle, ExpectedRunId = expectedRun, ScheduledStopId = scheduledStop,
            OperationalStatus = "Scheduled", Source = "ScheduledEstimated", Quality = "ScheduleOnly",
            LastRealtimeEvidenceUtc = null, EstimatedAt = null, ScheduledAt = RadarSamples.Now.AddMinutes(2),
            TrainCode = "T-12", DestinationName = "Terminal informado", LineName = "Ramal informado"
        };
        var transition = scheduled with
        {
            OperationalStatus = "Live", Source = "RealtimeEstimated", Quality = "RealtimeAnchored",
            LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-10), EstimatedAt = RadarSamples.Now.AddMinutes(2)
        };

        var before = Assert.Single(Select(RadarSamples.Session(), [scheduled]).Itens);
        var after = Assert.Single(Select(RadarSamples.Session(), [transition]).Itens);
        Assert.Equal(before.EventoId, after.EventoId);
        Assert.Equal(expectedRun, after.ExpectedRunId);
        Assert.Equal(scheduledStop, after.ScheduledStopId);
        Assert.Equal(railVehicle, after.RailVehicleId);
        Assert.Equal("T-12", after.TrainCode);
        Assert.Equal("Terminal informado", after.DestinationName);
        Assert.Equal("Ramal informado", after.LineName);
        Assert.Equal("Live", after.OperationalStatus);
    }

    [Fact]
    public void EstadoLiveSemEvidenciaOuComEvidenciaVencidaNaoEhElegivel()
    {
        var rail = Event(0, 120) with
        {
            Modal = "trem", OperationalStatus = "Live", Source = "RealtimeEstimated",
            Quality = "RealtimeAnchored", LastRealtimeEvidenceUtc = null
        };

        Assert.Empty(Select(RadarSamples.Session(), [rail]).Itens);
        Assert.Empty(Select(RadarSamples.Session(), [rail with
        {
            LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-301)
        }]).Itens);
    }

    [Theory]
    [InlineData("ScheduleEstimated", "ScheduleAnchored")]
    [InlineData("RealtimeEstimated", "RealtimeAnchored")]
    [InlineData("RealtimeEstimated", "MultiSatelliteAnchored")]
    public void EstimadoConfirmadoPermaneceElegivelComEvidenciaAntiga(string source, string quality)
    {
        var expectedRun = Guid.NewGuid(); var scheduledStop = Guid.NewGuid();
        var rail = Event(0, 120) with { EventId = $"rail:{expectedRun}:{scheduledStop}", Modal = "trem",
            TipoRota = "trem", OperationalStatus = "Estimated", TrainCode = "T-12",
            ExpectedRunId = expectedRun, ScheduledStopId = scheduledStop,
            Source = source, Quality = quality, LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-301) };
        Assert.Equal("Estimated", Assert.Single(Select(RadarSamples.Session(), [rail]).Itens).OperationalStatus);
        Assert.Empty(Select(RadarSamples.Session(), [rail with { EstimatedAt = RadarSamples.Now.AddSeconds(-1) }]).Itens);
    }

    [Fact]
    public void EstimadoSemIdentidadPublicadaONoFerroviarioNoUsaExcecaoDeFrescor()
    {
        var rail = Event(0, 120) with { Modal = "trem", OperationalStatus = "Estimated",
            Source = "RealtimeEstimated", Quality = "RealtimeAnchored",
            LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-301) };
        Assert.Empty(Select(RadarSamples.Session(), [rail]).Itens);
        var bus = Event(0, 120) with { LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-301) };
        Assert.Empty(Select(RadarSamples.Session(), [bus]).Itens);
    }

    [Fact]
    public void EventosFerroviariosDuplicadosComMesmoEventIdGeramUmCandidato()
    {
        var rail = Event(0, 120) with
        {
            Modal = "trem", EventId = "rail:run:scheduled-stop", ExpectedRunId = Guid.NewGuid(),
            ScheduledStopId = Guid.NewGuid(), Source = "ScheduledEstimated", Quality = "ScheduleOnly",
            LastRealtimeEvidenceUtc = null, EstimatedAt = null, ScheduledAt = RadarSamples.Now.AddMinutes(2)
        };

        var item = Assert.Single(Select(RadarSamples.Session(), [rail, rail]).Itens);
        Assert.Equal(rail.EventId, item.EventoId);
    }

    [Fact]
    public void DuracaoExistenteUsaInstanteDaConsultaEValidadeNaoUltrapassaEvidencia()
    {
        var e = Event(0, 120) with { EstimatedAt = null, LastRealtimeEvidenceUtc = RadarSamples.Now.AddSeconds(-70) };
        var result = selector.Selecionar(RadarSamples.Session(), "Test", [e], RadarSamples.Now,
            RadarSamples.Now.AddSeconds(10), 45);
        Assert.Equal(110, Assert.Single(result.Itens).EtaSegundos);
        Assert.Equal(RadarSamples.Now.AddSeconds(20), result.ValidoAte);
        Assert.Equal(RadarSamples.Now.AddSeconds(120), result.Itens[0].PrevistoEm);
    }

    [Fact]
    public void LinhasAdicionaisNaoContamVeiculoExtraDeLinhaJaSelecionada()
    {
        var s = RadarSamples.Session(RadarSamples.Stop, RadarSamples.Lines[..2]);
        var output = Select(s, [Event(0, 120), Event(1, 130), Event(0, 140) with { EventId = "b", VehicleId = "bus-b" },
            Event(0, 150) with { EventId = "c", VehicleId = "bus-c" }]);
        Assert.Equal(3, output.Itens.Length);
        Assert.Equal(1, output.Adicionais);
        Assert.Equal(0, output.LinhasAdicionais);
    }

    [Fact]
    public void LinhasAdicionaisContamLinhaForaDaSelecao()
    {
        var s = RadarSamples.Session(RadarSamples.Stop, RadarSamples.Lines);
        var output = Select(s, [Event(0, 120), Event(1, 180), Event(2, 240), Event(3, 300)]);
        Assert.Equal(1, output.Adicionais);
        Assert.Equal(1, output.LinhasAdicionais);
    }

    [Fact]
    public void DiversidadeDesempataTemposIguaisSemDeduplicarLinha()
    {
        var s = RadarSamples.Session(RadarSamples.Stop, RadarSamples.Lines[..2]);
        var output = Select(s, [Event(0, 120), Event(0, 180) with { EventId = "a", VehicleId = "second" },
            Event(0, 180) with { EventId = "b", VehicleId = "third" }, Event(1, 180) with { EventId = "z" }]);
        Assert.Contains(output.Itens, i => i.LinhaId == RadarSamples.Lines[1]);
        Assert.Equal(3, output.Itens.Length);
    }

    private RadarConteudoCandidato Select(RadarSessaoResponse session, EventoParadaDto[] events)
        => selector.Selecionar(session, "Bom Repouso sintético", events, RadarSamples.Now, RadarSamples.Now, 45);
    private static EventoParadaDto Event(int line, int seconds) => RadarSamples.Event(RadarSamples.Stop, RadarSamples.Lines[line], seconds);
}

internal static class RadarSamples
{
    public static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-06T18:00:00Z");
    public static readonly Guid Stop = Guid.Parse("20000000-0000-0000-0000-000000000002");
    public static readonly Guid[] Lines = Enumerable.Range(1, 4).Select(n => Guid.Parse($"10000000-0000-0000-0000-{n:000000000000}")).ToArray();
    public static RadarContexto Context(Guid line) => new(line, line, line, line);
    public static RadarSessaoResponse Session(Guid? stop = null, Guid[]? lines = null)
    {
        lines ??= [Lines[0]];
        return new(Guid.NewGuid(), Guid.NewGuid(), stop ?? Stop, lines.Select(Context).ToArray(), lines, [],
            10, "ativa", Now, Now.AddHours(1), 1);
    }
    public static EventoParadaDto Event(Guid stop, Guid line, int seconds = 120) => new("event-" + line,
        TiposEventoParada.Arrival, line, "884", "onibus", "onibus", line, line, line, stop, Guid.NewGuid(),
        "vehicle-" + line, null, null, null, null, null, Now.AddSeconds(seconds), seconds,
        "PhysicalCausal", "estimativa_fisica", Now.AddSeconds(-5), true);
}
