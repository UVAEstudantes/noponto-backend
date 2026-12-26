using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

public sealed class ItsDirecionadaShadowTests
{
    private static readonly DateTimeOffset Agora =
        DateTimeOffset.Parse("2026-12-24T12:00:00Z");
    private static readonly Guid SentidoA = Guid.NewGuid();
    private static readonly Guid SentidoB = Guid.NewGuid();

    private sealed class ClienteFake : IItsDirecionadaClient
    {
        public Queue<ItsDirecionadaResposta> Respostas { get; } = new();
        public List<(string Id, DateTimeOffset Minuto)> Chamadas { get; } = [];

        public Task<ItsDirecionadaResposta> ConsultarAsync(
            string idVeiculo, DateTimeOffset minutoUtc, CancellationToken ct)
        {
            Chamadas.Add((idVeiculo, minutoUtc));
            return Task.FromResult(Respostas.Count > 0
                ? Respostas.Dequeue()
                : Resposta([]));
        }
    }

    private static ItsDirecionadaResposta Resposta(
        List<GpsDatarioVehicleDto> registros,
        Dictionary<string, string>? providers = null) => new(
        registros,
        providers ?? new Dictionary<string, string>
        {
            ["conecta"] = "ok", ["conecta_sistema_rio"] = "ok",
            ["maxtrack"] = "ok", ["zirix"] = "ok",
        });

    private static GpsDatarioVehicleDto Registro(string id, string fornecedor,
        DateTimeOffset gps, string servico = "884", string? sentido = null,
        double lat = -22.9000, double lon = -43.2000,
        string? route = null, string? trip = null) => new()
    {
        IdVeiculo = id,
        Fornecedor = fornecedor,
        Sistema = "sppo",
        Modo = "onibus",
        Servico = servico,
        Sentido = sentido,
        Latitude = lat,
        Longitude = lon,
        Velocidade = 20,
        RouteId = route,
        TripId = trip,
        Datetime = gps.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
    };

    private static PosicaoVeiculoDto Posicao(Guid? sentido,
        string veiculo = "D86227", string linha = "884",
        DateTimeOffset? gps = null, double? progresso = 0.40,
        string direction = "0", string fonte = "GTFSRT_BUS",
        double lat = -22.9000, double lon = -43.2000) => new()
    {
        Ordem = veiculo,
        CodigoLinha = linha,
        TipoRota = "onibus",
        ModalFonte = "ONIBUS",
        SentidoId = sentido,
        Latitude = lat,
        Longitude = lon,
        TimestampGps = gps ?? Agora,
        TimestampServidor = Agora,
        PosicaoNaRota = progresso,
        ObservacaoEstrutural = new GpsObservation
        {
            VehicleId = veiculo,
            Latitude = lat,
            Longitude = lon,
            GpsTimestamp = gps ?? Agora,
            Source = fonte,
            Provider = "GTFS",
            DirectionId = direction,
            ServiceCode = linha,
        },
    };

    private static ItsDirecionadaShadowService Servico(ClienteFake cliente,
        bool enabled = true, int maxConsultas = 6, int controle = 0,
        Func<double>? sorteio = null) => new(
        new ItsDirecionadaShadowOptions
        {
            Enabled = enabled,
            MaxConsultasPorMinuto = maxConsultas,
            ControlePercentual = controle,
            IntervaloMinimoEntreConsultasMs = 0,
        },
        cliente,
        sorteio ?? (() => 0.99),
        (_, _) => Task.CompletedTask);

    private static void Sumir(ItsDirecionadaShadowService servico,
        string veiculo = "D86227", string linha = "884")
    {
        servico.ObservarCiclo([Posicao(SentidoA, veiculo, linha)], Agora);
        servico.ObservarCiclo([], Agora.AddSeconds(10));
        servico.ObservarCiclo([], Agora.AddSeconds(80));
    }

