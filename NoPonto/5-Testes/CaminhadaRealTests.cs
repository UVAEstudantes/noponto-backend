using System.Net;
using Microsoft.Extensions.Configuration;
using NoPonto.Application.Rotas;
using Xunit;

namespace NoPonto.Tests;

// Caminhada real via OSRM foot: matriz /table em lote, cache,
// fallback para a reta quando o OSRM falha ou esta desligado e
// guarda de plausibilidade contra snap em rua errada.
public sealed class CaminhadaRealTests
{
    private sealed class Manipulador(
        Func<HttpRequestMessage, HttpResponseMessage> responder)
        : HttpMessageHandler
    {
        public int Chamadas;
        public string? UltimaUrl;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage pedido, CancellationToken ct)
        {
            Chamadas++;
            UltimaUrl = pedido.RequestUri!.ToString();
            return Task.FromResult(responder(pedido));
        }
    }

    private sealed class Fabrica(HttpMessageHandler manipulador)
        : IHttpClientFactory
    {
        public HttpClient CreateClient(string nome) =>
            new(manipulador, disposeHandler: false);
    }

    private static CaminhadaRealService Servico(
        Manipulador manipulador, bool habilitado = true,
        string? baseUrl = "http://osrm-teste:5000")
    {
        CaminhadaRealService.LimparEstadoParaTeste();
        var configuracao = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Osrm:Habilitado"] = habilitado.ToString(),
                ["Osrm:BaseUrl"] = baseUrl
            }).Build();
        return new CaminhadaRealService(
            new Fabrica(manipulador), configuracao);
    }

    private static HttpResponseMessage Ok(string json) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(json)
    };

    [Fact]
    public async Task MatrizLeDuracaoEDistanciaDoTable()
    {
        var manipulador = new Manipulador(_ => Ok(
            """{"code":"Ok","durations":[[0,1340],[600,null]],"distances":[[0,1855.6],[800,null]]}"""));
        var servico = Servico(manipulador);

        var matriz = await servico.MatrizAsync(
            [(-22.9035, -43.2096), (-22.91, -43.20)],
            [(-22.9035, -43.2096), (-22.91, -43.20)],
            CancellationToken.None);

        Assert.Equal(1855.6, matriz[0, 1]!.DistanciaMetros);
        Assert.Equal(1340.0 / 60, matriz[0, 1]!.TempoMinutos, 6);
        Assert.True(matriz[0, 1]!.Real);
        // Sem rota entre os pontos: null, trecho fica na reta.
        Assert.Null(matriz[1, 1]);
        Assert.Contains("sources=0;1", manipulador.UltimaUrl);
        Assert.Contains("destinations=2;3", manipulador.UltimaUrl);
        Assert.Contains("annotations=duration,distance",
            manipulador.UltimaUrl);
    }

    [Fact]
    public async Task SemBaseUrlUsaOsrmNaRedeInterna()
    {
        var manipulador = new Manipulador(_ => Ok(
            """{"code":"Ok","durations":[[300]],"distances":[[400]]}"""));
        var servico = Servico(manipulador, baseUrl: null);

        await servico.MatrizAsync(
            [(-22.90, -43.20)], [(-22.91, -43.21)],
            CancellationToken.None);

        Assert.StartsWith("http://osrm:5000/table/v1/foot/",
            manipulador.UltimaUrl);
    }

    [Fact]
    public async Task SegundaChamadaUsaCacheSemHttp()
    {
        var manipulador = new Manipulador(_ => Ok(
            """{"code":"Ok","durations":[[300]],"distances":[[400]]}"""));
        var servico = Servico(manipulador);
        (double, double)[] origem = [(-22.90, -43.20)];
        (double, double)[] destino = [(-22.91, -43.21)];

        await servico.MatrizAsync(origem, destino, CancellationToken.None);
        var matriz = await servico.MatrizAsync(
            origem, destino, CancellationToken.None);

        Assert.Equal(1, manipulador.Chamadas);
        Assert.Equal(400, matriz[0, 0]!.DistanciaMetros);
    }

    [Fact]
    public async Task FalhaDoOsrmDevolveNullEEntraEmCooldown()
    {
        var manipulador = new Manipulador(_ =>
            new HttpResponseMessage(HttpStatusCode.BadGateway));
        var servico = Servico(manipulador);
        (double, double)[] origem = [(-22.90, -43.20)];
        (double, double)[] destino = [(-22.91, -43.21)];

        var matriz = await servico.MatrizAsync(
            origem, destino, CancellationToken.None);
        await servico.MatrizAsync(origem, destino, CancellationToken.None);

        Assert.Null(matriz[0, 0]);
        // Cooldown: a segunda busca nao paga outra chamada.
        Assert.Equal(1, manipulador.Chamadas);
    }

    [Fact]
    public async Task DesligadoNaoChamaHttp()
    {
        var manipulador = new Manipulador(_ => Ok(
            """{"code":"Ok","durations":[[300]],"distances":[[400]]}"""));
        var servico = Servico(manipulador, habilitado: false);

        var matriz = await servico.MatrizAsync(
            [(-22.90, -43.20)], [(-22.91, -43.21)],
            CancellationToken.None);

        Assert.Null(matriz[0, 0]);
        Assert.Equal(0, manipulador.Chamadas);
    }

    [Fact]
    public async Task GeometriaLeRouteGeoJsonCompleto()
    {
        var manipulador = new Manipulador(_ => Ok(
            """{"code":"Ok","routes":[{"geometry":{"type":"LineString","coordinates":[[-43.2001,-22.9001],[-43.205,-22.905],[-43.2099,-22.9099]]}}]}"""));
        var servico = Servico(manipulador);

        var geometrias = await servico.GeometriasAsync(
            [((-22.90, -43.20), (-22.91, -43.21))],
            CancellationToken.None);
        // Segunda vez sai do cache, sem HTTP novo.
        await servico.GeometriasAsync(
            [((-22.90, -43.20), (-22.91, -43.21))],
            CancellationToken.None);

        Assert.Contains("/route/v1/foot/-43.200000,-22.900000;"
            + "-43.210000,-22.910000?overview=full"
            + "&geometries=geojson", manipulador.UltimaUrl);
        Assert.Equal(1, manipulador.Chamadas);
        var pontos = geometrias[0];
        // Pontas pedidas ligadas ao snap, meio pelas ruas, tudo
        // em [latitude, longitude].
        Assert.Equal(5, pontos.Length);
        Assert.Equal([-22.90, -43.20], pontos[0]);
        Assert.Equal([-22.905, -43.205], pontos[2]);
        Assert.Equal([-22.91, -43.21], pontos[^1]);
    }

    [Fact]
    public async Task GeometriaNaoLigaRetaAtePontoLongeDoSnap()
    {
        // Destino tipo centro de campus: snap na rua de acesso,
        // ponto pedido bem longe. Tracado termina no snap, sem
        // reta atravessando a quadra ate o lado oposto.
        var manipulador = new Manipulador(_ => Ok(
            """{"code":"Ok","routes":[{"geometry":{"type":"LineString","coordinates":[[-43.2001,-22.9001],[-43.205,-22.905],[-43.2099,-22.9099]]}}]}"""));
        var servico = Servico(manipulador);

        var geometrias = await servico.GeometriasAsync(
            [((-22.90, -43.20), (-22.911, -43.218))],
            CancellationToken.None);

        Assert.Equal([-22.9099, -43.2099], geometrias[0][^1]);
    }

    [Fact]
    public async Task GeometriaSemRotaOuFalhaVoltaVazia()
    {
        var semRota = Servico(new Manipulador(_ => Ok(
            """{"code":"NoRoute","routes":[]}""")));
        var geometrias = await semRota.GeometriasAsync(
            [((-22.90, -43.20), (-22.91, -43.21))],
            CancellationToken.None);
        Assert.Empty(geometrias[0]);

        var falhando = Servico(new Manipulador(_ =>
            new HttpResponseMessage(HttpStatusCode.BadGateway)));
        geometrias = await falhando.GeometriasAsync(
            [((-22.90, -43.20), (-22.91, -43.21))],
            CancellationToken.None);
        Assert.Empty(geometrias[0]);
    }

    [Fact]
    public void PlausibilidadeRejeitaSnapErradoEVoltaAbsurda()
    {
        var trecho = new CaminhadaRealService.TrechoCaminhada(
            650, 8, true);
        Assert.NotNull(RotaDiretaService.Plausivel(trecho, 500));
        // Rua real nao encurta a reta em mais de 20%.
        Assert.Null(RotaDiretaService.Plausivel(
            trecho with { DistanciaMetros = 300 }, 500));
        // Nem multiplica por mais de quatro com folga.
        Assert.Null(RotaDiretaService.Plausivel(
            trecho with { DistanciaMetros = 3000 }, 500));
        Assert.Null(RotaDiretaService.Plausivel(null, 500));
    }

    [Fact]
    public void MontarRotaUsaTrechoRealNosTotaisENoRotulo()
    {
        var embarque = new RotaDiretaService.ParadaProxima
        {
            ParadaId = Guid.NewGuid(), Nome = "Embarque",
            Latitude = -22.90, Longitude = -43.20,
            DistanciaMetros = 400
        };
        var desembarque = new RotaDiretaService.ParadaProxima
        {
            ParadaId = Guid.NewGuid(), Nome = "Desembarque",
            Latitude = -22.91, Longitude = -43.21,
            DistanciaMetros = 200
        };
        var ocorrenciaEmbarque = new RotaDiretaService
            .OcorrenciaCandidata(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
                "884", "Linha 884", "Sentido Centro", Guid.NewGuid(),
                embarque.ParadaId, 1, 0.1, 0);
        var ocorrenciaDesembarque = ocorrenciaEmbarque with
        {
            ParadaId = desembarque.ParadaId, Ordem = 5,
            PosicaoTracado = 0.9, DistanciaAcumuladaMetros = 3000
        };
        var perna = new RotaDiretaService.PernaCandidata(
            ocorrenciaEmbarque, ocorrenciaDesembarque,
            embarque, desembarque, 3000);
        var caminhada = new RotaDiretaService.CaminhadaOpcao(
            new CaminhadaRealService.TrechoCaminhada(650, 8, true)
            {
                Geometria = [[-22.899, -43.199], [-22.8995, -43.1998],
                    [-22.90, -43.20]]
            },
            [], null);

        var rota = RotaDiretaService.MontarRotaPernas(
            (-22.899, -43.199, "Origem"),
            (-22.911, -43.211, "Destino"),
            [perna], [], 30, [null], [null], [[]],
            caminhada: caminhada);

        // Inicio real 650 m/8 min + fim na reta 200 m x 1,25.
        Assert.Equal(900, rota.DistanciaCaminhadaMetros);
        Assert.Equal(11.1, rota.TempoCaminhadaMinutos, 3);
        Assert.Contains("pelas ruas, caminho real",
            rota.Etapas[0].Descricao);
        Assert.Contains("linha reta, sem caminho real",
            rota.Etapas[^1].Descricao);
        // Etapa real desenha o tracado pelas ruas; a reta do
        // fim continua com dois pontos.
        Assert.Equal(3, rota.Etapas[0].Geometria.Length);
        Assert.Equal(2, rota.Etapas[^1].Geometria.Length);
    }

    [Fact]
    public void TremSaoCristovaoSaiPelaPassarelaNaoPeloMetro()
    {
        // Desembarque do trem em Sao Cristovao indo para a
        // Veiga: Acesso C e porta do metro, quem desce do
        // trem nao sai por ele sem pagar o metro. A ponta da
        // caminhada e a passarela do trem, mesmo com o POI
        // do Acesso C na base.
        var entrada = RotaDiretaService.EscolherEntrada(
            "São Cristóvão", "Trem", -22.9095, -43.2225,
            -22.911929, -43.221592,
            [new RotaDiretaService.EntradaEstacao(
                "Acesso C (Estação São Cristóvão)",
                -22.910394, -43.220010, "metro")]);
        Assert.NotNull(entrada);
        Assert.Contains("passarela", entrada.Nome);
        Assert.Equal(-22.910646, entrada.Latitude);
    }

    [Fact]
    public void MetroSaoCristovaoUsaAcessoC()
    {
        var entrada = RotaDiretaService.EscolherEntrada(
            "São Cristóvão", "Metrô", -22.9097, -43.2210,
            -22.911929, -43.221592, []);
        Assert.NotNull(entrada);
        Assert.Contains("Acesso C", entrada.Nome);
        Assert.Equal(-22.910394, entrada.Latitude);
    }

    [Fact]
    public void EntradaDoMetroNaoServeOTrem()
    {
        // subway_entrance importado vira POI "Entrada do
        // Metro": dono e o metro, nunca o trem.
        Assert.Equal("metro", RotaDiretaService.ModalDaEntradaPoi(
            "Acesso C (Estação São Cristóvão)",
            "Entrada do Metrô"));
        var entrada = RotaDiretaService.EscolherEntrada(
            "Central", "Trem", -22.9035, -43.1910,
            -22.9100, -43.2000,
            [new RotaDiretaService.EntradaEstacao(
                "Acesso do metrô", -22.9040, -43.1915, "metro")]);
        Assert.Null(entrada);
    }

    [Fact]
    public void EntradaLongeDaEstacaoNaoEntra()
    {
        var entrada = RotaDiretaService.EscolherEntrada(
            "Central", "Trem", -22.9035, -43.1910,
            -22.9100, -43.2000,
            [new RotaDiretaService.EntradaEstacao(
                "Acesso longe", -22.9200, -43.2100)]);
        Assert.Null(entrada);
    }

    [Fact]
    public void VeigaDestinoViraEntradaIbituruna()
    {
        var lugar = RotaDiretaService.AplicarEntradaCurada(
            (-22.911151, -43.220605,
                "Universidade Veiga de Almeida"));
        Assert.Equal(-22.911929, lugar.Latitude);
        Assert.Equal(-43.221592, lugar.Longitude);
        // Lugar salvo como "UVA" no meio do campus tambem
        // vira a entrada da Ibituruna.
        var salvo = RotaDiretaService.AplicarEntradaCurada(
            (-22.911151, -43.220605, "UVA"));
        Assert.Equal(-22.911929, salvo.Latitude);
        Assert.Equal(-43.221592, salvo.Longitude);
    }
}
