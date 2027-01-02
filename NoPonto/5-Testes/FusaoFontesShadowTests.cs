using Microsoft.Extensions.Configuration;
using NoPonto.API.Controllers;
using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

public sealed class FusaoFontesShadowTests
{
    private static readonly DateTimeOffset Agora =
        DateTimeOffset.Parse("2027-01-02T13:00:00Z");

    private static FusaoFontesShadowService Servico(
        FusaoFontesShadowOptions? opcoes = null) =>
        new(opcoes ?? new FusaoFontesShadowOptions { Enabled = true });

    private static GpsObservation Obs(string id, string provider,
        string? servico = "838", string? directionId = null,
        string? sentidoTexto = null, string? route = null,
        string? trip = null, string? shape = null,
        bool velocidadeConfiavel = true, double? bearing = 90,
        int idadeSegundos = 10) => new()
    {
        VehicleId = id,
        Latitude = -22.9,
        Longitude = -43.2,
        GpsTimestamp = Agora.AddSeconds(-idadeSegundos),
        SpeedKmh = velocidadeConfiavel ? 30 : 0,
        SpeedReliable = velocidadeConfiavel,
        Bearing = bearing,
        ServiceCode = servico,
        RouteId = route,
        DirectionId = directionId,
        SentidoTexto = sentidoTexto,
        ShapeId = shape,
        TripId = trip,
        Source = provider == "GTFSRT_BUS"
            ? GpsSourceNames.GtfsRealtimeBus : GpsSourceNames.ItsCurrent,
        Provider = provider,
        Modal = "ONIBUS",
        ReceivedAtUtc = Agora,
    };

    private static GpsSourceReadResult Leitura(
        StatusFonteGps status, params GpsObservation[] observacoes) =>
        new(status, observacoes, TimeSpan.FromMilliseconds(100));

    private static GpsSourceReadResult LeituraIts(
        params GpsObservation[] porFornecedor) =>
        new(StatusFonteGps.Sucesso,
            porFornecedor.GroupBy(x => x.VehicleId)
                .Select(g => g.First()).ToArray(),
            TimeSpan.FromMilliseconds(500))
        { ObservationsByProvider = porFornecedor };

    [Fact]
    public void FusaoPorCampoRecuperaSentidoZirixERouteConecta()
    {
        var servico = Servico();
        // Atual GTFS sem sentido/route/trip/shape e velocidade sentinela;
        // Zirix traz sentido textual, Conecta traz route/trip/shape.
        var gtfs = Leitura(StatusFonteGps.Sucesso,
            Obs("A1", "GTFSRT_BUS", directionId: null,
                velocidadeConfiavel: false, bearing: null));
        var its = LeituraIts(
            Obs("A1", "ZIRIX", sentidoTexto: "IDA", idadeSegundos: 20),
            Obs("A1", "CONECTA", route: "R838", trip: "T1", shape: "S1",
                directionId: "0", idadeSegundos: 30),
            Obs("B2", "ZIRIX", servico: "855", sentidoTexto: "VOLTA"));

        var resumo = servico.ObservarCiclo(gtfs, its, Agora, 600);
        var estado = servico.Estado();
        var c = estado.Contadores;

        Assert.True(resumo.FusaoRealizada);
        Assert.Equal(1, resumo.AtualVeiculos);
        Assert.Equal(2, resumo.FusaoVeiculos);
        Assert.Equal(1, resumo.RecuperadoPosicao);
        Assert.Equal(1, c["atual_veiculos"]);
        Assert.Equal(0, c.GetValueOrDefault("atual_sentido"));
        Assert.Equal(2, c["fusao_veiculos"]);
        Assert.Equal(2, c["fusao_sentido"]);
        Assert.Equal(1, c["fusao_route"]);
        Assert.Equal(1, c["fusao_trip"]);
        Assert.Equal(1, c["fusao_shape"]);
        Assert.Equal(1, c["so_fusao"]);
        Assert.Equal(1, c["em_ambos"]);
        // Sentido do A1 veio da Zirix (mais nova que a Conecta) e o do
        // B2 tambem; route/trip/shape vieram da Conecta.
        Assert.Equal(2, c["origem_sentido_zirix"]);
        Assert.Equal(1, c["origem_route_conecta"]);
        Assert.Equal(1, c["origem_trip_conecta"]);
        Assert.Equal(1, c["origem_shape_conecta"]);
        Assert.Equal(2, c["recuperado_sentido"]);
        Assert.Equal(1, c["recuperado_route"]);
        Assert.Equal(1, c["recuperado_posicao"]);
        // Sentinelas contadas sem apagar o veiculo da fusao.
        Assert.Equal(1, c["sentinela_velocidade_gtfs"]);
        Assert.Equal(1, c["sentinela_direcao_gtfs"]);
        Assert.Equal(2, c["fusao_velocidade_valida"]);
        // Linha piloto 855: veiculo so na fusao.
        Assert.Equal(1, c["linha_855_fusao_veiculos"]);
        Assert.Equal(1, c["linha_855_recuperado_posicao"]);
        Assert.Equal(1, c["linha_838_atual_veiculos"]);
        // Idade do campo sentido: media de 20s (A1) e 10s (B2).
        Assert.Equal(30, c["idade_sentido_soma_segundos"]);
        Assert.Equal(2, c["idade_sentido_amostras"]);
    }

