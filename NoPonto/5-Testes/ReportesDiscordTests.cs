using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NoPonto.Application.Reportes;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

public sealed class ReportesDiscordTests
{
    private static Reporte ReporteExemplo(string tipo = "problema") => new()
    {
        Id = Guid.NewGuid(),
        Tipo = tipo,
        Titulo = "Onibus nao passou",
        Texto = "Esperei 40 minutos na parada.",
        VersaoApp = "1.6.0-beta",
        Plataforma = "android",
        Contexto = "mapa",
        ModeloAparelho = "Redmi Note 10 Pro",
        VersaoSistema = "Android 13",
        BateriaPercentual = 23,
        BateriaCarregando = false,
        ModoEconomiaBateria = true,
        TipoRede = "dados",
        UltimaFuncionalidade = "mapa",
        FluxoLogs = "abriu mapa; tocou parada",
        PermissaoNotificacao = "concedida",
        Tema = "escuro",
        EscalaFonte = 1.15,
        TamanhoTela = "1080x2400",
        Estado = "novo",
        CriadoEm = new DateTimeOffset(2026, 12, 15, 23, 0, 0, TimeSpan.Zero),
    };

    private sealed class HandlerCaptura(HttpStatusCode status = HttpStatusCode.NoContent)
        : HttpMessageHandler
    {
        public Uri? Url;
        public string? Corpo;

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken ct)
        {
            Url = request.RequestUri;
            Corpo = request.Content is null
                ? null
                : await request.Content.ReadAsStringAsync(ct);
            return new HttpResponseMessage(status);
        }
    }

    private sealed class Fabrica(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private static NotificadorReportesDiscord Criar(
        HttpMessageHandler handler, string? url) =>
        new(new Fabrica(handler),
            Options.Create(new ReportesOptions { DiscordWebhookUrl = url }));

    [Theory]
    [InlineData("problema", "Novo problema", 0xEF4444)]
    [InlineData("sugestao", "Nova sugestão", 0xFFC107)]
    [InlineData("outro", "Novo reporte", 0x8E8E93)]
    public void PayloadTemTituloECorPorTipo(string tipo, string titulo, int cor)
    {
        var reporte = ReporteExemplo(tipo);
        using var doc = JsonDocument.Parse(
            JsonSerializer.Serialize(NotificadorReportesDiscord.MontarPayload(reporte)));
        var raiz = doc.RootElement;
        Assert.Equal("NoPonto Reportes", raiz.GetProperty("username").GetString());
        Assert.Empty(raiz.GetProperty("allowed_mentions").GetProperty("parse").EnumerateArray());
        var embed = raiz.GetProperty("embeds")[0];
        Assert.Equal(titulo, embed.GetProperty("author").GetProperty("name").GetString());
        Assert.Equal("Onibus nao passou", embed.GetProperty("title").GetString());
        Assert.Equal("Esperei 40 minutos na parada.",
            embed.GetProperty("description").GetString());
        Assert.Equal(cor, embed.GetProperty("color").GetInt32());
        Assert.Contains(reporte.Id.ToString()[..8],
            embed.GetProperty("footer").GetProperty("text").GetString());
        var campos = embed.GetProperty("fields").EnumerateArray()
            .ToDictionary(c => c.GetProperty("name").GetString()!,
                c => c.GetProperty("value").GetString());
        Assert.Equal("1.6.0-beta", campos["Versão do app"]);
        Assert.Equal("Redmi Note 10 Pro", campos["Aparelho"]);
        Assert.Equal("Android 13", campos["Sistema"]);
        Assert.Equal("Dados móveis", campos["Rede"]);
        // Contexto e ultima tela entram para triar pelo celular; o
        // diagnostico completo continua so no admin.
        Assert.Equal("mapa", campos["Contexto"]);
        Assert.Equal("mapa", campos["Última tela"]);
        Assert.Equal(6, campos.Count);
        Assert.DoesNotContain("Bateria", campos.Keys);
        Assert.DoesNotContain("Plataforma", campos.Keys);
    }

    [Fact]
    public void PayloadTruncaDescricaoLonga()
    {
        var reporte = ReporteExemplo();
        reporte.Texto = new string('a', 5000);
        using var doc = JsonDocument.Parse(
            JsonSerializer.Serialize(NotificadorReportesDiscord.MontarPayload(reporte)));
        var descricao = doc.RootElement.GetProperty("embeds")[0]
            .GetProperty("description").GetString()!;
        Assert.True(descricao.Length <= 4096);
        Assert.EndsWith("…", descricao);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("nao-e-url")]
    [InlineData("http://discord.com/api/webhooks/1/segredo")]
    public async Task SemUrlValidaNaoEnviaNemLanca(string? url)
    {
        var handler = new HandlerCaptura();
        await Criar(handler, url).NotificarNovoAsync(ReporteExemplo());
        Assert.Null(handler.Url);
    }

    [Fact]
    public async Task ComUrlEnviaPostParaOWebhook()
    {
        var handler = new HandlerCaptura();
        var url = "https://discord.com/api/webhooks/123/segredo-de-teste";
        await Criar(handler, url).NotificarNovoAsync(ReporteExemplo("sugestao"));
        Assert.Equal(url, handler.Url?.ToString());
        Assert.Contains("Nova sugest", handler.Corpo);
    }

    [Fact]
    public async Task FalhaDoDiscordNaoLanca()
    {
        var handler = new HandlerCaptura(HttpStatusCode.InternalServerError);
        await Criar(handler, "https://discord.com/api/webhooks/123/segredo-de-teste")
            .NotificarNovoAsync(ReporteExemplo());
        Assert.NotNull(handler.Url);
    }
}