    [Fact]
    public async Task FlagDesligadaNaoObservaNemConsultaEEntradaIntacta()
    {
        var cliente = new ClienteFake();
        var servico = Servico(cliente, enabled: false);
        var entrada = new List<PosicaoVeiculoDto> { Posicao(SentidoA) };
        servico.ObservarCiclo(entrada, Agora);
        servico.ObservarCiclo([], Agora.AddMinutes(5));
        Assert.Equal(0, await servico.ExecutarRodadaAsync(Agora.AddMinutes(5)));
        Assert.Empty(cliente.Chamadas);
        var estado = servico.Estado(Agora.AddMinutes(5));
        Assert.False(estado.Ativo);
        Assert.Equal(0, estado.VeiculosAcompanhados);
        Assert.Single(entrada);
        Assert.Equal("D86227", entrada[0].Ordem);
    }

    [Fact]
    public async Task FlagLigadaNaoAlteraEntradaOperacional()
    {
        var cliente = new ClienteFake();
        var servico = Servico(cliente);
        var posicao = Posicao(SentidoA);
        var entrada = new List<PosicaoVeiculoDto> { posicao };
        servico.ObservarCiclo(entrada, Agora);
        await servico.ExecutarRodadaAsync(Agora);
        Assert.Single(entrada);
        Assert.Same(posicao, entrada[0]);
        Assert.Equal(SentidoA, entrada[0].SentidoId);
        Assert.Empty(cliente.Chamadas);
    }

    [Fact]
    public async Task SumiuConsultaM1DedupeFornecedorSentidoZirixESn884()
    {
        var cliente = new ClienteFake();
        var consultaEm = Agora.AddSeconds(80);
        cliente.Respostas.Enqueue(Resposta(
        [
            Registro("D86227", "conecta", consultaEm.AddSeconds(-70),
                servico: "SN884", route: "O0884AAN0A", trip: "trip-inutil"),
            Registro("D86227", "conecta", consultaEm.AddSeconds(-20),
                servico: "SN884", lat: -22.9005, route: "O0884AAN0A",
                trip: "trip-inutil"),
            Registro("D86227", "zirix", consultaEm.AddSeconds(-40),
                servico: "SN884", sentido: "ida"),
            Registro("D86227", "zirix", consultaEm.AddSeconds(-30),
                servico: "SN884", sentido: ""),
        ]));
        var servico = Servico(cliente);
        Sumir(servico);
        Assert.Equal(1, await servico.ExecutarRodadaAsync(consultaEm));
        var chamada = Assert.Single(cliente.Chamadas);
        Assert.Equal("D86227", chamada.Id);
        Assert.Equal(Agora.AddMinutes(0), chamada.Minuto); // m-1 de 12:01:20
        var estado = servico.Estado(consultaEm);
        Assert.Equal(4, estado.RegistrosBrutos);
        Assert.Equal(2, estado.RegistrosAposDedupe);
        Assert.Equal(2, estado.DuplicadosDescartados);
        Assert.Equal(1, estado.PosicaoFornecedorConecta);
        Assert.Equal(1, estado.SentidoZirixPresente);
        Assert.Equal(1, estado.RouteConectaPresente);
        Assert.Equal(1, estado.TripConectaIgnorado);
        Assert.Equal(1, estado.ServicoSn884Mapeado);
        Assert.Equal(1, estado.GpsUtil);
        // So ITS: nao confirmado, nunca sucesso antes do retorno do GTFS.
        Assert.Equal(1, estado.AchadoNaoConfirmado);
        Assert.Equal(0, estado.PonteCorreta);
        Assert.Equal(1, estado.PontesPendentes);
        // Retorno GTFS mesma linha/sentido, progresso avancando: ponte certa.
        servico.ObservarCiclo(
            [Posicao(SentidoA, gps: consultaEm.AddSeconds(60),
                progresso: 0.45, lat: -22.9010)],
            consultaEm.AddSeconds(60));
        estado = servico.Estado(consultaEm.AddSeconds(60));
        Assert.Equal(1, estado.PonteCorreta);
        Assert.Equal(0, estado.PonteErrada);
        Assert.Equal(0, estado.PontesPendentes);
    }

