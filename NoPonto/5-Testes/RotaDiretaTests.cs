using System.Text.Json;
using NoPonto.Application.DTOs.Rotas;
using NoPonto.Application.Rotas;
using Xunit;

namespace NoPonto.Tests;

public sealed class RotaDiretaTests
{
    private static readonly Guid Padrao = Guid.NewGuid();
    private static readonly Guid Linha = Guid.NewGuid();
    private static readonly Guid Modal = Guid.NewGuid();
    private static readonly Guid Sentido = Guid.NewGuid();
    private static readonly Guid ParadaA = Guid.NewGuid();
    private static readonly Guid ParadaB = Guid.NewGuid();

    private static RotaDiretaService.ParadaProxima Parada(
        Guid id, string nome, double lat, double lng, double distancia) =>
        new() { ParadaId = id, Nome = nome, Latitude = lat, Longitude = lng, DistanciaMetros = distancia };

    private static RotaDiretaService.OcorrenciaCandidata Ocorrencia(
        Guid paradaId, int ordem, double posicao, double acumulada,
        Guid? padrao = null, Guid? linha = null, string codigo = "884") =>
        new(padrao ?? Padrao, linha ?? Linha, Modal, codigo, "Linha " + codigo,
            "Sentido Centro", Sentido, paradaId, ordem, posicao, acumulada);

    [Fact]
    public void CombinarRespeitaOrdemDoSentidoEIgnoraDesembarqueAntesDoEmbarque()
    {
        var origem = new[] { Parada(ParadaA, "A", -22.90, -43.20, 100) };
        var destino = new[] { Parada(ParadaB, "B", -22.91, -43.21, 200) };
        // B vem antes de A na ordem: nao ha viagem direta neste sentido.
        var invertida = new[]
        {
            Ocorrencia(ParadaB, 1, 0.1, 0),
            Ocorrencia(ParadaA, 2, 0.9, 3000)
        };
        Assert.Empty(RotaDiretaService.Combinar(origem, destino, invertida));

        var direta = new[]
        {
            Ocorrencia(ParadaA, 1, 0.1, 0),
            Ocorrencia(ParadaB, 5, 0.9, 3000)
        };
        var candidata = Assert.Single(RotaDiretaService.Combinar(origem, destino, direta));
        Assert.Equal(3000, candidata.DistanciaViagemMetros);
        // Caminhada 100m e 200m com fator 1,25 a 80 m/min, espera
        // assumida 7,5 e viagem 3000m a 300 m/min.
        Assert.Equal(1.5625 + 3.125 + 7.5 + 10, candidata.TempoTotalMinutos, 6);
    }

    [Fact]
    public void CombinarDevolveMelhorPorLinhaESentidoOrdenadaPorTempo()
    {
        var origem = new[] { Parada(ParadaA, "A", -22.90, -43.20, 0) };
        var destino = new[] { Parada(ParadaB, "B", -22.91, -43.21, 0) };
        var outraLinha = Guid.NewGuid();
        var padraoVariante = Guid.NewGuid();
        var padraoOutra = Guid.NewGuid();
        var ocorrencias = new[]
        {
            Ocorrencia(ParadaA, 1, 0, 0),
            Ocorrencia(ParadaB, 2, 1, 6000),
            // Variante do mesmo padrao logico (outra versao) mais curta:
            // nao duplica a linha na resposta.
            Ocorrencia(ParadaA, 1, 0, 0, padrao: padraoVariante),
            Ocorrencia(ParadaB, 2, 1, 3000, padrao: padraoVariante),
            Ocorrencia(ParadaA, 1, 0, 0, padrao: padraoOutra, linha: outraLinha, codigo: "838"),
            Ocorrencia(ParadaB, 2, 1, 9000, padrao: padraoOutra, linha: outraLinha, codigo: "838")
        };
        var rotas = RotaDiretaService.Combinar(origem, destino, ocorrencias);
        Assert.Equal(2, rotas.Count);
        Assert.Equal("884", rotas[0].Embarque.LinhaCodigo);
        Assert.Equal(3000, rotas[0].DistanciaViagemMetros);
        Assert.Equal("838", rotas[1].Embarque.LinhaCodigo);
    }

    [Fact]
    public void DistanciaViagemSuspeitaCaiParaLinhaRetaComFolga()
    {
        var a = Parada(ParadaA, "A", -22.90, -43.20, 0);
        var b = Parada(ParadaB, "B", -22.91, -43.21, 0);
        var reta = RotaDiretaService.DistanciaMetros(a.Latitude, a.Longitude, b.Latitude, b.Longitude);
        var distancia = RotaDiretaService.DistanciaViagem(
            Ocorrencia(ParadaA, 1, 0, 1000), Ocorrencia(ParadaB, 2, 1, 1000), a, b);
        Assert.Equal(reta * 1.2, distancia, 6);
    }

