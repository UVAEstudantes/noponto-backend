using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using NoPonto.API.Controllers;
using NoPonto.API.Middlewares;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;
using Npgsql;
using Xunit;

namespace NoPonto.Tests;

// Leitura dos trechos de um sentido para o mapa do painel
// (GET /admin/eta-shadow/trechos): validacao, derivacao de media, desvio,
// distancia e velocidade, ordem das celulas e estado da captura. A
// consulta em si e leitura pura sobre EtaTrechosAgregados; aqui o banco
// nao e tocado, a validacao recusa antes.
public sealed class AdminEtaShadowTrechosTests
{
    private static AdminEtaShadowController Controller(EtaShadowOptions? opcoes = null) =>
        new(new EtaShadowService(opcoes ?? new EtaShadowOptions()),
            new EtaShadowRepository(NpgsqlDataSource.Create(
                "Host=127.0.0.1;Port=1;Database=testes;Username=testes;Timeout=1;Pooling=false")));

    private static TrechoAgregadoLeitura Celula(
        long contagem = 4, double soma = 400, double somaQuadrados = 40800,
        int? ordemOrigem = 12, int? ordemDestino = 13,
        double? distanciaOrigem = 1000, double? distanciaDestino = 1380,
        double? posicaoOrigem = 0.25, double? posicaoDestino = 0.345,
        double? comprimento = 4000,
        string tipoDia = "util", string faixa = "pico_manha") => new(
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        ordemOrigem, ordemDestino, distanciaOrigem, distanciaDestino,
        posicaoOrigem, posicaoDestino, comprimento,
        tipoDia, faixa, contagem, soma, somaQuadrados);

    [Theory]
    [InlineData(null, "linha")]
    [InlineData("  ", "linha")]
    [InlineData("linha-muito-longa-para-ser-codigo", "linha")]
    public async Task LinhaInvalidaRecusaComMensagemClara(string? linha, string parametro)
    {
        var resultado = await Controller().Trechos(
            linha, Guid.NewGuid().ToString(), Guid.NewGuid().ToString(), default);
        var bad = Assert.IsType<BadRequestObjectResult>(resultado.Result);
        Assert.Contains(parametro, JsonSerializer.Serialize(bad.Value));
    }

    [Fact]
    public async Task GuidAusenteRecusaComMensagemClara()
    {
        var semSentido = await Controller().Trechos(
            "838", null, Guid.NewGuid().ToString(), default);
        Assert.Contains("sentidoId", JsonSerializer.Serialize(
            Assert.IsType<BadRequestObjectResult>(semSentido.Result).Value));
        var semVersao = await Controller().Trechos(
            "838", Guid.NewGuid().ToString(), null, default);
        Assert.Contains("padraoVersaoId", JsonSerializer.Serialize(
            Assert.IsType<BadRequestObjectResult>(semVersao.Result).Value));
    }

    [Theory]
    [InlineData("nao-e-guid", null, "sentidoId")]
    [InlineData("00000000-0000-0000-0000-000000000000", null, "sentidoId")]
    [InlineData(null, "nao-e-guid", "padraoVersaoId")]
    [InlineData(null, "00000000-0000-0000-0000-000000000000", "padraoVersaoId")]
    public async Task GuidInvalidoRecusaComMensagemClara(
        string? sentidoId, string? padraoVersaoId, string parametro)
    {
        var resultado = await Controller().Trechos(
            "838", sentidoId ?? Guid.NewGuid().ToString(),
            padraoVersaoId ?? Guid.NewGuid().ToString(), default);
        var bad = Assert.IsType<BadRequestObjectResult>(resultado.Result);
        Assert.Contains(parametro, JsonSerializer.Serialize(bad.Value));
    }

    [Fact]
    public void RotaExigeChaveAdminComoAsVizinhas() =>
        Assert.True(RotasAdministrativas.ExigeChaveAdmin(
            "GET", "/admin/eta-shadow/trechos"));

    [Fact]
    public void MediaDesvioDistanciaEVelocidadeDerivamDoAgregado()
    {
        // Observacoes 80, 100, 100 e 120 s: media 100, desvio 14,14.
        var trecho = TrechoMapaDto.De(Celula());
        Assert.Equal(4, trecho.Contagem);
        Assert.Equal(100, trecho.TempoMedioSegundos);
        Assert.Equal(14.14, trecho.DesvioPadraoSegundos);
        Assert.Equal(380, trecho.DistanciaMetros);
        Assert.Equal(13.68, trecho.VelocidadeMediaKmh);
        Assert.Equal(12, trecho.OrdemOrigem);
        Assert.Equal(13, trecho.OrdemDestino);
    }

    [Fact]
    public void SemEstruturaDistanciaEVelocidadeVemNulasNuncaZero()
    {
        var trecho = TrechoMapaDto.De(Celula(
            ordemOrigem: null, ordemDestino: null,
            distanciaOrigem: null, distanciaDestino: null,
            posicaoOrigem: null, posicaoDestino: null, comprimento: null));
        Assert.Null(trecho.OrdemOrigem);
        Assert.Null(trecho.DistanciaMetros);
        Assert.Null(trecho.VelocidadeMediaKmh);
        Assert.Equal(100, trecho.TempoMedioSegundos);
    }