    [Fact]
    public void RetornoJulgadoCorretoEErrado()
    {
        var servico = Servico();
        // Ciclo 1: A1 e B2 no atual.
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("A1", "GTFSRT_BUS", directionId: "0"),
                Obs("B2", "GTFSRT_BUS", servico: "855", directionId: "1")),
            LeituraIts(), Agora);
        // Ciclo 2: somem do atual; fusao ve A1 na 838 sentido 0 e B2 na
        // 884 (linha errada em relacao ao retorno).
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("C3", "GTFSRT_BUS", servico: "621")),
            LeituraIts(
                Obs("A1", "CONECTA", directionId: "0"),
                Obs("B2", "CONECTA", servico: "884", directionId: "1")),
            Agora.AddMinutes(1));
        // Ciclo 3: voltam ao atual nas linhas originais.
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("A1", "GTFSRT_BUS", directionId: "0"),
                Obs("B2", "GTFSRT_BUS", servico: "855", directionId: "1")),
            LeituraIts(), Agora.AddMinutes(2));

        var c = servico.Estado().Contadores;
        Assert.Equal(2, c["retorno_julgados"]);
        Assert.Equal(1, c["retorno_fusao_correta"]);
        Assert.Equal(1, c["retorno_fusao_errada_linha"]);
        Assert.Equal(0, c.GetValueOrDefault("retorno_sem_fusao"));
        Assert.Equal(1, c["linha_838_retorno_julgados"]);
        Assert.Equal(1, c["linha_838_retorno_fusao_correta"]);
        // B2 foi afirmado na 884 durante a ausencia: julgado na piloto 884.
        Assert.Equal(1, c["linha_884_retorno_fusao_errada"]);
    }

    [Fact]
    public void RetornoSemFusaoESemRetornoContados()
    {
        var servico = Servico(new FusaoFontesShadowOptions
        {
            Enabled = true,
            ExpiracaoEpisodioMinutos = 5,
        });
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso, Obs("A1", "GTFSRT_BUS"),
                Obs("B2", "GTFSRT_BUS", servico: "855")),
            LeituraIts(), Agora);
        // A1 some dos dois e volta: retorno sem fusao.
        // B2 some do atual, fusao ve, e nunca volta: sem retorno.
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("C3", "GTFSRT_BUS", servico: "621")),
            LeituraIts(Obs("B2", "ZIRIX", servico: "855",
                sentidoTexto: "IDA")),
            Agora.AddMinutes(1));
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso, Obs("A1", "GTFSRT_BUS")),
            LeituraIts(), Agora.AddMinutes(2));
        // Passa da expiracao do episodio do B2.
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso, Obs("A1", "GTFSRT_BUS")),
            LeituraIts(), Agora.AddMinutes(10));

        var c = servico.Estado().Contadores;
        Assert.Equal(1, c["retorno_sem_fusao"]);
        Assert.Equal(1, c["retorno_sem_retorno"]);
        Assert.Equal(1, c["linha_855_retorno_sem_retorno"]);
        Assert.Equal(0, c.GetValueOrDefault("retorno_julgados"));
    }

    [Fact]
    public void EstreiaJulgadaQuandoFusaoVeAntesDoAtual()
    {
        var servico = Servico();
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("C3", "GTFSRT_BUS", servico: "621")),
            LeituraIts(Obs("A1", "ZIRIX", sentidoTexto: "IDA")), Agora);
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso, Obs("A1", "GTFSRT_BUS")),
            LeituraIts(), Agora.AddMinutes(1));

        var c = servico.Estado().Contadores;
        Assert.Equal(1, c["estreia_julgados"]);
        Assert.Equal(1, c["estreia_fusao_correta"]);
        Assert.Equal(0, c.GetValueOrDefault("retorno_julgados"));
    }

    [Fact]
    public void GtfsVazioFundeItsContraAtualZero()
    {
        var servico = Servico();
        // Antes A1 estava no atual; depois o feed vem vazio provado e a
        // fusao continua vendo A1 pela ITS. Na volta, julga o retorno.
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("A1", "GTFSRT_BUS", directionId: "0")),
            LeituraIts(), Agora);
        var resumo = servico.ObservarCiclo(
            Leitura(StatusFonteGps.Vazio),
            LeituraIts(Obs("A1", "ZIRIX", sentidoTexto: "IDA"),
                Obs("B2", "CONECTA", servico: "855", route: "R855")),
            Agora.AddMinutes(1));
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("A1", "GTFSRT_BUS", directionId: "0")),
            LeituraIts(), Agora.AddMinutes(2));

        var c = servico.Estado().Contadores;
        Assert.True(resumo.FusaoRealizada);
        Assert.Equal(0, resumo.AtualVeiculos);
        Assert.Equal(2, resumo.FusaoVeiculos);
        Assert.Equal(1, c["ciclos_gtfs_vazio_com_fusao"]);
        Assert.Equal(1, c["feed_gtfs_vazio"]);
        Assert.Equal(3, c["leituras_its"]);
        Assert.Equal(2, c["so_fusao"]);
        Assert.Equal(2, c["recuperado_posicao"]);
        Assert.Equal(1, c["retorno_julgados"]);
        Assert.Equal(1, c["retorno_fusao_correta"]);
        Assert.Equal(0, c.GetValueOrDefault(
            "ciclos_pausados_gtfs_indisponivel"));
    }

    [Fact]
    public void GtfsFalhaColetaItsSemJulgarAusencia()
    {
        var servico = Servico();
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("A1", "GTFSRT_BUS", directionId: "0")),
            LeituraIts(), Agora);
        var resumo = servico.ObservarCiclo(
            Leitura(StatusFonteGps.Falha),
            LeituraIts(Obs("A1", "ZIRIX", sentidoTexto: "IDA"),
                Obs("B2", "CONECTA", servico: "884", route: "R884")),
            Agora.AddMinutes(1));
        // Volta ao atual sem episodio aberto pela falha: nada julgado.
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("A1", "GTFSRT_BUS", directionId: "0")),
            LeituraIts(), Agora.AddMinutes(2));

        var c = servico.Estado().Contadores;
        Assert.True(resumo.FusaoRealizada);
        Assert.Equal(2, resumo.FusaoVeiculos);
        Assert.Equal(1, c["ciclos_its_sem_gtfs"]);
        Assert.Equal(2, c["its_sem_gtfs_veiculos"]);
        Assert.Equal(1, c["its_sem_gtfs_sentido"]);
        Assert.Equal(1, c["its_sem_gtfs_route"]);
        Assert.Equal(1, c["linha_884_its_sem_gtfs_veiculos"]);
        Assert.Equal(0, c.GetValueOrDefault("so_fusao"));
        Assert.Equal(0, c.GetValueOrDefault("retorno_julgados"));
        Assert.Equal(0, c.GetValueOrDefault("retorno_sem_fusao"));
    }

    [Fact]
    public void GtfsIndisponivelSemItsPausa()
    {
        var servico = Servico();
        var resumo = servico.ObservarCiclo(
            Leitura(StatusFonteGps.Falha), null, Agora);
        var c = servico.Estado().Contadores;
        Assert.False(resumo.FusaoRealizada);
        Assert.Equal(1, c["ciclos_pausados_gtfs_indisponivel"]);
        Assert.Equal(1, c["feed_gtfs_falha"]);
        Assert.Equal(0, c.GetValueOrDefault("leituras_its"));
        Assert.Equal(0, c.GetValueOrDefault("fusao_veiculos"));
    }

    [Fact]
    public void FeedVazioEAnomaloPorQuedaDetectados()
    {
        var servico = Servico();
        // GPS acompanha o relogio do ciclo para a idade nao virar anomalia.
        GpsObservation[] Muitos(int total, int ciclo) =>
            Enumerable.Range(0, total)
                .Select(i => Obs($"V{i}", "GTFSRT_BUS", servico: "621",
                    idadeSegundos: 10 - ciclo * 60))
                .ToArray();
        for (var ciclo = 0; ciclo < 4; ciclo++)
            servico.ObservarCiclo(
                Leitura(StatusFonteGps.Sucesso, Muitos(200, ciclo)),
                LeituraIts(), Agora.AddMinutes(ciclo));
        // Queda para 10 veiculos: anomalo contra a mediana de 200.
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso, Muitos(10, 5)),
            LeituraIts(), Agora.AddMinutes(5));
        // Feed vazio sem ITS neste ciclo: registrado, sem fusao.
        servico.ObservarCiclo(
            Leitura(StatusFonteGps.Vazio), null, Agora.AddMinutes(6));

        var estado = servico.Estado();
        var c = estado.Contadores;
        Assert.Equal(1, c["feed_gtfs_anomalo_queda"]);
        Assert.Equal(1, c["feed_gtfs_vazio"]);
        Assert.NotNull(estado.UltimoAnomaloGtfsEm);
        Assert.NotNull(estado.UltimoVazioGtfsEm);
    }

    [Fact]
    public void FeedAnomaloPorIdadeMediana()
    {
        var servico = Servico();
        var velhos = Enumerable.Range(0, 10)
            .Select(i => Obs($"V{i}", "GTFSRT_BUS", servico: "621",
                idadeSegundos: 200))
            .ToArray();
        servico.ObservarCiclo(Leitura(StatusFonteGps.Sucesso, velhos),
            LeituraIts(), Agora);
        var c = servico.Estado().Contadores;
        Assert.Equal(1, c["feed_gtfs_anomalo_idade"]);
        // Candidato velho demais nao entra na fusao.
        Assert.Equal(10, c["candidatos_excluidos_idade"]);
        Assert.Equal(0, c.GetValueOrDefault("fusao_veiculos"));
        Assert.Equal(10, c["so_atual"]);
    }

    [Fact]
    public void SentidoItsPreservadoNoModeloInterno()
    {
        var dto = new GpsDatarioVehicleDto
        {
            IdVeiculo = "A1",
            Fornecedor = "zirix",
            Sistema = "sppo",
            Modo = "onibus",
            Servico = "SN884",
            Sentido = " volta ",
            Latitude = -22.9,
            Longitude = -43.2,
            Velocidade = 999,
            Direcao = -1,
            Datetime = "2027-01-02T12:59:50Z",
        };
        var obs = DatarioGpsSource.Map(dto);
        Assert.NotNull(obs);
        Assert.Equal("VOLTA", obs!.SentidoTexto);
        Assert.Equal("884", obs.ServiceCode);
        // Sentinelas: posicao fica, velocidade/direcao fora.
        Assert.False(obs.SpeedReliable);
        Assert.Equal(0, obs.SpeedKmh);
        Assert.Null(obs.Bearing);
    }

    [Fact]
    public void AgregadosPersistidosReusamColetaAgregados()
    {
        var fusao = Servico();
        fusao.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso, Obs("A1", "GTFSRT_BUS")),
            LeituraIts(Obs("B2", "ZIRIX", servico: "855",
                sentidoTexto: "IDA")),
            Agora, 700);
        var agregados = new ColetaAgregadosService(
            new ColetaAgregadosOptions());
        var lote = agregados.Preparar(Agora, null, null, fusao.Estado());
        var delta = Assert.Single(lote.Deltas);
        Assert.Equal(ColetaFontes.FusaoFontes, delta.Fonte);
        Assert.Equal(1, delta.Contadores["ciclos"]);
        Assert.Equal(1, delta.Contadores["recuperado_posicao"]);
        Assert.Equal(2, delta.Medidores["estado_veiculos"]);
        // Segundo flush sem ciclo novo: delta vazio, sem dupla contagem.
        agregados.Confirmar(lote, Agora);
        var lote2 = agregados.Preparar(Agora.AddMinutes(1), null, null,
            fusao.Estado());
        Assert.Empty(Assert.Single(lote2.Deltas).Contadores);
    }

    [Fact]
    public void DtoJanelaECriteriosSemAmostra()
    {
        var fusao = Servico();
        fusao.ObservarCiclo(
            Leitura(StatusFonteGps.Sucesso,
                Obs("A1", "GTFSRT_BUS", directionId: "0")),
            LeituraIts(Obs("B2", "CONECTA", servico: "884",
                route: "R884", trip: "T9", shape: "S9")),
            Agora, 800);
        var estado = fusao.Estado();
        var janela = FusaoFontesJanelaDto.De(estado.Contadores,
            estado.Medidores, estado);
        Assert.Equal(1, janela.Atual.Veiculos);
        Assert.Equal(2, janela.Fusao.Veiculos);
        Assert.Equal(100, janela.Atual.SentidoPercentual);
        Assert.Equal(50, janela.Fusao.RoutePercentual);
        Assert.Equal(1, janela.SoFusao);
        Assert.Equal("884", janela.LinhasPiloto[2].Linha);
        Assert.Equal(1, janela.LinhasPiloto[2].RecuperadoPosicao);
        var criterios = FusaoFontesCriterioDto.Avaliar(janela);
        var amostra = criterios.Single(x => x.Codigo == "amostra_julgada");
        Assert.False(amostra.Atendido);
        var erro = criterios.Single(x => x.Codigo == "erro_fusao_retorno");
        Assert.Null(erro.Atendido);
        Assert.Null(erro.ValorAtual);
    }

    [Fact]
    public void PadraoLigadoNoAppsettingsComRollbackPorAmbiente()
    {
        // Padrao da classe: ligada, cadencia de 60s, limites validos.
        var padrao = new FusaoFontesShadowOptions();
        Assert.True(padrao.Enabled);
        Assert.Equal(60, padrao.CadenciaSegundos);
        Assert.True(padrao.Valid());
        Assert.True(new FusaoFontesShadowService(padrao).Ativo);

        // Appsettings versionado tambem liga: a coleta comeca no deploy,
        // sem editar o servidor.
        var doAppsettings = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json", optional: false)
            .Build()
            .GetSection("FusaoFontesShadow")
            .Get<FusaoFontesShadowOptions>();
        Assert.NotNull(doAppsettings);
        Assert.True(doAppsettings.Enabled);
        Assert.Equal(60, doAppsettings.CadenciaSegundos);
        Assert.True(doAppsettings.Valid());

        // Rollback: FusaoFontesShadow__Enabled=false no ambiente vence o
        // appsettings (a variavel vira a chave FusaoFontesShadow:Enabled e
        // o ambiente e lido depois do appsettings no CreateBuilder).
        var comRollback = new ConfigurationBuilder()
            .AddJsonFile("appsettings.json", optional: false)
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["FusaoFontesShadow:Enabled"] = "false",
            })
            .Build()
            .GetSection("FusaoFontesShadow")
            .Get<FusaoFontesShadowOptions>();
        Assert.NotNull(comRollback);
        Assert.False(comRollback.Enabled);
        Assert.False(new FusaoFontesShadowService(comRollback).Ativo);
    }

    [Fact]
    public void OpcoesInvalidasDesligam()
    {
        var servico = Servico(new FusaoFontesShadowOptions
        {
            Enabled = true,
            CadenciaSegundos = 5,
        });
        Assert.False(servico.Ativo);
        Assert.False(servico.Estado().ConfiguracaoValida);
    }
}