    [Fact]
    public async Task PonteErradaQuandoRetornoOutroSentidoEProgressoRegride()
    {
        var cliente = new ClienteFake();
        var consultaEm = Agora.AddSeconds(80);
        cliente.Respostas.Enqueue(Resposta(
        [
            Registro("D86227", "zirix", consultaEm.AddSeconds(-20),
                sentido: "ida"),
        ]));
        var servico = Servico(cliente);
        Sumir(servico);
        await servico.ExecutarRodadaAsync(consultaEm);
        servico.ObservarCiclo(
            [Posicao(SentidoB, gps: consultaEm.AddSeconds(60),
                progresso: 0.10, direction: "1")],
            consultaEm.AddSeconds(60));
        var estado = servico.Estado(consultaEm.AddSeconds(60));
        Assert.Equal(0, estado.PonteCorreta);
        Assert.Equal(1, estado.PonteErrada);
        Assert.Equal(1, estado.PonteErradaSentido);
    }

    [Fact]
    public async Task ProviderIncompletoNaoEhNaoAchadoEVazioTentaM2()
    {
        var cliente = new ClienteFake();
        var consultaEm = Agora.AddSeconds(80);
        cliente.Respostas.Enqueue(Resposta([],
            new Dictionary<string, string>
            {
                ["conecta"] = "ok", ["zirix"] = "pending",
            }));
        cliente.Respostas.Enqueue(Resposta([]));
        cliente.Respostas.Enqueue(Resposta([]));
        var servico = Servico(cliente);
        Sumir(servico);
        await servico.ExecutarRodadaAsync(consultaEm);
        var estado = servico.Estado(consultaEm);
        Assert.Equal(1, estado.ProviderIncompleto);
        Assert.Equal(1, estado.ProviderPending);
        Assert.Equal(0, estado.NaoAchadoEpisodio);
        Assert.Single(cliente.Chamadas);
        // Retry apos 120s: m-1 vazio com providers ok, depois m-2.
        var retryEm = consultaEm.AddSeconds(130);
        servico.ObservarCiclo([], retryEm);
        await servico.ExecutarRodadaAsync(retryEm);
        estado = servico.Estado(retryEm);
        Assert.Equal(3, cliente.Chamadas.Count);
        Assert.Equal(1, estado.ConsultasFallbackMinuto2);
        Assert.Equal(1, estado.NaoAchadoEpisodio);
    }

    [Fact]
    public async Task GpsVelhoEServicoDivergenteSaoInuteisSemSucesso()
    {
        var cliente = new ClienteFake();
        var consultaEm = Agora.AddSeconds(80);
        cliente.Respostas.Enqueue(Resposta(
        [
            Registro("D86227", "zirix", consultaEm.AddSeconds(-200),
                servico: "999", sentido: "ida"),
        ]));
        var servico = Servico(cliente);
        Sumir(servico);
        await servico.ExecutarRodadaAsync(consultaEm);
        var estado = servico.Estado(consultaEm);
        Assert.Equal(1, estado.GpsVelho);
        Assert.Equal(1, estado.ServicoDivergente);
        Assert.Equal(1, estado.AchadoInutil);
        Assert.Equal(0, estado.AchadoNaoConfirmado);
        Assert.Equal(0, estado.PontesPendentes);
        Assert.Equal(0, estado.PonteCorreta);
    }

