using System.Net;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Configuration;
using NoPonto.API.Configuration;
using NoPonto.API.Controllers;
using NoPonto.Application.Clima;
using Xunit;

namespace NoPonto.Tests;

// Clima via Open-Meteo: interpretacao do atual e das proximas
// horas, cache por regiao e hora, fallback com cache velho ou
// indisponivel quando a fonte falha e validacao da area.
public sealed class ClimaTests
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

    private sealed class Relogio(DateTimeOffset agora) : TimeProvider
    {
        public DateTimeOffset Agora { get; set; } = agora;
        public override DateTimeOffset GetUtcNow() => Agora;
    }

    // 2026-12-31 14:30 em Sao Paulo.
    private static readonly DateTimeOffset Tarde =
        new(2026, 12, 31, 17, 30, 0, TimeSpan.Zero);

    private static ClimaService Servico(
        Manipulador manipulador, Relogio relogio,
        bool habilitado = true)
    {
        ClimaService.LimparEstadoParaTeste();
        var configuracao = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Clima:Habilitado"] = habilitado.ToString(),
                ["Clima:BaseUrl"] = "https://clima-teste"
            }).Build();
        return new ClimaService(
            new Fabrica(manipulador), configuracao, relogio);
    }

    private static HttpResponseMessage Ok(string json) =>
        new(HttpStatusCode.OK) { Content = new StringContent(json) };

    // Serie horaria de 13:00 a 02:00 do dia seguinte, para a
    // selecao a partir da hora atual ser exercitada de verdade.
    private static string JsonOpenMeteo()
    {
        var tempos = new List<string>();
        var temperaturas = new List<string>();
        var sensacoes = new List<string>();
        var probabilidades = new List<string>();
        var precipitacoes = new List<string>();
        var codigos = new List<string>();
        var uvs = new List<string>();
        var ventos = new List<string>();
        var inicio = new DateTime(2026, 12, 31, 13, 0, 0);
        for (var i = 0; i < 14; i++)
        {
            tempos.Add($"\"{inicio.AddHours(i):yyyy-MM-ddTHH:mm}\"");
            temperaturas.Add((30 + i * 0.5).ToString("F1",
                System.Globalization.CultureInfo.InvariantCulture));
            sensacoes.Add((34 + i * 0.5).ToString("F1",
                System.Globalization.CultureInfo.InvariantCulture));
            probabilidades.Add((10 + i * 5).ToString());
            precipitacoes.Add(i == 2 ? "1.4" : "0.0");
            codigos.Add(i == 2 ? "61" : "2");
            uvs.Add((8.0 - i * 0.5).ToString("F1",
                System.Globalization.CultureInfo.InvariantCulture));
            ventos.Add("12.0");
        }
        string Serie(List<string> valores) =>
            "[" + string.Join(",", valores) + "]";
        return $$$"""
            {"utc_offset_seconds":-10800,
             "current":{"time":"2026-12-31T14:30","temperature_2m":31.2,
               "relative_humidity_2m":68,"apparent_temperature":36.1,
               "is_day":1,"precipitation":0.0,"rain":0.0,
               "weather_code":2,"wind_speed_10m":14.5,
               "wind_gusts_10m":28.0},
             "hourly":{"time":{{{Serie(tempos)}}},
               "temperature_2m":{{{Serie(temperaturas)}}},
               "apparent_temperature":{{{Serie(sensacoes)}}},
               "precipitation_probability":{{{Serie(probabilidades)}}},
               "precipitation":{{{Serie(precipitacoes)}}},
               "weather_code":{{{Serie(codigos)}}},
               "uv_index":{{{Serie(uvs)}}},
               "wind_speed_10m":{{{Serie(ventos)}}}}}
            """;
    }

    [Fact]
    public async Task InterpretaAtualProximasHorasEResumo()
    {
        var manipulador = new Manipulador(_ => Ok(JsonOpenMeteo()));
        var servico = Servico(manipulador, new Relogio(Tarde));

        var resposta = await servico.ObterAsync(
            -22.9119, -43.2216, CancellationToken.None);

        Assert.True(resposta.Disponivel);
        Assert.False(resposta.Desatualizado);
        Assert.Equal("open-meteo", resposta.Fonte);
        // Centro da regiao do cache, nao o ponto exato.
        Assert.Equal(-22.91, resposta.Latitude);
        Assert.Equal(-43.22, resposta.Longitude);
        var atual = resposta.Atual!;
        Assert.Equal(31.2, atual.TemperaturaC);
        Assert.Equal(36.1, atual.SensacaoC);
        Assert.Equal(68, atual.UmidadePercentual);
        Assert.Equal("Parcialmente nublado", atual.Descricao);
        Assert.True(atual.EhDia);
        Assert.Equal(14.5, atual.VentoKmh);
        Assert.Equal(28.0, atual.RajadaKmh);
        // UV da hora atual vem da serie horaria (14:00).
        Assert.Equal(7.5, atual.Uv);
        Assert.Equal(TimeSpan.FromHours(-3), atual.Horario.Offset);

        // Da hora atual em diante, teto de 12; 13:00 nao entra.
        Assert.Equal(12, resposta.ProximasHoras.Count);
        Assert.Equal(14, resposta.ProximasHoras[0].Horario.Hour);
        Assert.Equal("Chuva fraca",
            resposta.ProximasHoras[1].Descricao);
        Assert.Equal(20,
            resposta.ProximasHoras[1].ProbabilidadeChuvaPercentual);

        var resumo = resposta.ResumoProximas6Horas!;
        Assert.Equal(40, resumo.MaiorProbabilidadeChuvaPercentual);
        Assert.Equal(1.4, resumo.PrecipitacaoPrevistaMm);
        Assert.Equal(7.5, resumo.UvMaximo);
        Assert.Equal(33.0, resumo.TemperaturaMaximaC);

        Assert.StartsWith(
            "https://clima-teste/v1/forecast?latitude=-22.91"
            + "&longitude=-43.22", manipulador.UltimaUrl);
        Assert.Contains("current=temperature_2m", manipulador.UltimaUrl);
        Assert.Contains("uv_index", manipulador.UltimaUrl);
        Assert.Contains("timezone=America%2FSao_Paulo",
            manipulador.UltimaUrl);
    }

    [Fact]
    public async Task CachePorRegiaoEHoraSemNovaChamada()
    {
        var manipulador = new Manipulador(_ => Ok(JsonOpenMeteo()));
        var relogio = new Relogio(Tarde);
        var servico = Servico(manipulador, relogio);

        await servico.ObterAsync(-22.9119, -43.2216,
            CancellationToken.None);
        // Ponto vizinho na mesma regiao, mesma hora: cache.
        relogio.Agora = Tarde.AddMinutes(20);
        var resposta = await servico.ObterAsync(-22.9140, -43.2249,
            CancellationToken.None);
        Assert.Equal(1, manipulador.Chamadas);
        Assert.True(resposta.Disponivel);

        // Virada de hora busca de novo.
        relogio.Agora = Tarde.AddMinutes(31);
        await servico.ObterAsync(-22.9119, -43.2216,
            CancellationToken.None);
        Assert.Equal(2, manipulador.Chamadas);
    }

    [Fact]
    public async Task FalhaSemCacheIndisponivelECooldown()
    {
        var manipulador = new Manipulador(_ =>
            new HttpResponseMessage(HttpStatusCode.BadGateway));
        var servico = Servico(manipulador, new Relogio(Tarde));

        var resposta = await servico.ObterAsync(
            -22.91, -43.22, CancellationToken.None);
        await servico.ObterAsync(-22.91, -43.22,
            CancellationToken.None);

        Assert.False(resposta.Disponivel);
        Assert.Null(resposta.Atual);
        Assert.Empty(resposta.ProximasHoras);
        // Cooldown: a segunda leitura nao paga outra chamada.
        Assert.Equal(1, manipulador.Chamadas);
    }

    [Fact]
    public async Task FalhaComCacheVelhoDevolveDesatualizado()
    {
        var falhar = false;
        var manipulador = new Manipulador(_ => falhar
            ? new HttpResponseMessage(HttpStatusCode.BadGateway)
            : Ok(JsonOpenMeteo()));
        var relogio = new Relogio(Tarde);
        var servico = Servico(manipulador, relogio);

        await servico.ObterAsync(-22.91, -43.22,
            CancellationToken.None);
        falhar = true;
        relogio.Agora = Tarde.AddHours(2);
        var resposta = await servico.ObterAsync(
            -22.91, -43.22, CancellationToken.None);

        Assert.True(resposta.Disponivel);
        Assert.True(resposta.Desatualizado);
        Assert.Equal(31.2, resposta.Atual!.TemperaturaC);

        // Cache velho demais nao serve nem de fallback.
        relogio.Agora = Tarde.AddHours(7);
        resposta = await servico.ObterAsync(-22.91, -43.22,
            CancellationToken.None);
        Assert.False(resposta.Disponivel);
    }

    [Fact]
    public async Task DesligadoNaoChamaFonte()
    {
        var manipulador = new Manipulador(_ => Ok(JsonOpenMeteo()));
        var servico = Servico(manipulador, new Relogio(Tarde),
            habilitado: false);

        var resposta = await servico.ObterAsync(
            -22.91, -43.22, CancellationToken.None);

        Assert.False(resposta.Disponivel);
        Assert.Equal(0, manipulador.Chamadas);
    }

    [Fact]
    public async Task ControllerValidaCoordenadaEArea()
    {
        var manipulador = new Manipulador(_ => Ok(JsonOpenMeteo()));
        var controller = new ClimaController(
            Servico(manipulador, new Relogio(Tarde)))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext()
            }
        };

        var semCoordenada = await controller.Obter(
            null, -43.22, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(semCoordenada.Result);

        // Sao Paulo capital esta fora da area atendida.
        var fora = await controller.Obter(
            -23.55, -46.63, CancellationToken.None);
        Assert.IsType<BadRequestObjectResult>(fora.Result);
        Assert.Equal(0, manipulador.Chamadas);

        var ok = await controller.Obter(
            -22.91, -43.22, CancellationToken.None);
        Assert.IsType<OkObjectResult>(ok.Result);
    }

    [Fact]
    public void LimiteProprioSoNaLeituraDoClima()
    {
        var leitura = new DefaultHttpContext();
        leitura.Request.Method = "GET";
        leitura.Request.Path = "/clima";
        Assert.True(LimiteRequisicoes.EhLeituraClima(leitura.Request));

        var escrita = new DefaultHttpContext();
        escrita.Request.Method = "POST";
        escrita.Request.Path = "/clima";
        Assert.False(LimiteRequisicoes.EhLeituraClima(escrita.Request));

        var outra = new DefaultHttpContext();
        outra.Request.Method = "GET";
        outra.Request.Path = "/clima/extra";
        Assert.False(LimiteRequisicoes.EhLeituraClima(outra.Request));
    }

    [Fact]
    public void DescricaoTraduzCodigosWmo()
    {
        Assert.Equal("Céu limpo", ClimaService.Descricao(0));
        Assert.Equal("Chuva forte", ClimaService.Descricao(65));
        Assert.Equal("Tempestade", ClimaService.Descricao(95));
        Assert.Equal("Tempo variável", ClimaService.Descricao(1234));
    }
}