    [Fact]
    public void DistanciaUsaPosicaoNoTracadoQuandoAcumuladaNaoAnda()
    {
        var trecho = TrechoMapaDto.De(Celula(
            distanciaOrigem: 1000, distanciaDestino: 1000,
            posicaoOrigem: 0.25, posicaoDestino: 0.35, comprimento: 4000));
        Assert.Equal(400, trecho.DistanciaMetros);
    }

    [Fact]
    public void VoltaDeCircularSemDistanciaDerivavelVemNula()
    {
        var trecho = TrechoMapaDto.De(Celula(
            distanciaOrigem: 3900, distanciaDestino: 100,
            posicaoOrigem: 0.975, posicaoDestino: 0.025, comprimento: 4000));
        Assert.Null(trecho.DistanciaMetros);
        Assert.Null(trecho.VelocidadeMediaKmh);
    }

    [Fact]
    public void OrdemSegueItinerarioTipoDeDiaEFaixaComSemOrdemNoFim()
    {
        var trechos = new[]
        {
            TrechoMapaDto.De(Celula(ordemOrigem: null, ordemDestino: null)),
            TrechoMapaDto.De(Celula(faixa: "noite")),
            TrechoMapaDto.De(Celula(tipoDia: "domingo", faixa: "madrugada")),
            TrechoMapaDto.De(Celula()),
            TrechoMapaDto.De(Celula(ordemOrigem: 3, ordemDestino: 4, faixa: "noite")),
            TrechoMapaDto.De(Celula(tipoDia: "sabado", faixa: "madrugada")),
        };
        var ordenados = AdminEtaShadowController.OrdenarTrechos(trechos);
        Assert.Equal(
            [(3, "util", "noite"), (12, "util", "pico_manha"), (12, "util", "noite"),
             (12, "sabado", "madrugada"), (12, "domingo", "madrugada")],
            ordenados.Take(5)
                .Select(t => (t.OrdemOrigem!.Value, t.TipoDia, t.Faixa)).ToArray());
        Assert.Null(ordenados[^1].OrdemOrigem);
    }

    [Fact]
    public void EstadoNomeiaFlagDeTrechosDesligada()
    {
        var opcoes = new EtaShadowOptions { Enabled = true, CapturaTrechos = false };
        var (ativo, habilitado, motivo) = AdminEtaShadowController.EstadoCapturaTrechos(
            opcoes, new EtaShadowService(opcoes).Estado());
        Assert.False(ativo);
        Assert.False(habilitado);
        Assert.Equal("captura_trechos_desligada", motivo);
    }

    [Fact]
    public void EstadoNomeiaShadowDesligadoComFlagLigada()
    {
        var opcoes = new EtaShadowOptions { Enabled = false, CapturaTrechos = true };
        var (ativo, habilitado, motivo) = AdminEtaShadowController.EstadoCapturaTrechos(
            opcoes, new EtaShadowService(opcoes).Estado());
        Assert.False(ativo);
        Assert.True(habilitado);
        Assert.Equal("desligado", motivo);
    }

    [Fact]
    public void EstadoAtivoSemMotivoComTudoLigado()
    {
        var opcoes = new EtaShadowOptions { Enabled = true, CapturaTrechos = true };
        var (ativo, habilitado, motivo) = AdminEtaShadowController.EstadoCapturaTrechos(
            opcoes, new EtaShadowService(opcoes).Estado());
        Assert.True(ativo);
        Assert.True(habilitado);
        Assert.Null(motivo);
    }

    [Fact]
    public void JsonSegueOContratoQueOAdmConsome()
    {
        var resposta = new EtaShadowTrechosMapaDto(
            DateTimeOffset.Parse("2026-12-21T23:00:00Z"), true, true, null,
            "838", Guid.NewGuid(), Guid.NewGuid(), 1, false,
            [TrechoMapaDto.De(Celula())]);
        var json = JsonSerializer.Serialize(resposta,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        foreach (var campo in new[]
                 {
                     "\"geradoEm\"", "\"ativo\"", "\"habilitado\"", "\"motivoInativo\"",
                     "\"linha\"", "\"sentidoId\"", "\"padraoVersaoId\"", "\"trechos\"",
                     "\"ocorrenciaOrigemId\"", "\"ocorrenciaDestinoId\"",
                     "\"ordemOrigem\"", "\"ordemDestino\"", "\"tipoDia\"", "\"faixa\"",
                     "\"contagem\"", "\"tempoMedioSegundos\"",
                     "\"desvioPadraoSegundos\"", "\"distanciaMetros\"",
                     "\"velocidadeMediaKmh\""
                 })
            Assert.Contains(campo, json);
    }
}