    [Fact]
    public async Task ControlePareadoMedeIdAtrasoDistanciaESentido()
    {
        var cliente = new ClienteFake();
        var consultaEm = Agora.AddSeconds(80);
        cliente.Respostas.Enqueue(Resposta(
        [
            Registro("D86227", "zirix", consultaEm.AddSeconds(-20),
                sentido: "ida"),
        ]));
        cliente.Respostas.Enqueue(Resposta(
        [
            Registro("D86345", "zirix", consultaEm.AddSeconds(-10),
                sentido: "volta", lat: -22.9005),
            Registro("D86345", "conecta", consultaEm.AddSeconds(-25),
                route: "O0884AAN0A"),
        ]));
        var sorteios = new Queue<double>([0.0, 0.10, 0.0]);
        var servico = Servico(cliente, controle: 15,
            sorteio: () => sorteios.Count > 0 ? sorteios.Dequeue() : 0.99);
        servico.ObservarCiclo(
            [Posicao(SentidoA), Posicao(SentidoB, "D86345", direction: "1")],
            Agora);
        servico.ObservarCiclo(
            [Posicao(SentidoB, "D86345", direction: "1",
                gps: Agora.AddSeconds(10))],
            Agora.AddSeconds(10));
        servico.ObservarCiclo(
            [Posicao(SentidoB, "D86345", direction: "1",
                gps: consultaEm)],
            consultaEm);
        await servico.ExecutarRodadaAsync(consultaEm);
        Assert.Equal(2, cliente.Chamadas.Count);
        Assert.Equal("D86345", cliente.Chamadas[1].Id);
        var estado = servico.Estado(consultaEm);
        Assert.Equal(1, estado.ConsultasControle);
        Assert.Equal(1, estado.ControleIdAchado);
        Assert.Equal(1, estado.ControleGpsUtil);
        Assert.Equal(1, estado.ControleDistanciaAte100m);
        Assert.Equal(1, estado.ControleAtrasoAte30s);
        Assert.Equal(1, estado.ControleSentidoConfere);
        Assert.Equal(0, estado.ControleSentidoDivergue);
    }

    [Fact]
    public async Task TetoPorMinutoEEstratosLimitamSorteio()
    {
        var cliente = new ClienteFake();
        var servico = Servico(cliente, maxConsultas: 2);
        var frota = Enumerable.Range(0, 5)
            .Select(i => Posicao(SentidoA, $"D{i:00000}", "838")).ToArray();
        servico.ObservarCiclo(frota, Agora);
        servico.ObservarCiclo([], Agora.AddSeconds(10));
        servico.ObservarCiclo([], Agora.AddSeconds(80));
        await servico.ExecutarRodadaAsync(Agora.AddSeconds(80));
        Assert.Equal(2, cliente.Chamadas.Count);
        var estado = servico.Estado(Agora.AddSeconds(80));
        Assert.Equal(2, estado.ConsultasUltimoMinuto);
        Assert.Equal(5, estado.Estratos.Sum(x => x.Elegiveis));
        Assert.Equal(2, estado.Estratos.Sum(x => x.Consultados));
        // Mesmo minuto: sem orcamento, nenhuma consulta nova.
        await servico.ExecutarRodadaAsync(Agora.AddSeconds(90));
        Assert.Equal(2, cliente.Chamadas.Count);
        Assert.True(servico.Estado(Agora.AddSeconds(90)).RodadasSemOrcamento > 0);
    }

    [Fact]
    public async Task SemSentidoPorMaisDe60sTambemEhEpisodio()
    {
        var cliente = new ClienteFake();
        cliente.Respostas.Enqueue(Resposta(
        [
            Registro("D86227", "zirix", Agora.AddSeconds(70),
                sentido: "ida"),
        ]));
        var servico = Servico(cliente);
        servico.ObservarCiclo([Posicao(null)], Agora);
        servico.ObservarCiclo([Posicao(null, gps: Agora.AddSeconds(80))],
            Agora.AddSeconds(80));
        await servico.ExecutarRodadaAsync(Agora.AddSeconds(80));
        Assert.Single(cliente.Chamadas);
        var estado = servico.Estado(Agora.AddSeconds(80));
        Assert.Equal(1, estado.EpisodiosAbertosSemSentido);
        Assert.Contains(estado.Estratos, x => x.Tipo == "sem_sentido");
    }

    [Fact]
    public async Task PausaQuandoFallbackItsServeOperacional()
    {
        var cliente = new ClienteFake();
        var servico = Servico(cliente);
        servico.ObservarCiclo(
            [Posicao(SentidoA, fonte: "ITS_CURRENT")], Agora);
        servico.ObservarCiclo([], Agora.AddSeconds(80));
        await servico.ExecutarRodadaAsync(Agora.AddSeconds(80));
        Assert.Empty(cliente.Chamadas);
        var estado = servico.Estado(Agora.AddSeconds(80));
        Assert.True(estado.PausadoFallback);
        Assert.True(estado.CiclosPausadosFallback > 0);
    }