    [Fact]
    public void RecortarGeometriaEntreFracoesDoPadrao()
    {
        var coordenadas = new (double, double)[]
            { (-22.90, -43.20), (-22.90, -43.21), (-22.90, -43.22) };
        var recorte = RotaDiretaService.RecortarGeometria(coordenadas, 0.25, 0.75);
        Assert.NotNull(recorte);
        Assert.Equal(3, recorte!.Length);
        Assert.Equal(-43.205, recorte[0][1], 3);
        Assert.Equal(-43.21, recorte[1][1], 6);
        Assert.Equal(-43.215, recorte[2][1], 3);
        Assert.Null(RotaDiretaService.RecortarGeometria(coordenadas, 0.8, 0.2));
        Assert.Null(RotaDiretaService.RecortarGeometria(coordenadas, -0.1, 0.5));
        Assert.Null(RotaDiretaService.RecortarGeometria([coordenadas[0]], 0, 1));
    }

    [Fact]
    public void MontarRotaSegueContratoComEtapasRotuladas()
    {
        var origem = new[] { Parada(ParadaA, "Parada A", -22.90, -43.20, 160) };
        var destino = new[] { Parada(ParadaB, "Parada B", -22.91, -43.21, 80) };
        var candidata = Assert.Single(RotaDiretaService.Combinar(origem, destino,
            [Ocorrencia(ParadaA, 3, 0.1, 500), Ocorrencia(ParadaB, 9, 0.9, 3500)]));
        var rota = RotaDiretaService.MontarRota(
            (-22.899, -43.199, "Casa"), (-22.911, -43.211, "Trabalho"),
            candidata, [[-22.90, -43.20], [-22.905, -43.205], [-22.91, -43.21]], 4.70m);

        Assert.Equal("884", rota.LinhaCodigo);
        Assert.Equal("onibus", rota.Modal);
        Assert.Equal(4.70m, rota.Tarifa);
        Assert.Equal(3, rota.Embarque.Ordem);
        Assert.Equal(9, rota.Desembarque.Ordem);
        Assert.Equal(["caminhada", "espera", "viagem", "caminhada"],
            rota.Etapas.Select(x => x.Tipo).ToArray());
        Assert.Contains("estimada", rota.Etapas[0].Descricao);
        Assert.Contains("assumida", rota.Etapas[1].Descricao);
        Assert.Contains("velocidade típica", rota.Etapas[2].Descricao);
        Assert.Equal(7.5, rota.TempoEsperaMinutos);
        Assert.Equal(10, rota.TempoViagemMinutos);
        Assert.Equal(300, rota.DistanciaCaminhadaMetros);
        Assert.True(rota.Geometria.Length >= 5);

        // Nomes de campo do contrato em camelCase, como o adm consome.
        var json = JsonSerializer.Serialize(new RotasDiretaResposta([rota], null),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        foreach (var campo in new[]
        {
            "\"rotas\"", "\"linhaCodigo\"", "\"linhaNome\"", "\"sentidoNome\"",
            "\"modal\"", "\"tempoTotalMinutos\"", "\"tempoCaminhadaMinutos\"",
            "\"tempoEsperaMinutos\"", "\"tempoViagemMinutos\"",
            "\"distanciaCaminhadaMetros\"", "\"tarifa\"", "\"embarque\"",
            "\"desembarque\"", "\"paradaId\"", "\"ordem\"", "\"etapas\"",
            "\"tipo\"", "\"descricao\"", "\"tempoMinutos\"", "\"distanciaMetros\"",
            "\"geometria\"", "\"motivoSemRota\":null"
        })
            Assert.Contains(campo, json);
    }

    [Fact]
    public async Task PedidoInvalidoEhRecusadoAntesDeConsultarBanco()
    {
        var service = new RotaDiretaService(null!);
        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CalcularAsync(null, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CalcularAsync(
            new RotaDiretaRequest
            {
                Origem = new() { Latitude = -22.9, Longitude = -43.2 },
                Destino = new() { Latitude = 91, Longitude = -43.2 }
            }, default));
        await Assert.ThrowsAsync<ArgumentException>(() => service.CalcularAsync(
            new RotaDiretaRequest
            {
                Origem = new() { Latitude = -22.9, Longitude = -43.2 },
                Destino = new() { Latitude = -22.91, Longitude = -43.21 },
                RaioCaminhadaMetros = 5000
            }, default));
    }
}

public sealed class BuscaLugaresTests
{
    private static LugarBuscaResposta Lugar(
        string nome, string tipo, string fonte, double lat = -22.90, double lng = -43.20) =>
        new(nome, null, tipo, fonte, lat, lng);

    [Fact]
    public void CombinarPriorizaBaseEDeduplicaMesmoLugarDoOsm()
    {
        var resultado = BuscaLugaresService.Combinar("copacabana",
            [Lugar("Copacabana Palace", "poi", "base")],
            [Lugar("Av. Atlântica - Copacabana", "parada", "base", -22.97, -43.18)],
            [Lugar("Copacabana Palace", "lugar", "osm"),
             Lugar("Rua Copacabana", "rua", "osm", -22.80, -43.30)]);
        Assert.Equal(3, resultado.Count);
        Assert.Equal("base", resultado[0].Fonte);
        Assert.Equal("Rua Copacabana", resultado[^1].Nome);
    }

    [Fact]
    public void NormalizarRemoveAcentoECaixa()
    {
        Assert.Equal("sao cristovao", BuscaLugaresService.Normalizar(" São Cristóvão "));
    }
}