    [Fact]
    public void OpcoesInvalidasDesligam()
    {
        var servico = Servico(new ClienteFake(), maxConsultas: 7);
        Assert.False(servico.Ativo);
        Assert.Equal("884", ItsDirecionadaShadowService.MapearServico("SN884"));
        Assert.Equal("838", ItsDirecionadaShadowService.MapearServico("838"));
    }

    private async Task<ItsDirecionadaShadowService> PonteSeguraPendente(
        string sentidoIts = "ida")
    {
        var cliente = new ClienteFake();
        var consultaEm = Agora.AddSeconds(80);
        cliente.Respostas.Enqueue(Resposta(
        [
            Registro("D86227", "zirix", consultaEm.AddSeconds(-20),
                sentido: sentidoIts, lat: -22.9010),
        ]));
        var servico = Servico(cliente);
        Sumir(servico);
        await servico.ExecutarRodadaAsync(consultaEm);
        return servico;
    }

    [Fact]
    public async Task PonteSeguraContaAparteEJulgadaNoRetorno()
    {
        var servico = await PonteSeguraPendente();
        var estado = servico.Estado(Agora.AddSeconds(80));
        Assert.Equal(1, estado.PonteSegura!.Avaliadas);
        Assert.Equal(1, estado.PonteSegura.Seguras);
        Assert.Equal(1, estado.PonteSegura.Pendentes);
        Assert.Equal(0, estado.PonteSegura.Correta);
        servico.ObservarCiclo(
            [Posicao(SentidoA, gps: Agora.AddSeconds(140),
                progresso: 0.45, lat: -22.9020)],
            Agora.AddSeconds(140));
        estado = servico.Estado(Agora.AddSeconds(140));
        Assert.Equal(1, estado.PonteCorreta);
        Assert.Equal(1, estado.PonteSegura!.Correta);
        Assert.Equal(0, estado.PonteSegura.Errada);
        Assert.Equal(0, estado.PonteSegura.Pendentes);
    }

    [Fact]
    public async Task PonteSeguraErradaQuandoRetornoOutroSentido()
    {
        var servico = await PonteSeguraPendente();
        servico.ObservarCiclo(
            [Posicao(SentidoB, gps: Agora.AddSeconds(140),
                progresso: 0.10, direction: "1", lat: -22.9020)],
            Agora.AddSeconds(140));
        var estado = servico.Estado(Agora.AddSeconds(140));
        Assert.Equal(1, estado.PonteErrada);
        Assert.Equal(1, estado.PonteSegura!.Errada);
        Assert.Equal(1, estado.PonteSegura.ErradaSentido);
        Assert.Equal(0, estado.PonteSegura.Correta);
    }

    [Fact]
    public async Task SentidoItsDivergenteFicaForaDoSubgrupoSeguro()
    {
        var servico = await PonteSeguraPendente(sentidoIts: "volta");
        var estado = servico.Estado(Agora.AddSeconds(80));
        // A ponte geral existe; so o subgrupo seguro recusa.
        Assert.Equal(1, estado.PontesPendentes);
        Assert.Equal(1, estado.PonteSegura!.Avaliadas);
        Assert.Equal(0, estado.PonteSegura.Seguras);
        Assert.Equal(1, estado.PonteSegura.RecusadaSentido);
        servico.ObservarCiclo(
            [Posicao(SentidoB, gps: Agora.AddSeconds(140),
                progresso: 0.10, direction: "1", lat: -22.9020)],
            Agora.AddSeconds(140));
        estado = servico.Estado(Agora.AddSeconds(140));
        Assert.Equal(1, estado.PonteCorreta + estado.PonteErrada);
        Assert.Equal(0, estado.PonteSegura!.Correta);
        Assert.Equal(0, estado.PonteSegura.Errada);
        Assert.Equal(0, estado.PonteSegura.SemRetorno);
    }

    [Fact]
    public async Task PonteSeguraSemRetornoExpiraContada()
    {
        var servico = await PonteSeguraPendente();
        var estado = servico.Estado(Agora.AddSeconds(80).AddMinutes(16));
        Assert.Equal(1, estado.PonteSemRetorno);
        Assert.Equal(1, estado.PonteSegura!.SemRetorno);
        Assert.Equal(0, estado.PonteSegura.Pendentes);
    }

    [Fact]
    public async Task EstratosDaPonteSeparamFornecedorIdadeDoSentidoELatencia()
    {
        var cliente = new ClienteFake();
        // Posicao nova da conecta, sentido da zirix com 200s de idade:
        // a foto nao e coerente em tempo nem fornecedor, e o estrato
        // precisa mostrar isso em vez de esconder no total.
        cliente.Respostas.Enqueue(Resposta(
        [
            Registro("D86227", "conecta", Agora.AddSeconds(50),
                lat: -22.8982),
            Registro("D86227", "zirix", Agora.AddSeconds(-120),
                sentido: "ida", lat: -22.8990),
        ]));
        var servico = Servico(cliente);
        Sumir(servico);
        Assert.Equal(1, await servico.ExecutarRodadaAsync(
            Agora.AddSeconds(80)));

        var pendente = servico.Estado(Agora.AddSeconds(80));
        var entrada = pendente.PonteEstratos!.Single(x =>
            x.Escopo == "geral" && x.Dimensao == "fornecedores");
        Assert.Equal("posicao_conecta_sentido_zirix", entrada.Valor);
        Assert.Equal(1, entrada.Entradas);
        Assert.Equal(1, entrada.Pendentes);
        Assert.Null(entrada.DivergenciaPercentual);

        // Volta no outro sentido 120s depois da consulta.
        servico.ObservarCiclo(
            [Posicao(SentidoB, gps: Agora.AddSeconds(200),
                progresso: 0.45, direction: "1", lat: -22.8982)],
            Agora.AddSeconds(200));
        var estado = servico.Estado(Agora.AddSeconds(200));
        Assert.Equal(1, estado.PonteErradaSentido);
        foreach (var (dimensao, valor) in new[]
        {
            ("tipo", "sumiu"), ("duracao", "61_120"),
            ("progresso", "0_50"),
            ("fornecedores", "posicao_conecta_sentido_zirix"),
            ("idade_sentido", "acima_90"),
            ("latencia_retorno", "ate_180"),
        })
        {
            var estrato = estado.PonteEstratos!.Single(x =>
                x.Escopo == "geral" && x.Dimensao == dimensao);
            Assert.Equal(valor, estrato.Valor);
            Assert.Equal(1, estrato.Entradas);
            Assert.Equal(1, estrato.Errada);
            Assert.Equal(1, estrato.ErradaSentido);
            Assert.Equal(100.0, estrato.DivergenciaPercentual);
        }
        // A ponte entrou no filtro seguro e o estrato segura acompanha.
        Assert.Contains(estado.PonteEstratos!, x =>
            x.Escopo == "segura" && x.Dimensao == "idade_sentido"
            && x.Valor == "acima_90" && x.Errada == 1);
    }

    [Fact]
    public async Task EstratoSemRetornoFechaNaExpiracaoDaPonte()
    {
        var cliente = new ClienteFake();
        cliente.Respostas.Enqueue(Resposta(
            [Registro("D86227", "zirix", Agora.AddSeconds(50),
                sentido: "ida", lat: -22.8982)]));
        var servico = Servico(cliente);
        Sumir(servico);
        Assert.Equal(1, await servico.ExecutarRodadaAsync(
            Agora.AddSeconds(80)));

        var estado = servico.Estado(Agora.AddMinutes(20));
        Assert.Equal(1, estado.PonteSemRetorno);
        var latencia = estado.PonteEstratos!.Single(x =>
            x.Escopo == "geral" && x.Dimensao == "latencia_retorno");
        Assert.Equal("sem_retorno", latencia.Valor);
        Assert.Equal(1, latencia.Entradas);
        Assert.Equal(1, latencia.SemRetorno);
        Assert.Equal(0, latencia.Pendentes);
        Assert.Null(latencia.DivergenciaPercentual);
        Assert.Equal(100.0, latencia.SemRetornoPercentual);
    }
}
