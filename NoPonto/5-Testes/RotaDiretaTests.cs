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
        Guid? padrao = null, Guid? linha = null, string codigo = "884",
        string modal = "Ônibus") =>
        new(padrao ?? Padrao, linha ?? Linha, Modal, codigo, "Linha " + codigo,
            "Sentido Centro", Sentido, paradaId, ordem, posicao, acumulada,
            modal);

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
        // O ponto do meio e colinear e sai na simplificacao de 12 m;
        // restam as pontas interpoladas do recorte.
        Assert.Equal(2, recorte!.Length);
        Assert.Equal(-43.205, recorte[0][1], 3);
        Assert.Equal(-43.215, recorte[1][1], 3);
        Assert.Null(RotaDiretaService.RecortarGeometria(coordenadas, 0.8, 0.2));
        Assert.Null(RotaDiretaService.RecortarGeometria(coordenadas, -0.1, 0.5));
        Assert.Null(RotaDiretaService.RecortarGeometria([coordenadas[0]], 0, 1));
    }

    [Fact]
    public void RecortarAntesEmbarqueTerminaNoEmbarqueERespeitaTeto()
    {
        // Reta de ~30,7 km: embarque na metade fica a ~15,4 km do
        // inicio, entao o teto de 12 km corta o comeco do trecho.
        var coordenadas = Enumerable.Range(0, 31)
            .Select(i => (-22.90, -43.20 - 0.01 * i)).ToArray();
        var antes = RotaDiretaService.RecortarAntesEmbarque(
            coordenadas, 0.5);
        Assert.True(antes.Length >= 2);
        // Termina no embarque e comeca 12 km antes dele, nao no
        // inicio do padrao.
        Assert.Equal(-43.35, antes[^1][1], 3);
        Assert.InRange(antes[0][1], -43.24, -43.23);
        var comprimento = RotaDiretaService.DistanciaMetros(
            antes[0][0], antes[0][1], antes[^1][0], antes[^1][1]);
        Assert.InRange(comprimento, 11900, 12050);
        // O fim do antes e o comeco da geometria da viagem.
        var viagem = RotaDiretaService.RecortarGeometria(
            coordenadas, 0.5, 0.75);
        Assert.NotNull(viagem);
        Assert.Equal(antes[^1][1], viagem![0][1], 6);
        // Teto menor encurta o trecho na mesma medida.
        var curto = RotaDiretaService.RecortarAntesEmbarque(
            coordenadas, 0.5, 2000);
        Assert.InRange(RotaDiretaService.DistanciaMetros(
            curto[0][0], curto[0][1], curto[^1][0], curto[^1][1]),
            1950, 2050);
        // Embarque no inicio do padrao: nao ha veiculo vindo de
        // antes, o trecho e vazio. Fracao invalida idem.
        Assert.Empty(RotaDiretaService.RecortarAntesEmbarque(
            coordenadas, 0));
        Assert.Empty(RotaDiretaService.RecortarAntesEmbarque(
            coordenadas, 0.001));
        Assert.Empty(RotaDiretaService.RecortarAntesEmbarque(
            coordenadas, 1.5));
        Assert.Empty(RotaDiretaService.RecortarAntesEmbarque(
            [coordenadas[0]], 0.5));
    }

    [Fact]
    public void AntesPorParadasUsaAnterioresDentroDoTeto()
    {
        // Sem geometria do padrao, o antes sai das paradas
        // anteriores dentro dos 12 km, terminando no embarque.
        var ocorrencias = new[]
        {
            (1, 0.0, -22.901, -43.201), (2, 5000.0, -22.902, -43.202),
            (3, 10000.0, -22.903, -43.203), (4, 16000.0, -22.904, -43.204),
            (5, 22000.0, -22.905, -43.205), (6, 28000.0, -22.906, -43.206)
        };
        var antes = RotaDiretaService.AntesPorParadas(ocorrencias, 5);
        Assert.Equal(3, antes.Length);
        Assert.Equal(-22.903, antes[0][0], 6);
        Assert.Equal(-22.905, antes[^1][0], 6);
        // Embarque na primeira parada e embarque fora da lista:
        // vazio, sem inventar trecho.
        Assert.Empty(RotaDiretaService.AntesPorParadas(ocorrencias, 1));
        Assert.Empty(RotaDiretaService.AntesPorParadas(ocorrencias, 9));
        // Muitas paradas anteriores: teto de 40, as ultimas.
        var muitas = Enumerable.Range(1, 51)
            .Select(ordem => (ordem, (ordem - 1) * 100.0,
                -22.90 - ordem * 0.001, -43.20)).ToArray();
        var limitado = RotaDiretaService.AntesPorParadas(muitas, 51);
        Assert.Equal(41, limitado.Length);
        Assert.Equal(-22.911, limitado[0][0], 6);
        Assert.Equal(-22.951, limitado[^1][0], 6);
    }

    [Fact]
    public void PernaEAlternativaLevamGeometriaAntesEmbarque()
    {
        var perna = new RotaDiretaService.PernaCandidata(
            Ocorrencia(ParadaA, 4, 0.4, 8000),
            Ocorrencia(ParadaB, 9, 0.9, 14000),
            Parada(ParadaA, "A", -22.90, -43.20, 100),
            Parada(ParadaB, "B", -22.91, -43.21, 100), 6000);
        double[][] antes = [[-22.85, -43.15], [-22.90, -43.20]];
        double[][] antesAlternativa = [[-22.86, -43.16], [-22.90, -43.20]];
        var alternativa = RotaDiretaService.MontarAlternativa(
            perna, null, 4.70m, [], antesAlternativa);
        var rota = RotaDiretaService.MontarRotaPernas(
            (-22.899, -43.199, "Casa"), (-22.911, -43.211, "Trabalho"),
            [perna], [], 40,
            [[[-22.90, -43.20], [-22.91, -43.21]]],
            [4.70m], [[]], null, [[alternativa]], [antes]);

        Assert.Equal(antes, rota.Pernas[0].GeometriaAntesEmbarque);
        Assert.Equal(antesAlternativa,
            rota.Pernas[0].Alternativas[0].GeometriaAntesEmbarque);
        // O antes nao entra na geometria nem nas etapas da rota:
        // e so referencia de onde o veiculo vem.
        Assert.All(rota.Geometria, ponto =>
            Assert.NotEqual(-22.85, ponto[0]));
        Assert.All(rota.Etapas.SelectMany(x => x.Geometria), ponto =>
            Assert.NotEqual(-22.85, ponto[0]));
        var json = JsonSerializer.Serialize(
            new RotasDiretaResposta([rota], null),
            new JsonSerializerOptions
                { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.Contains("\"geometriaAntesEmbarque\"", json);
        // Sem trecho calculado, perna e alternativa vao vazias em
        // vez de nulas.
        var semAntes = RotaDiretaService.MontarAlternativa(
            perna, null, 4.70m, []);
        Assert.Empty(semAntes.GeometriaAntesEmbarque);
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
        Assert.Equal("direta", rota.Tipo);
        Assert.Single(rota.Pernas);
        Assert.Equal("884", rota.Pernas[0].LinhaCodigo);
        Assert.Null(rota.Troca);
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
            "\"geometria\"", "\"motivoSemRota\":null", "\"tipo\":\"direta\"",
            "\"pernas\"", "\"troca\":null", "\"distanciaViagemMetros\""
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
    private static (Dictionary<Guid, (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)> Embarques,
        Dictionary<Guid, (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)> Desembarques,
        Guid PadraoA, Guid PadraoB, Guid LinhaB, Guid ParadaTroca, Guid ParadaDestino)
        CenarioBaldeacao()
    {
        var padraoB = Guid.NewGuid();
        var linhaB = Guid.NewGuid();
        var paradaTroca = Guid.NewGuid();
        var paradaDestino = Guid.NewGuid();
        var embarques = new Dictionary<Guid,
            (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)>
        {
            [Padrao] = (Ocorrencia(ParadaA, 1, 0, 0),
                Parada(ParadaA, "Origem", -22.90, -43.20, 100))
        };
        var desembarques = new Dictionary<Guid,
            (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)>
        {
            [padraoB] = (Ocorrencia(paradaDestino, 8, 0.9, 4000,
                    padrao: padraoB, linha: linhaB, codigo: "838"),
                Parada(paradaDestino, "Destino", -22.92, -43.22, 100))
        };
        return (embarques, desembarques, Padrao, padraoB, linhaB,
            paradaTroca, paradaDestino);
    }

    [Fact]
    public void BaldeacaoNaMesmaParadaSomaEsperasEPenalidade()
    {
        var (embarques, desembarques, padraoA, padraoB, linhaB, paradaTroca, _) =
            CenarioBaldeacao();
        var ocorrenciasA = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(paradaTroca, 5, 0.5, 3000), "Troca", -22.91, -43.21)
        };
        var ocorrenciasB = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(paradaTroca, 2, 0.2, 1000,
                    padrao: padraoB, linha: linhaB, codigo: "838"),
                "Troca", -22.91, -43.21)
        };
        var candidata = Assert.Single(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"),
            embarques, desembarques, ocorrenciasA, ocorrenciasB));
        Assert.Equal(0, candidata.DistanciaTrocaMetros);
        // Caminhadas de 100 m nas pontas, duas esperas assumidas,
        // penalidade de troca e duas viagens de 3000 m.
        Assert.Equal(1.5625 + 7.5 + 10 + 5 + 7.5 + 10 + 1.5625,
            candidata.TempoTotalMinutos, 6);

        var rota = RotaDiretaService.MontarRotaBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"), candidata,
            [[-22.90, -43.20], [-22.91, -43.21]],
            [[-22.91, -43.21], [-22.92, -43.22]],
            4.70m, 4.70m,
            [new(ParadaA, "Origem", -22.90, -43.20, 1),
             new(paradaTroca, "Troca", -22.91, -43.21, 5)],
            [new(paradaTroca, "Troca", -22.91, -43.21, 2),
             new(Guid.NewGuid(), "Destino", -22.92, -43.22, 8)]);
        Assert.Equal("baldeacao", rota.Tipo);
        Assert.Equal("884 + 838", rota.LinhaCodigo);
        Assert.Equal(2, rota.Pernas.Count);
        Assert.Equal("884", rota.Pernas[0].LinhaCodigo);
        Assert.Equal("838", rota.Pernas[1].LinhaCodigo);
        Assert.NotNull(rota.Troca);
        Assert.True(rota.Troca!.MesmaParada);
        Assert.Equal(5, rota.Troca.PenalidadeMinutos);
        Assert.Equal(15, rota.TempoEsperaMinutos);
        Assert.Equal(9.40m, rota.Tarifa);
        Assert.Equal(
            ["caminhada", "espera", "viagem", "baldeacao", "espera", "viagem", "caminhada"],
            rota.Etapas.Select(x => x.Tipo).ToArray());
        Assert.Contains("mesma parada", rota.Etapas[3].Descricao);
        // Bolinha da troca nao duplica na lista geral.
        Assert.Equal(3, rota.Paradas.Count);
        Assert.Equal(2, rota.Pernas[0].Paradas.Count);
        Assert.Equal(2, rota.Pernas[1].Paradas.Count);

        var json = JsonSerializer.Serialize(new RotasDiretaResposta([rota], null),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        foreach (var campo in new[]
        {
            "\"tipo\":\"baldeacao\"", "\"pernas\"", "\"troca\"",
            "\"mesmaParada\":true", "\"paradaDesembarque\"",
            "\"paradaEmbarque\"", "\"penalidadeMinutos\"",
            "\"tempoCaminhadaMinutos\""
        })
            Assert.Contains(campo, json);
    }

    [Fact]
    public void BaldeacaoComCaminhadaCurtaEntreParadasProximas()
    {
        var (embarques, desembarques, _, padraoB, linhaB, paradaTroca, _) =
            CenarioBaldeacao();
        var paradaVizinha = Guid.NewGuid();
        var ocorrenciasA = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(paradaTroca, 5, 0.5, 3000), "Troca A", -22.91, -43.21)
        };
        var ocorrenciasB = new[]
        {
            // Cerca de 75 m da parada de desembarque da primeira perna.
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(paradaVizinha, 2, 0.2, 1000,
                    padrao: padraoB, linha: linhaB, codigo: "838"),
                "Troca B", -22.9105, -43.2105)
        };
        var candidata = Assert.Single(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"),
            embarques, desembarques, ocorrenciasA, ocorrenciasB));
        Assert.InRange(candidata.DistanciaTrocaMetros, 50, 100);
        var rota = RotaDiretaService.MontarRotaBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"), candidata,
            null, null, 4.70m, null);
        Assert.False(rota.Troca!.MesmaParada);
        Assert.True(rota.Troca.DistanciaCaminhadaMetros > 0);
        Assert.Contains("linha reta, sem caminho real", rota.Etapas[3].Descricao);
        // Tarifa de uma perna desconhecida nao vira soma parcial.
        Assert.Null(rota.Tarifa);
    }

    [Fact]
    public void BaldeacaoRecusaMesmaLinhaTrocaLongeEOrdemInvertida()
    {
        var (embarques, desembarques, _, padraoB, linhaB, paradaTroca, _) =
            CenarioBaldeacao();
        RotaDiretaService.OcorrenciaTroca[] LadoA() =>
        [
            new(Ocorrencia(paradaTroca, 5, 0.5, 3000), "Troca", -22.91, -43.21)
        ];
        // Mesma linha dos dois lados: e direta disfarcada.
        var mesmaLinha = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(paradaTroca, 2, 0.2, 1000, padrao: padraoB),
                "Troca", -22.91, -43.21)
        };
        Assert.Empty(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"),
            embarques, desembarques, LadoA(), mesmaLinha));
        // Parada da segunda perna longe demais para trocar a pe.
        var longe = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(Guid.NewGuid(), 2, 0.2, 1000,
                    padrao: padraoB, linha: linhaB, codigo: "838"),
                "Longe", -22.93, -43.23)
        };
        Assert.Empty(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"),
            embarques, desembarques, LadoA(), longe));
        // Troca depois do desembarque na ordem do sentido da segunda.
        var invertida = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(paradaTroca, 9, 0.95, 4500,
                    padrao: padraoB, linha: linhaB, codigo: "838"),
                "Troca", -22.91, -43.21)
        };
        Assert.Empty(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"),
            embarques, desembarques, LadoA(), invertida));
    }

    private static RotaDiretaService.OpcaoRota Opcao(
        string assinatura, double tempo, double caminhada = 1000,
        int trocas = 1, decimal? tarifa = 5m, string codigo = "X") =>
        new(null, null, assinatura, tempo, caminhada, trocas, tarifa, codigo);

    [Fact]
    public void SelecaoDiversaNaoDeixaOnibusOnibusExpulsarOutrosModais()
    {
        var pool = Enumerable.Range(0, 8)
            .Select(i => Opcao("onibus+onibus", 10 + i, codigo: $"OO{i}"))
            .Concat([
                Opcao("onibus+trem", 40, codigo: "OT"),
                Opcao("brt+metro", 45, codigo: "BM"),
                Opcao("trem", 50, trocas: 0, codigo: "T"),
                Opcao("brt+trem", 55, codigo: "BT")
            ]).ToArray();
        var escolhidas = RotaDiretaService.SelecionarDiversas(pool, "tempo", 5);
        Assert.Equal(5, escolhidas.Count);
        // Uma de cada assinatura antes da segunda onibus+onibus,
        // mesmo todas as outras perdendo feio no tempo.
        Assert.Equal(5, escolhidas.Select(x => x.Assinatura).Distinct().Count());
        Assert.Contains(escolhidas, x => x.Assinatura == "onibus+trem");
        Assert.Contains(escolhidas, x => x.Assinatura == "brt+metro");
        Assert.Equal("OO0", escolhidas[0].LinhaCodigo);
        // Com vaga sobrando, a segunda do grupo dominante entra.
        var seis = RotaDiretaService.SelecionarDiversas(pool, "tempo", 6);
        Assert.Equal(2, seis.Count(x => x.Assinatura == "onibus+onibus"));
    }

    [Fact]
    public void OrdenacoesCaminhadaValorETrocasRespeitamOCriterio()
    {
        var pool = new[]
        {
            Opcao("onibus", 10, caminhada: 2000, trocas: 0, tarifa: 9m, codigo: "A"),
            Opcao("trem", 30, caminhada: 500, trocas: 0, tarifa: 4.70m, codigo: "B"),
            Opcao("onibus+trem", 20, caminhada: 1000, trocas: 1, tarifa: null, codigo: "C")
        };
        Assert.Equal(["B", "C", "A"], RotaDiretaService
            .SelecionarDiversas(pool, "caminhada", 10)
            .Select(x => x.LinhaCodigo).ToArray());
        // Tarifa desconhecida por ultimo, nunca como zero.
        Assert.Equal(["B", "A", "C"], RotaDiretaService
            .SelecionarDiversas(pool, "valor", 10)
            .Select(x => x.LinhaCodigo).ToArray());
        // Direta primeiro, desempate pelo tempo.
        Assert.Equal(["A", "B", "C"], RotaDiretaService
            .SelecionarDiversas(pool, "trocas", 10)
            .Select(x => x.LinhaCodigo).ToArray());
        Assert.Equal(["A", "C", "B"], RotaDiretaService
            .SelecionarDiversas(pool, "tempo", 10)
            .Select(x => x.LinhaCodigo).ToArray());
    }

    [Fact]
    public void FiltroModalValeParaDiretaEBaldeacao()
    {
        var origem = new[] { Parada(ParadaA, "A", -22.90, -43.20, 0) };
        var destino = new[] { Parada(ParadaB, "B", -22.91, -43.21, 0) };
        var linhaTrem = Guid.NewGuid();
        var padraoTrem = Guid.NewGuid();
        var ocorrencias = new[]
        {
            Ocorrencia(ParadaA, 1, 0, 0), Ocorrencia(ParadaB, 2, 1, 3000),
            Ocorrencia(ParadaA, 1, 0, 0, padrao: padraoTrem,
                linha: linhaTrem, codigo: "T1", modal: "Trem"),
            Ocorrencia(ParadaB, 2, 1, 3000, padrao: padraoTrem,
                linha: linhaTrem, codigo: "T1", modal: "Trem")
        };
        var soTrem = RotaDiretaService.Combinar(origem, destino, ocorrencias,
            new HashSet<string> { "trem" });
        Assert.Equal("T1", Assert.Single(soTrem).Embarque.LinhaCodigo);
        Assert.Empty(RotaDiretaService.Combinar(origem, destino, ocorrencias,
            new HashSet<string> { "brt" }));

        var (embarques, desembarques, _, padraoB, linhaB, paradaTroca, _) =
            CenarioBaldeacao();
        var ocorrenciasA = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(paradaTroca, 5, 0.5, 3000), "Troca", -22.91, -43.21)
        };
        var ocorrenciasB = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(paradaTroca, 2, 0.2, 1000,
                    padrao: padraoB, linha: linhaB, codigo: "838"),
                "Troca", -22.91, -43.21)
        };
        Assert.Empty(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"),
            embarques, desembarques, ocorrenciasA, ocorrenciasB,
            new HashSet<string> { "trem" }));
        Assert.Single(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.20, "Casa"), (-22.92, -43.22, "Trabalho"),
            embarques, desembarques, ocorrenciasA, ocorrenciasB,
            new HashSet<string> { "onibus" }));
    }

    [Fact]
    public void PadroesDoLadoTemCotaPorModalENaoExpulsaTrem()
    {
        var paradas = new[] { Parada(ParadaA, "A", -22.90, -43.20, 100) };
        var ocorrencias = Enumerable.Range(0, 80)
            .Select(i => Ocorrencia(ParadaA, 1, 0, 0,
                padrao: Guid.NewGuid(), linha: Guid.NewGuid(),
                codigo: $"{i:000}"))
            .Concat(Enumerable.Range(0, 5).Select(i => Ocorrencia(
                ParadaA, 1, 0, 0, padrao: Guid.NewGuid(),
                linha: Guid.NewGuid(), codigo: $"T{i}", modal: "Trem")))
            .ToArray();
        var padroes = RotaDiretaService.PadroesDoLado(paradas, ocorrencias);
        Assert.Equal(RotaDiretaService.LimitePadroesBaldeacao, padroes.Count);
        Assert.Equal(5, padroes.Values.Count(x =>
            RotaDiretaService.ModalChave(x.Ocorrencia.ModalNome) == "trem"));
        var soTrem = RotaDiretaService.PadroesDoLado(paradas, ocorrencias,
            new HashSet<string> { "trem" });
        Assert.Equal(5, soTrem.Count);
    }

    [Fact]
    public void OpcaoDeBaldeacaoMontaAssinaturaCaminhadaETarifa()
    {
        var paradaTroca = Guid.NewGuid();
        var primeira = new RotaDiretaService.PernaCandidata(
            Ocorrencia(ParadaA, 1, 0, 0), Ocorrencia(paradaTroca, 5, 0.5, 3000),
            Parada(ParadaA, "A", -22.90, -43.20, 100),
            Parada(paradaTroca, "Troca", -22.91, -43.21, 0), 3000);
        var segunda = new RotaDiretaService.PernaCandidata(
            Ocorrencia(paradaTroca, 2, 0.2, 1000, modal: "Trem"),
            Ocorrencia(ParadaB, 8, 0.9, 4000, modal: "Trem"),
            Parada(paradaTroca, "Troca", -22.91, -43.21, 0),
            Parada(ParadaB, "B", -22.92, -43.22, 200), 3000);
        var baldeacao = new RotaDiretaService.CandidataBaldeacao(
            primeira, segunda, 80, 40);
        var semTarifa = RotaDiretaService.OpcaoDe(baldeacao, 4.70m, null);
        Assert.Equal("onibus+trem", semTarifa.Assinatura);
        Assert.Equal(1, semTarifa.Trocas);
        Assert.Equal(475, semTarifa.CaminhadaMetros);
        Assert.Null(semTarifa.Tarifa);
        Assert.Equal(9.40m,
            RotaDiretaService.OpcaoDe(baldeacao, 4.70m, 4.70m).Tarifa);
    }

    [Fact]
    public async Task OpcoesInvalidasSaoRecusadasAntesDeConsultarBanco()
    {
        var service = new RotaDiretaService(null!);
        RotaDiretaRequest Pedido() => new()
        {
            Origem = new() { Latitude = -22.9, Longitude = -43.2 },
            Destino = new() { Latitude = -22.91, Longitude = -43.21 }
        };
        var modalRuim = Pedido(); modalRuim.ModaisPermitidos = ["aviao"];
        var modalVazio = Pedido(); modalVazio.ModaisPermitidos = [];
        var ordenacaoRuim = Pedido(); ordenacaoRuim.Ordenacao = "preco";
        var limiteZero = Pedido(); limiteZero.Limite = 0;
        var limiteAlto = Pedido(); limiteAlto.Limite = 13;
        var baldeacoesAltas = Pedido(); baldeacoesAltas.MaximoBaldeacoes = 3;
        var forcadasSemPernas = Pedido();
        forcadasSemPernas.MaximoBaldeacoes = 1;
        forcadasSemPernas.LinhasForcadas = ["brt:10", "brt:22", "metro:1"];
        var forcadaForaDoFiltro = Pedido();
        forcadaForaDoFiltro.ModaisPermitidos = ["onibus"];
        forcadaForaDoFiltro.LinhasForcadas = ["brt:22"];
        var linhaInvalida = Pedido();
        linhaInvalida.LinhasPreferidas = ["aviao:1"];
        var preferidasDemais = Pedido();
        preferidasDemais.LinhasPreferidas =
            ["1", "2", "3", "4", "5", "6", "7"];
        // Cadeia forcada: 7 linhas nao cabem, e baldeacao acima
        // de 2 sem forcadas cobrindo todas as pernas nao libera.
        var forcadasDemais = Pedido();
        forcadasDemais.MaximoBaldeacoes = 5;
        forcadasDemais.LinhasForcadas =
            ["1", "2", "3", "4", "5", "6", "7"];
        var baldeacoesSemForcadas = Pedido();
        baldeacoesSemForcadas.MaximoBaldeacoes = 5;
        var cadeiaIncompleta = Pedido();
        cadeiaIncompleta.MaximoBaldeacoes = 3;
        cadeiaIncompleta.LinhasForcadas = ["brt:12", "brt:22", "metro:1"];
        var cadeiaComPernaLivre = Pedido();
        cadeiaComPernaLivre.MaximoBaldeacoes = 4;
        cadeiaComPernaLivre.LinhasForcadas =
            ["brt:12", "brt:22", "metro:4", "metro:1"];
        foreach (var pedido in new[]
            { modalRuim, modalVazio, ordenacaoRuim, limiteZero, limiteAlto,
              baldeacoesAltas, forcadasSemPernas, forcadaForaDoFiltro,
              linhaInvalida, preferidasDemais, forcadasDemais,
              baldeacoesSemForcadas, cadeiaIncompleta,
              cadeiaComPernaLivre })
            await Assert.ThrowsAsync<ArgumentException>(
                () => service.CalcularAsync(pedido, default));
    }

    [Fact]
    public void CadeiaForcadaCompletaLiberaAteSeisLinhas()
    {
        RotaDiretaRequest Pedido(string[] forcadas, int baldeacoes) => new()
        {
            Origem = new() { Latitude = -22.9, Longitude = -43.2 },
            Destino = new() { Latitude = -22.91, Longitude = -43.21 },
            LinhasForcadas = forcadas, MaximoBaldeacoes = baldeacoes
        };
        // Seis forcadas cobrindo as seis pernas: aceito.
        var seis = RotaDiretaService.ValidarOpcoes(Pedido(
            ["brt:12", "brt:22", "metro:4", "metro:1", "onibus:855",
             "onibus:884"], 5));
        Assert.True(seis.CadeiaForcadaCompleta);
        Assert.Equal(6, seis.Forcadas.Count);
        // Quatro forcadas com tres baldeacoes: a cadeia real
        // Itapecuru-Mirim -> UVA Tijuca.
        var quatro = RotaDiretaService.ValidarOpcoes(Pedido(
            ["brt:12", "brt:22", "metro:4", "metro:1"], 3));
        Assert.True(quatro.CadeiaForcadaCompleta);
        // Linha repetida na cadeia e aceita como pedida.
        var repetida = RotaDiretaService.ValidarOpcoes(Pedido(
            ["brt:22", "brt:22", "metro:4", "metro:1"], 3));
        Assert.True(repetida.CadeiaForcadaCompleta);
        // Busca comum continua com teto de duas baldeacoes e o
        // raio padrao alcanca estacao a pouco mais de 800 m.
        var comum = RotaDiretaService.ValidarOpcoes(Pedido(
            ["brt:22", "metro:1"], 2));
        Assert.False(comum.CadeiaForcadaCompleta);
        Assert.Equal(1000, RotaDiretaService.RaioPadraoMetros);
    }

    // Cadeia generica de N pernas em paradas vizinhas em linha:
    // cada posicao embarca na parada i e desembarca na i + 1.
    private static (
        RotaDiretaService.ParadaProxima[] Origem,
        RotaDiretaService.ParadaProxima[] Destino,
        RotaDiretaService.OcorrenciaTroca[][] PorPosicao)
        CenarioCadeia(
            (string Codigo, string Modal, Guid? Linha)[] linhas)
    {
        var paradas = Enumerable.Range(0, linhas.Length + 1)
            .Select(i => Guid.NewGuid()).ToArray();
        (double Lat, double Lng) Ponto(int i) =>
            (-22.90, -43.60 + 0.05 * i);
        var porPosicao = linhas.Select((linha, i) =>
        {
            var padrao = Guid.NewGuid();
            var linhaId = linha.Linha ?? Guid.NewGuid();
            return new[]
            {
                new RotaDiretaService.OcorrenciaTroca(
                    Ocorrencia(paradas[i], 1, 0, 0, padrao: padrao,
                        linha: linhaId, codigo: linha.Codigo,
                        modal: linha.Modal),
                    "Parada " + i, Ponto(i).Lat, Ponto(i).Lng),
                new RotaDiretaService.OcorrenciaTroca(
                    Ocorrencia(paradas[i + 1], 2, 1, 5000,
                        padrao: padrao, linha: linhaId,
                        codigo: linha.Codigo, modal: linha.Modal),
                    "Parada " + (i + 1),
                    Ponto(i + 1).Lat, Ponto(i + 1).Lng)
            };
        }).ToArray();
        return (
            [Parada(paradas[0], "Origem", Ponto(0).Lat, Ponto(0).Lng, 50)],
            [Parada(paradas[^1], "Destino", Ponto(linhas.Length).Lat,
                Ponto(linhas.Length).Lng, 50)],
            porPosicao);
    }

    [Fact]
    public void CadeiaForcadaQuatroPernasBrtBrtMetroMetro()
    {
        var (origem, destino, porPosicao) = CenarioCadeia(
            [("12", "BRT", null), ("22", "BRT", null),
             ("METRO-4", "Metrô", null), ("METRO-1", "Metrô", null)]);
        var forcadas = RotaDiretaService.ParseLinhas(
            ["brt:12", "brt:22", "metro:4", "metro:1"],
            "linhasForcadas", 6);
        var candidata = Assert.Single(
            RotaDiretaService.CombinarCadeiaForcada(
                (-22.90, -43.60, "Itapecuru-Mirim"),
                (-22.90, -43.40, "UVA Tijuca"),
                origem, destino, porPosicao, forcadas));
        Assert.Equal(["12", "22", "METRO-4", "METRO-1"],
            candidata.Pernas.Select(x => x.Embarque.LinhaCodigo).ToArray());
        Assert.Equal([0.0, 0.0, 0.0], candidata.DistanciasTrocaMetros);
        // Caminhadas de 50 m nas pontas, esperas BRT/BRT/metro/
        // metro (5+5+5+5), penalidade so nas trocas BRT->metro
        // e metro->metro (BRT 12 -> BRT 22 na mesma estacao nao
        // tem penalidade) e viagens de 5000 m a 420 (BRT) e
        // 580 (metro) m/min.
        Assert.Equal(50 * 1.25 / 80 + 5 + 5000.0 / 420
            + 5 + 5000.0 / 420 + 5 + 5 + 5000.0 / 580
            + 5 + 5 + 5000.0 / 580 + 50 * 1.25 / 80,
            candidata.TempoTotalMinutos, 6);

        var opcao = RotaDiretaService.OpcaoDe(candidata,
            [5.00m, 5.00m, 7.90m, 7.90m]);
        Assert.Equal("brt+brt+metro+metro", opcao.Assinatura);
        Assert.Equal(3, opcao.Trocas);
        // Segunda perna de BRT na mesma estacao nao paga de
        // novo: 5 + 0 + 7,90 + 7,90.
        Assert.Equal(20.80m, opcao.Tarifa);
        Assert.Equal([5.00m, 0m, 7.90m, 7.90m], opcao.TarifasPernas);
        Assert.Equal(4, RotaDiretaService.PernasDaOpcao(opcao).Length);
        Assert.True(RotaDiretaService.CumpreForcadas(
            RotaDiretaService.PernasDaOpcao(opcao), forcadas));
        var rota = RotaDiretaService.MontarRotaPernas(
            (-22.90, -43.60, "Itapecuru-Mirim"),
            (-22.90, -43.40, "UVA Tijuca"),
            candidata.Pernas, candidata.DistanciasTrocaMetros,
            candidata.TempoTotalMinutos, [null, null, null, null],
            [5.00m, 5.00m, 7.90m, 7.90m], [[], [], [], []]);
        Assert.Equal(3, rota.NumeroBaldeacoes);
        Assert.Equal(4, rota.Pernas.Count);
        Assert.Equal(3, rota.Trocas.Count);
        Assert.Equal("12 + 22 + METRO-4 + METRO-1", rota.LinhaCodigo);
        Assert.Equal(20.80m, rota.Tarifa);
        Assert.Equal(0m, rota.Pernas[1].Tarifa);
        Assert.Equal(0, rota.Trocas[0].PenalidadeMinutos);
        Assert.Equal(0, rota.Trocas[0].DistanciaCaminhadaMetros);
        Assert.True(rota.Trocas[0].MesmaParada);
    }

    [Fact]
    public void CadeiaForcadaSeisPernasELinhaRepetida()
    {
        var (origem, destino, porPosicao) = CenarioCadeia(
            [("1", "Ônibus", null), ("2", "Ônibus", null),
             ("3", "Ônibus", null), ("4", "Ônibus", null),
             ("5", "Ônibus", null), ("6", "Ônibus", null)]);
        var candidata = Assert.Single(
            RotaDiretaService.CombinarCadeiaForcada(
                (-22.90, -43.60, "Origem"), (-22.90, -43.30, "Destino"),
                origem, destino, porPosicao,
                RotaDiretaService.ParseLinhas(
                    ["onibus:1", "onibus:2", "onibus:3", "onibus:4",
                     "onibus:5", "onibus:6"], "linhasForcadas", 6)));
        Assert.Equal(6, candidata.Pernas.Count);
        Assert.Equal(5, candidata.DistanciasTrocaMetros.Count);

        // Mesma linha em duas posicoes seguidas, como pedida:
        // a cadeia fecha em vez de descartar a segunda perna.
        var linhaRepetida = Guid.NewGuid();
        var (origem2, destino2, porPosicao2) = CenarioCadeia(
            [("22", "BRT", linhaRepetida), ("22", "BRT", linhaRepetida),
             ("METRO-4", "Metrô", null), ("METRO-1", "Metrô", null)]);
        var repetida = Assert.Single(
            RotaDiretaService.CombinarCadeiaForcada(
                (-22.90, -43.60, "Origem"), (-22.90, -43.40, "Destino"),
                origem2, destino2, porPosicao2,
                RotaDiretaService.ParseLinhas(
                    ["brt:22", "brt:22", "metro:4", "metro:1"],
                    "linhasForcadas", 6)));
        Assert.Equal(4, repetida.Pernas.Count);
    }

    [Fact]
    public void ParadasAntesEmbarqueDentroDoTetoSemOEmbarque()
    {
        ParadaRotaResposta P(int ordem) => new(
            Guid.NewGuid(), "Parada " + ordem,
            -22.90 - ordem * 0.001, -43.20, ordem);
        var ocorrencias = new[]
        {
            (1, 0.0, P(1)), (2, 5000.0, P(2)), (3, 10000.0, P(3)),
            (4, 16000.0, P(4)), (5, 22000.0, P(5)), (6, 28000.0, P(6))
        };
        // Embarque na ordem 5 (22 km): anteriores dentro dos
        // 12 km sao as ordens 3 e 4, sem a do embarque.
        var antes = RotaDiretaService.ParadasAntesEmbarqueDe(
            ocorrencias, 5);
        Assert.Equal([3, 4], antes.Select(x => x.Ordem).ToArray());
        Assert.Empty(RotaDiretaService.ParadasAntesEmbarqueDe(
            ocorrencias, 1));
        Assert.Empty(RotaDiretaService.ParadasAntesEmbarqueDe(
            ocorrencias, 9));
        // Muitas anteriores: teto de 40, as ultimas.
        var muitas = Enumerable.Range(1, 51)
            .Select(ordem => (ordem, (ordem - 1) * 100.0, P(ordem)))
            .ToArray();
        var limitado = RotaDiretaService.ParadasAntesEmbarqueDe(
            muitas, 51);
        Assert.Equal(40, limitado.Count);
        Assert.Equal(11, limitado[0].Ordem);
        Assert.Equal(50, limitado[^1].Ordem);

        // Perna e alternativa levam as paradas do trecho anterior
        // e o campo sai no JSON do contrato.
        var perna = new RotaDiretaService.PernaCandidata(
            Ocorrencia(ParadaA, 4, 0.4, 8000),
            Ocorrencia(ParadaB, 9, 0.9, 14000),
            Parada(ParadaA, "A", -22.90, -43.20, 100),
            Parada(ParadaB, "B", -22.91, -43.21, 100), 6000);
        var paradasAntes = new[] { P(2), P(3) };
        var alternativa = RotaDiretaService.MontarAlternativa(
            perna, null, 4.70m, [],
            [[-22.86, -43.16], [-22.90, -43.20]], paradasAntes);
        var rota = RotaDiretaService.MontarRotaPernas(
            (-22.899, -43.199, "Casa"), (-22.911, -43.211, "Trabalho"),
            [perna], [], 40,
            [[[-22.90, -43.20], [-22.91, -43.21]]],
            [4.70m], [[]], null, [[alternativa]],
            [[[-22.85, -43.15], [-22.90, -43.20]]], [paradasAntes]);
        Assert.Equal(paradasAntes, rota.Pernas[0].ParadasAntesEmbarque);
        Assert.Equal(paradasAntes,
            rota.Pernas[0].Alternativas[0].ParadasAntesEmbarque);
        // As paradas anteriores nao entram nas paradas da viagem.
        Assert.Empty(rota.Paradas);
        var json = JsonSerializer.Serialize(
            new RotasDiretaResposta([rota], null),
            new JsonSerializerOptions
                { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.Contains("\"paradasAntesEmbarque\"", json);
    }

    // Cenario do pedido real: BRT 10 de Guaratiba, troca para o
    // BRT 22, troca para o metro ate perto da UVA Tijuca.
    private static (
        Dictionary<Guid, (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)> Embarques,
        Dictionary<Guid, (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)> Desembarques,
        RotaDiretaService.OcorrenciaTroca[] OcorrenciasA,
        RotaDiretaService.OcorrenciaTroca[] OcorrenciasMeio,
        RotaDiretaService.OcorrenciaTroca[] OcorrenciasB)
        CenarioDuasBaldeacoes()
    {
        var padrao10 = Guid.NewGuid(); var linha10 = Guid.NewGuid();
        var padrao22 = Guid.NewGuid(); var linha22 = Guid.NewGuid();
        var padraoMetro = Guid.NewGuid(); var linhaMetro = Guid.NewGuid();
        var paradaOrigem = Guid.NewGuid();
        var troca1 = Guid.NewGuid();
        var troca2 = Guid.NewGuid();
        var paradaDestino = Guid.NewGuid();
        var embarques = new Dictionary<Guid,
            (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)>
        {
            [padrao10] = (Ocorrencia(paradaOrigem, 1, 0, 0,
                    padrao: padrao10, linha: linha10, codigo: "10", modal: "BRT"),
                Parada(paradaOrigem, "Guaratiba", -22.965882, -43.618109, 100))
        };
        var desembarques = new Dictionary<Guid,
            (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)>
        {
            [padraoMetro] = (Ocorrencia(paradaDestino, 10, 0.9, 9000,
                    padrao: padraoMetro, linha: linhaMetro,
                    codigo: "Linha 1", modal: "Metrô"),
                Parada(paradaDestino, "UVA Tijuca", -22.911151, -43.220605, 100))
        };
        var ocorrenciasA = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(troca1, 20, 0.8, 18000,
                    padrao: padrao10, linha: linha10, codigo: "10", modal: "BRT"),
                "Terminal 1", -22.94, -43.45)
        };
        var ocorrenciasMeio = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(troca1, 1, 0, 0,
                    padrao: padrao22, linha: linha22, codigo: "22", modal: "BRT"),
                "Terminal 1", -22.94, -43.45),
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(troca2, 12, 0.9, 12000,
                    padrao: padrao22, linha: linha22, codigo: "22", modal: "BRT"),
                "Estacao Metro", -22.92, -43.30)
        };
        var ocorrenciasB = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(troca2, 1, 0, 0,
                    padrao: padraoMetro, linha: linhaMetro,
                    codigo: "Linha 1", modal: "Metrô"),
                "Estacao Metro", -22.92, -43.30)
        };
        return (embarques, desembarques, ocorrenciasA, ocorrenciasMeio,
            ocorrenciasB);
    }

    [Fact]
    public void DuasBaldeacoesBrtBrtMetroFechaTempoEtapasETrocas()
    {
        var (embarques, desembarques, ocorrenciasA, ocorrenciasMeio,
            ocorrenciasB) = CenarioDuasBaldeacoes();
        var candidata = Assert.Single(RotaDiretaService.CombinarDuasBaldeacoes(
            (-22.965882, -43.618109, "Guaratiba"),
            (-22.911151, -43.220605, "UVA Tijuca"),
            embarques, desembarques, ocorrenciasA, ocorrenciasMeio,
            ocorrenciasB));
        Assert.Equal("10", candidata.Primeira.Embarque.LinhaCodigo);
        Assert.Equal("22", candidata.Segunda.Embarque.LinhaCodigo);
        Assert.Equal("Linha 1", candidata.Terceira.Embarque.LinhaCodigo);
        Assert.Equal(0, candidata.DistanciaTroca1Metros);
        Assert.Equal(0, candidata.DistanciaTroca2Metros);
        // Caminhadas de 100 m nas pontas, esperas BRT/BRT/metro
        // (5+5+5), penalidade so na troca BRT->metro (BRT->BRT
        // na mesma estacao nao tem) e viagens 18000/420,
        // 12000/420 e 9000/580.
        Assert.Equal(1.5625 + 5 + 18000.0 / 420 + 5 + 12000.0 / 420
            + 5 + 5 + 9000.0 / 580 + 1.5625,
            candidata.TempoTotalMinutos, 6);

        var opcoes = new RotaDiretaService.OpcoesRotas(null, "tempo", 10,
            LinhasPreferidas: RotaDiretaService.ParseLinhas(
                ["brt:10", "brt:12"], "linhasPreferidas", 6),
            LinhasForcadas: RotaDiretaService.ParseLinhas(
                ["brt:22", "metro:1"], "linhasForcadas", 3));
        var opcao = RotaDiretaService.OpcaoDe(candidata, 4.70m, 4.70m,
            7.50m, opcoes);
        Assert.Equal("brt+brt+metro", opcao.Assinatura);
        Assert.Equal(2, opcao.Trocas);
        // BRT 22 na mesma estacao nao paga de novo.
        Assert.Equal(12.20m, opcao.Tarifa);
        Assert.Equal(["brt:10"], opcao.LinhasPreferidasAtendidas);
        Assert.True(RotaDiretaService.CumpreForcadas(
            RotaDiretaService.PernasDaOpcao(opcao), opcoes.Forcadas));
        // Ordem importa: metro antes do BRT 22 nao cumpre.
        Assert.False(RotaDiretaService.CumpreForcadas(
            RotaDiretaService.PernasDaOpcao(opcao),
            RotaDiretaService.ParseLinhas(
                ["metro:1", "brt:22"], "linhasForcadas", 3)));

        var rota = RotaDiretaService.MontarRotaPernas(
            (-22.965882, -43.618109, "Guaratiba"),
            (-22.911151, -43.220605, "UVA Tijuca"),
            RotaDiretaService.PernasDaOpcao(opcao),
            [candidata.DistanciaTroca1Metros, candidata.DistanciaTroca2Metros],
            candidata.TempoTotalMinutos, [null, null, null],
            [4.70m, 4.70m, 7.50m], [[], [], []],
            opcao.LinhasPreferidasAtendidas);
        Assert.Equal("baldeacao", rota.Tipo);
        Assert.Equal(2, rota.NumeroBaldeacoes);
        Assert.Equal(3, rota.Pernas.Count);
        Assert.Equal("10 + 22 + Linha 1", rota.LinhaCodigo);
        Assert.Equal(2, rota.Trocas.Count);
        Assert.NotNull(rota.Troca);
        Assert.Equal(rota.Trocas[0], rota.Troca);
        Assert.Equal(15, rota.TempoEsperaMinutos);
        Assert.Equal(12.20m, rota.Tarifa);
        Assert.Equal(0m, rota.Pernas[1].Tarifa);
        Assert.Equal(0, rota.Trocas[0].PenalidadeMinutos);
        Assert.Equal(
            ["caminhada", "espera", "viagem", "baldeacao", "espera",
             "viagem", "baldeacao", "espera", "viagem", "caminhada"],
            rota.Etapas.Select(x => x.Tipo).ToArray());
        var json = JsonSerializer.Serialize(
            new RotasDiretaResposta([rota], null),
            new JsonSerializerOptions
                { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        foreach (var campo in new[]
        {
            "\"trocas\"", "\"numeroBaldeacoes\":2",
            "\"linhasPreferidasAtendidas\":[\"brt:10\"]",
            "\"completa\":true", "\"etapaCalculo\":\"final\"",
            "\"maximoBaldeacoesConsiderado\":2"
        })
            Assert.Contains(campo, json);
    }

    [Fact]
    public void LinhaPreferidaGanhaBonusSemMudarTempoExibido()
    {
        var comum = Opcao("brt+brt+metro", 100, codigo: "A");
        var preferida = Opcao("brt+brt+metro", 105, codigo: "B") with
        {
            PernasPreferidas = 1,
            LinhasPreferidasAtendidas = ["brt:10"]
        };
        // 105 - bonus de 8 vence 100 no criterio de tempo...
        Assert.True(RotaDiretaService.CompararOpcoes(
            preferida, comum, "tempo") < 0);
        // ...mas o tempo da opcao continua o estimado real.
        Assert.Equal(105, preferida.TempoTotalMinutos);
        // Parse: prefixo de modal, codigo solto e repetida.
        var linhas = RotaDiretaService.ParseLinhas(
            [" BRT:10 ", "884", "brt:10"], "linhasPreferidas", 6);
        Assert.Equal(2, linhas.Count);
        Assert.Equal("brt", linhas[0].Modal);
        Assert.Equal("10", linhas[0].Codigo);
        Assert.Null(linhas[1].Modal);
        Assert.Throws<ArgumentException>(() =>
            RotaDiretaService.ParseLinhas(["brt:"], "linhasForcadas", 3));
    }

    [Fact]
    public void PadroesDoMeioExigemVizinhancaDosDoisLadosNaOrdem()
    {
        var (embarques, desembarques, ocorrenciasA, ocorrenciasMeio,
            ocorrenciasB) = CenarioDuasBaldeacoes();
        var paradaA = ocorrenciasA[0].Ocorrencia.ParadaId;
        var paradaB = ocorrenciasB[0].Ocorrencia.ParadaId;
        var padroesMeio = RotaDiretaService.SelecionarPadroesMeio(
            (-22.965882, -43.618109, "Guaratiba"),
            (-22.911151, -43.220605, "UVA Tijuca"),
            ocorrenciasMeio, new HashSet<Guid> { paradaA },
            new HashSet<Guid> { paradaB },
            embarques.Keys.Concat(desembarques.Keys).ToHashSet());
        Assert.Equal(
            [ocorrenciasMeio[0].Ocorrencia.PadraoVersaoId], padroesMeio);
        // Sem vizinhanca do lado B, o BRT 22 nao e perna do meio.
        Assert.Empty(RotaDiretaService.SelecionarPadroesMeio(
            (-22.965882, -43.618109, "Guaratiba"),
            (-22.911151, -43.220605, "UVA Tijuca"),
            ocorrenciasMeio, new HashSet<Guid> { paradaA },
            new HashSet<Guid> { Guid.NewGuid() },
            embarques.Keys.Concat(desembarques.Keys).ToHashSet()));
    }

    [Fact]
    public async Task ProgressivoInvalidoNaoEmiteEventoNemConsultaBanco()
    {
        var service = new RotaDiretaService(null!);
        var emitidos = 0;
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.CalcularProgressivoAsync(new RotaDiretaRequest
            {
                Origem = new() { Latitude = -22.965882, Longitude = -43.618109 },
                Destino = new() { Latitude = -22.911151, Longitude = -43.220605 },
                MaximoBaldeacoes = 3
            }, _ => { emitidos++; return Task.CompletedTask; }, default));
        Assert.Equal(0, emitidos);
    }

    [Fact]
    public void NomeExibicaoTremEMetroSemMudarCodigoGuardado()
    {
        Assert.Equal("Trem Santa Cruz", RotaDiretaService
            .NomeExibicaoLinha("trem", "TREM-SANTA-CRUZ", "Santa Cruz"));
        Assert.Equal("Trem Santa Cruz", RotaDiretaService
            .NomeExibicaoLinha("trem", "TREM-SANTA-CRUZ", ""));
        Assert.Equal("Metrô Linha 1", RotaDiretaService
            .NomeExibicaoLinha("metro", "METRO-1", "Linha 1"));
        Assert.Equal("Metrô Linha 1", RotaDiretaService
            .NomeExibicaoLinha("metro", "METRO-LINHA-1", ""));
        Assert.Equal("Metrô Linha 1", RotaDiretaService
            .NomeExibicaoLinha("metro", "METRO-1", ""));
        Assert.Equal("Ônibus 884", RotaDiretaService
            .NomeExibicaoLinha("onibus", "884", "Sepetiba - Campo Grande"));
        Assert.Equal("BRT 10", RotaDiretaService
            .NomeExibicaoLinha("brt", "10", "Santa Cruz - Alvorada"));
    }

    private static RotaDiretaService.OpcaoRota DiretaOpcao(
        string codigo, double tempo, decimal? tarifa = 4.70m,
        Guid? embarque = null, Guid? desembarque = null)
    {
        var paradaEmbarque = Parada(embarque ?? ParadaA, "A",
            -22.90, -43.20, 100);
        var paradaDesembarque = Parada(desembarque ?? ParadaB, "B",
            -22.91, -43.21, 100);
        var candidata = new RotaDiretaService.Candidata(
            Ocorrencia(paradaEmbarque.ParadaId, 1, 0, 0,
                padrao: Guid.NewGuid(), linha: Guid.NewGuid(),
                codigo: codigo),
            Ocorrencia(paradaDesembarque.ParadaId, 5, 1, 6000,
                padrao: Guid.NewGuid(), linha: Guid.NewGuid(),
                codigo: codigo),
            paradaEmbarque, paradaDesembarque, 6000, tempo);
        return RotaDiretaService.OpcaoDe(candidata, tarifa);
    }

    [Fact]
    public void EquivalentesOcupamUmaVagaEViramAlternativasDaPerna()
    {
        // 838/866/SV866/884 entre as mesmas paradas e tarifa sao a
        // mesma opcao mudando so a linha: uma vaga, nao quatro, e
        // as estruturas diferentes atras nao sao expulsas.
        var pool = new[]
        {
            DiretaOpcao("838", 30), DiretaOpcao("866", 31),
            DiretaOpcao("SV866", 32), DiretaOpcao("884", 33),
            DiretaOpcao("397", 34, desembarque: Guid.NewGuid()),
            DiretaOpcao("398", 35, embarque: Guid.NewGuid())
        };
        var escolhidas = RotaDiretaService
            .SelecionarDiversas(pool, "tempo", 3);
        Assert.Equal(3, escolhidas.Count);
        Assert.Equal("838", escolhidas[0].LinhaCodigo);
        Assert.Equal(["866", "SV866", "884"],
            escolhidas[0].Equivalentes.Select(x => x.LinhaCodigo)
                .ToArray());
        Assert.Contains(escolhidas, x => x.LinhaCodigo == "397");
        Assert.Contains(escolhidas, x => x.LinhaCodigo == "398");

        var alternativas = RotaDiretaService
            .AlternativasPorPerna(escolhidas[0],
                RotaDiretaService.LimiteAlternativasResposta);
        Assert.Single(alternativas);
        Assert.Equal(["866", "SV866", "884"],
            alternativas[0].Select(x => x.Embarque.LinhaCodigo)
                .ToArray());
        // Orcamento total da resposta corta sem quebrar a perna.
        Assert.Equal(2, RotaDiretaService
            .AlternativasPorPerna(escolhidas[0], 2)[0].Count);
    }

    [Fact]
    public void TarifaOuParadaDiferenteNaoAgrupaComoEquivalente()
    {
        var pool = new[]
        {
            DiretaOpcao("838", 30),
            DiretaOpcao("866", 31, tarifa: 5.00m),
            DiretaOpcao("884", 32, desembarque: Guid.NewGuid()),
            DiretaOpcao("397", 33, embarque: Guid.NewGuid())
        };
        var escolhidas = RotaDiretaService
            .SelecionarDiversas(pool, "tempo", 10);
        Assert.Equal(4, escolhidas.Count);
        Assert.All(escolhidas, x => Assert.Empty(x.Equivalentes));
    }

    [Fact]
    public void PoolNaoEncheDeEquivalentesExpulsandoEstruturas()
    {
        var pool = Enumerable.Range(0, 20).Select(i => ("a", i))
            .Concat(Enumerable.Range(0, 20).Select(i => ($"b{i}", i)))
            .ToArray();
        var limitado = pool
            .LimitarPoolEquivalentes(30, x => x.Item1).ToArray();
        Assert.Equal(30, limitado.Length);
        Assert.Equal(
            RotaDiretaService.LimiteEquivalentesPorEstruturaPool,
            limitado.Count(x => x.Item1 == "a"));
        Assert.Equal(18, limitado.Count(x => x.Item1 != "a"));
    }

    [Fact]
    public void RotaComAlternativaTrazNomeExibicaoEsperaECodigoOriginal()
    {
        var linhaTrem = Guid.NewGuid();
        var sentido = Guid.NewGuid();
        RotaDiretaService.OcorrenciaCandidata OcorrenciaTrem(
            Guid parada, int ordem, double acumulada) => new(
            Padrao, linhaTrem, Modal, "TREM-SANTA-CRUZ", "Santa Cruz",
            "Sentido Central", sentido, parada, ordem, 0, acumulada,
            "Trem");
        var perna = new RotaDiretaService.PernaCandidata(
            OcorrenciaTrem(ParadaA, 1, 0), OcorrenciaTrem(ParadaB, 9, 12000),
            Parada(ParadaA, "A", -22.90, -43.20, 100),
            Parada(ParadaB, "B", -22.91, -43.21, 100), 12000);
        var alternativa = RotaDiretaService.MontarAlternativa(
            new RotaDiretaService.PernaCandidata(
                Ocorrencia(ParadaA, 1, 0, 0, codigo: "884"),
                Ocorrencia(ParadaB, 9, 1, 12000, codigo: "884"),
                perna.ParadaEmbarque, perna.ParadaDesembarque, 12000),
            null, 7.10m, []);
        var rota = RotaDiretaService.MontarRotaPernas(
            (-22.899, -43.199, "Casa"), (-22.911, -43.211, "Trabalho"),
            [perna], [], 40, [null], [7.10m], [[]], null,
            [[alternativa]]);

        // Codigo guardado continua o mesmo para quem casa por ele;
        // o nome de exibicao e o que a tela mostra.
        Assert.Equal("TREM-SANTA-CRUZ", rota.LinhaCodigo);
        Assert.Equal("Trem Santa Cruz", rota.LinhaNomeExibicao);
        Assert.Equal("Trem Santa Cruz", rota.Pernas[0].LinhaNomeExibicao);
        Assert.Equal(12, rota.Pernas[0].TempoEsperaMinutos);
        var alt = Assert.Single(rota.Pernas[0].Alternativas);
        Assert.Equal("884", alt.LinhaCodigo);
        Assert.Equal("Ônibus 884", alt.LinhaNomeExibicao);
        Assert.Equal(7.5, alt.TempoEsperaMinutos);
        Assert.Equal(7.10m, alt.Tarifa);
        Assert.Equal(ParadaA, alt.Embarque.ParadaId);
        Assert.Equal(ParadaB, alt.Desembarque.ParadaId);
        Assert.Contains("Trem Santa Cruz sentido",
            rota.Etapas.First(x => x.Tipo == "viagem").Descricao);

        var json = JsonSerializer.Serialize(
            new RotasDiretaResposta([rota], null),
            new JsonSerializerOptions
                { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        foreach (var campo in new[]
        {
            "\"linhaNomeExibicao\":\"Trem Santa Cruz\"",
            "\"alternativas\"", "\"tempoEsperaMinutos\"",
            "\"linhaCodigo\":\"TREM-SANTA-CRUZ\""
        })
            Assert.Contains(campo, json);
    }

    // Estacao de BRT unica com plataformas em paradas distintas
    // alem do raio de troca: BRT 12 desce na plataforma A16 e o
    // BRT 22 embarca na A18, a ~800 m. Mesma estacao pelo
    // ParadaPaiId e pelo nome sem plataforma: pareia sem
    // caminhada, sem penalidade e sem tarifa na segunda perna,
    // na busca natural de uma baldeacao, sem linha forcada.
    private static (
        Dictionary<Guid, (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)> Embarques,
        Dictionary<Guid, (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)> Desembarques,
        RotaDiretaService.OcorrenciaTroca[] OcorrenciasA,
        RotaDiretaService.OcorrenciaTroca[] OcorrenciasB,
        Guid PlataformaA16, Guid PlataformaA18)
        CenarioBrtMesmaEstacao(
            string nomeA16, string nomeA18, Guid? paiA16, Guid? paiA18,
            string modalSegunda = "BRT", string codigoSegunda = "22")
    {
        var padrao12 = Guid.NewGuid(); var linha12 = Guid.NewGuid();
        var padrao22 = Guid.NewGuid(); var linha22 = Guid.NewGuid();
        var origem = Guid.NewGuid(); var destino = Guid.NewGuid();
        var a16 = Guid.NewGuid(); var a18 = Guid.NewGuid();
        var embarques = new Dictionary<Guid,
            (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)>
        {
            [padrao12] = (Ocorrencia(origem, 1, 0, 0,
                    padrao: padrao12, linha: linha12, codigo: "12",
                    modal: "BRT"),
                Parada(origem, "Origem BRT", -22.90, -43.60, 100))
        };
        var desembarques = new Dictionary<Guid,
            (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)>
        {
            [padrao22] = (Ocorrencia(destino, 9, 0.9, 9000,
                    padrao: padrao22, linha: linha22,
                    codigo: codigoSegunda, modal: modalSegunda),
                Parada(destino, "Destino", -22.90, -43.40, 100))
        };
        // Plataformas a ~800 m uma da outra: fora do raio de
        // troca a pe de 500 m.
        var ocorrenciasA = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(a16, 10, 0.8, 12000,
                    padrao: padrao12, linha: linha12, codigo: "12",
                    modal: "BRT"),
                nomeA16, -22.90, -43.50, paiA16)
        };
        var ocorrenciasB = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(a18, 1, 0, 0,
                    padrao: padrao22, linha: linha22,
                    codigo: codigoSegunda, modal: modalSegunda),
                nomeA18, -22.90, -43.4922, paiA18)
        };
        return (embarques, desembarques, ocorrenciasA, ocorrenciasB,
            a16, a18);
    }

    [Theory]
    [InlineData("Terminal Alvorada :: Plataforma A16",
        "Terminal Alvorada :: Plataforma A18", true)]
    [InlineData("Alvorada A16", "Alvorada A18", false)]
    [InlineData("Plataforma A16", "Plataforma A18", true)]
    public void Brt12Para22NaMesmaEstacaoAlemDoRaioDeTroca(
        string nomeA16, string nomeA18, bool comPai)
    {
        var estacao = comPai ? Guid.NewGuid() : (Guid?)null;
        var (embarques, desembarques, ocorrenciasA, ocorrenciasB, _, _) =
            CenarioBrtMesmaEstacao(nomeA16, nomeA18, estacao, estacao);
        var candidata = Assert.Single(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.60, "Casa"), (-22.90, -43.40, "Trabalho"),
            embarques, desembarques, ocorrenciasA, ocorrenciasB));
        Assert.Equal("12", candidata.Primeira.Embarque.LinhaCodigo);
        Assert.Equal("22", candidata.Segunda.Embarque.LinhaCodigo);
        // Caminhada da troca zero mesmo com plataformas a
        // ~800 m, e tempo sem penalidade de troca: caminhadas
        // de 100 m nas pontas, esperas BRT/BRT e viagens
        // 12000/420 e 9000/420.
        Assert.Equal(0, candidata.DistanciaTrocaMetros);
        Assert.Equal(1.5625 + 5 + 12000.0 / 420 + 5 + 9000.0 / 420
            + 1.5625, candidata.TempoTotalMinutos, 6);

        var opcao = RotaDiretaService.OpcaoDe(candidata, 4.70m, 4.70m);
        Assert.Equal("brt+brt", opcao.Assinatura);
        Assert.Equal(4.70m, opcao.Tarifa);
        Assert.Equal([4.70m, 0m], opcao.TarifasPernas);
        // Caminhada da opcao so as pontas, sem a troca.
        Assert.Equal(250, opcao.CaminhadaMetros);

        // Mesmo com um trecho real do OSRM na troca, a resposta
        // ignora: mesma estacao nao tem caminhada nem penalidade.
        var caminhada = new RotaDiretaService.CaminhadaOpcao(
            null,
            [new CaminhadaRealService.TrechoCaminhada(900, 11, true)],
            null);
        var rota = RotaDiretaService.MontarRotaPernas(
            (-22.90, -43.60, "Casa"), (-22.90, -43.40, "Trabalho"),
            [candidata.Primeira, candidata.Segunda],
            [candidata.DistanciaTrocaMetros],
            candidata.TempoTotalMinutos, [null, null],
            [4.70m, 4.70m], [[], []], null, null, null, null,
            caminhada);
        Assert.Equal(4.70m, rota.Tarifa);
        Assert.Equal(0m, rota.Pernas[1].Tarifa);
        Assert.NotNull(rota.Troca);
        Assert.True(rota.Troca!.MesmaParada);
        Assert.Equal(0, rota.Troca.DistanciaCaminhadaMetros);
        Assert.Equal(0, rota.Troca.TempoCaminhadaMinutos);
        Assert.Equal(0, rota.Troca.PenalidadeMinutos);
        Assert.Equal(250, rota.DistanciaCaminhadaMetros);
        Assert.Contains("mesma estação", rota.Etapas[3].Descricao);
        Assert.Contains("sem penalidade", rota.Etapas[3].Descricao);
    }

    [Fact]
    public void MesmaEstacaoSoValeEntrePernasDeBrt()
    {
        // Nomes de estacao diferentes e longe: nao pareia.
        var (embarques, desembarques, ocorrenciasA, ocorrenciasB, _, _) =
            CenarioBrtMesmaEstacao(
                "Terminal Alvorada :: Plataforma A16",
                "Jardim Oceanico :: Plataforma A18", null, null);
        Assert.Empty(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.60, "Casa"), (-22.90, -43.40, "Trabalho"),
            embarques, desembarques, ocorrenciasA, ocorrenciasB));

        // BRT -> onibus na mesma estacao pelo nome, alem do
        // raio: continua troca comum e nao pareia longe.
        var (embarques2, desembarques2, ocorrenciasA2, ocorrenciasB2, _, _) =
            CenarioBrtMesmaEstacao(
                "Terminal Alvorada :: Plataforma A16",
                "Terminal Alvorada :: Plataforma A18", null, null,
                modalSegunda: "Ônibus", codigoSegunda: "855");
        Assert.Empty(RotaDiretaService.CombinarBaldeacao(
            (-22.90, -43.60, "Casa"), (-22.90, -43.40, "Trabalho"),
            embarques2, desembarques2, ocorrenciasA2, ocorrenciasB2));

        // Normalizacao do nome da estacao: plataforma fora,
        // generico fora, acento fora.
        Assert.Equal("alvorada", RotaDiretaService
            .NormalizarNomeEstacao("Terminal Alvorada :: Plataforma A16"));
        Assert.Equal("alvorada", RotaDiretaService
            .NormalizarNomeEstacao("Alvorada A18"));
        Assert.Equal("jardim oceanico", RotaDiretaService
            .NormalizarNomeEstacao("Estação Jardim Oceânico"));
        Assert.Equal("", RotaDiretaService
            .NormalizarNomeEstacao("Plataforma A16"));

        // Nome igual longe demais nao e a mesma estacao; pelo
        // ParadaPaiId, e a estrutura do cadastro e casa.
        var perto = Parada(Guid.NewGuid(),
            "Terminal Alvorada :: Plataforma A16", -22.90, -43.50, 0);
        var longeMesmoNome = Parada(Guid.NewGuid(),
            "Terminal Alvorada :: Plataforma A18", -22.90, -43.40, 0);
        Assert.False(RotaDiretaService.MesmaEstacaoParadas(
            perto, longeMesmoNome));
        var estacao = Guid.NewGuid();
        perto.ParadaPaiId = estacao;
        longeMesmoNome.ParadaPaiId = estacao;
        Assert.True(RotaDiretaService.MesmaEstacaoParadas(
            perto, longeMesmoNome));
    }

    [Fact]
    public void DuasBaldeacoesBrt12Brt22MetroComPlataformasLonge()
    {
        // 12 -> 22 na mesma estacao com plataformas alem do
        // raio, depois metro: a perna do meio (22) embarca na
        // plataforma longe e mesmo assim fecha natural.
        var (embarques, _, ocorrenciasA, ocorrenciasMeioInicio, _, _) =
            CenarioBrtMesmaEstacao(
                "Terminal Alvorada :: Plataforma A16",
                "Terminal Alvorada :: Plataforma A18", null, null);
        var padrao22 = ocorrenciasMeioInicio[0].Ocorrencia.PadraoVersaoId;
        var linha22 = ocorrenciasMeioInicio[0].Ocorrencia.LinhaId;
        var trocaMetro = Guid.NewGuid();
        var ocorrenciasMeio = new[]
        {
            ocorrenciasMeioInicio[0],
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(trocaMetro, 12, 0.9, 9000,
                    padrao: padrao22, linha: linha22, codigo: "22",
                    modal: "BRT"),
                "Jardim Oceanico", -22.90, -43.42)
        };
        var padraoMetro = Guid.NewGuid(); var linhaMetro = Guid.NewGuid();
        var destino = Guid.NewGuid();
        var desembarques = new Dictionary<Guid,
            (RotaDiretaService.OcorrenciaCandidata, RotaDiretaService.ParadaProxima)>
        {
            [padraoMetro] = (Ocorrencia(destino, 10, 0.9, 9000,
                    padrao: padraoMetro, linha: linhaMetro,
                    codigo: "Linha 1", modal: "Metrô"),
                Parada(destino, "Destino", -22.90, -43.40, 100))
        };
        var ocorrenciasB = new[]
        {
            new RotaDiretaService.OcorrenciaTroca(
                Ocorrencia(trocaMetro, 1, 0, 0,
                    padrao: padraoMetro, linha: linhaMetro,
                    codigo: "Linha 1", modal: "Metrô"),
                "Jardim Oceanico", -22.90, -43.42)
        };
        var candidata = Assert.Single(
            RotaDiretaService.CombinarDuasBaldeacoes(
                (-22.90, -43.60, "Casa"), (-22.90, -43.40, "Trabalho"),
                embarques, desembarques, ocorrenciasA, ocorrenciasMeio,
                ocorrenciasB));
        Assert.Equal(["12", "22", "Linha 1"], new[]
        {
            candidata.Primeira.Embarque.LinhaCodigo,
            candidata.Segunda.Embarque.LinhaCodigo,
            candidata.Terceira.Embarque.LinhaCodigo
        });
        Assert.Equal(0, candidata.DistanciaTroca1Metros);
        Assert.Equal(0, candidata.DistanciaTroca2Metros);
        // Penalidade so na troca BRT -> metro.
        Assert.Equal(1.5625 + 5 + 12000.0 / 420 + 5 + 9000.0 / 420
            + 5 + 5 + 9000.0 / 580 + 1.5625,
            candidata.TempoTotalMinutos, 6);
        var opcao = RotaDiretaService.OpcaoDe(candidata, 4.70m, 4.70m,
            7.50m);
        Assert.Equal(12.20m, opcao.Tarifa);
    }

}

public sealed class BuscaLugaresTests
{
    private static LugarBuscaResposta Lugar(
        string nome, string tipo, string fonte, double lat = -22.90,
        double lng = -43.20, string? detalhe = null) =>
        new(nome, detalhe, tipo, fonte, lat, lng);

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

    [Fact]
    public void SiglaExpandeParaNomeInteiroComRestoDoTermo()
    {
        var sigla = BuscaLugaresService.ExpandirSigla("UVA Tijuca");
        Assert.NotNull(sigla);
        Assert.Equal("Universidade Veiga de Almeida", sigla!.Value.Expandido);
        Assert.Equal("tijuca", sigla.Value.Resto);
        Assert.Null(BuscaLugaresService.ExpandirSigla("Copacabana"));

        var tokens = BuscaLugaresService.TokensBase("UVA Tijuca");
        Assert.Contains("veiga", tokens);
        Assert.Contains("almeida", tokens);
        Assert.Contains("tijuca", tokens);
        Assert.DoesNotContain("uva", tokens);
    }

    [Fact]
    public void EnderecoComNumeroEhDetectadoNosFormatosComuns()
    {
        var comVirgula = BuscaLugaresService.DetectarEndereco(
            "Rua Conde de Bonfim, 1000, Tijuca");
        Assert.NotNull(comVirgula);
        Assert.Equal("Rua Conde de Bonfim", comVirgula!.Rua);
        Assert.Equal("1000", comVirgula.Numero);
        Assert.Equal("Tijuca", comVirgula.Bairro);

        var semVirgula = BuscaLugaresService.DetectarEndereco(
            "Rua Ibituruna 108 Tijuca");
        Assert.Equal("Rua Ibituruna", semVirgula!.Rua);
        Assert.Equal("108", semVirgula.Numero);

        var numeroAntes = BuscaLugaresService.DetectarEndereco(
            "108 Rua Ibituruna, Maracanã");
        Assert.Equal("Rua Ibituruna", numeroAntes!.Rua);
        Assert.Equal("108", numeroAntes.Numero);

        var abreviada = BuscaLugaresService.DetectarEndereco(
            "Av. Presidente Vargas, 1000 - Centro");
        Assert.Equal("Avenida Presidente Vargas", abreviada!.Rua);

        Assert.Null(BuscaLugaresService.DetectarEndereco("Shopping Tijuca"));
        Assert.Null(BuscaLugaresService.DetectarEndereco("UVA Tijuca"));
    }

    [Fact]
    public void PlanoOsmUsaEstruturadaParaEnderecoEDuasConsultasParaSigla()
    {
        var endereco = BuscaLugaresService.PlanejarOsm("Rua Ibituruna, 108, Tijuca");
        Assert.Equal("108", endereco.NumeroBuscado);
        Assert.Contains("street=108%20Rua%20Ibituruna", endereco.Urls[0]);
        Assert.Contains("city=Rio%20de%20Janeiro", endereco.Urls[0]);
        Assert.False(endereco.ExecutarTodas);

        var sigla = BuscaLugaresService.PlanejarOsm("UVA Tijuca");
        Assert.True(sigla.ExecutarTodas);
        Assert.Equal(2, sigla.Urls.Count);
        Assert.Contains("Universidade%20Veiga%20de%20Almeida%2C%20Rio",
            sigla.Urls[0]);
        Assert.Contains("tijuca", sigla.Urls[1]);
    }

    [Fact]
    public void ConverterMarcaRuaComoEnderecoComNumeroAproximado()
    {
        var item = new BuscaLugaresService.ItemNominatim
        {
            Name = "Rua Ibituruna", Category = "highway", Type = "tertiary",
            Lat = "-22.9123", Lon = "-43.2323",
            Address = new()
            {
                Road = "Rua Ibituruna", Suburb = "Maracanã",
                City = "Rio de Janeiro"
            }
        };
        var lugar = BuscaLugaresService.Converter(item, "108");
        Assert.Equal("endereco", lugar.Tipo);
        Assert.Equal("Rua Ibituruna, 108", lugar.Nome);
        Assert.Contains("número aproximado", lugar.Detalhe);
        Assert.Contains("Maracanã", lugar.Detalhe);

        var universidade = BuscaLugaresService.Converter(
            new BuscaLugaresService.ItemNominatim
            {
                Name = "Universidade Veiga de Almeida",
                Category = "amenity", Type = "university",
                Lat = "-22.9123", Lon = "-43.2323",
                Address = new()
                {
                    Road = "Rua Jiquibá", Suburb = "Maracanã",
                    City = "Rio de Janeiro"
                }
            }, null);
        Assert.Equal("lugar", universidade.Tipo);
        Assert.Contains("Universidade", universidade.Detalhe);
        Assert.Contains("Rua Jiquibá", universidade.Detalhe);
    }

    [Fact]
    public void CombinarUvaTijucaAchaCampusCertoAntesDoDaBarra()
    {
        var resultado = BuscaLugaresService.Combinar("UVA Tijuca",
            [Lugar("Universidade Veiga de Almeida - Campus Tijuca",
                "poi", "base", detalhe: "Universidade")],
            [Lugar("Rua Conde de Bonfim - Tijuca", "parada", "base",
                -22.924, -43.228, "Parada")],
            [Lugar("Universidade Veiga de Almeida", "lugar", "osm",
                 -22.912, -43.232,
                 "Universidade · Rua Jiquibá · Maracanã · Rio de Janeiro"),
             Lugar("Universidade Veiga de Almeida - Campus Marapendi",
                 "lugar", "osm", -23.004, -43.352,
                 "Universidade · Avenida General Felicíssimo Cardoso · Barra da Tijuca · Rio de Janeiro"),
             Lugar("Beco Uva da Formiga", "rua", "osm",
                 -22.941, -43.242, "Tijuca · Rio de Janeiro")]);
        Assert.Equal("Universidade Veiga de Almeida - Campus Tijuca",
            resultado[0].Nome);
        var nomes = resultado.Select(x => x.Nome).ToArray();
        Assert.True(Array.IndexOf(nomes, "Universidade Veiga de Almeida")
            < Array.IndexOf(nomes,
                "Universidade Veiga de Almeida - Campus Marapendi"));
    }

    [Fact]
    public void CombinarEnderecoNaoFicaEscondidoAtrasDeParadas()
    {
        var paradas = Enumerable.Range(0, 12)
            .Select(i => Lugar($"Rua Conde de Bonfim - Tijuca {i}",
                "parada", "base", -22.92 - i * 0.001, -43.22, "Parada"))
            .ToArray();
        var resultado = BuscaLugaresService.Combinar(
            "Rua Conde de Bonfim, 1000, Tijuca", [], paradas,
            [Lugar("Rua Conde de Bonfim, 1000", "endereco", "osm",
                -22.924, -43.228, "número aproximado · Tijuca · Rio de Janeiro"),
             Lugar("Rua Conde de Bonfim", "rua", "osm",
                -22.927, -43.235, "Tijuca · Rio de Janeiro"),
             Lugar("Rua Conde de Bonfim", "rua", "osm",
                -22.938, -43.246, "Tijuca · Rio de Janeiro")]);
        Assert.Equal("endereco", resultado[0].Tipo);
        // Trechos da mesma rua no mesmo bairro sao um resultado so.
        Assert.Single(resultado, x => x.Tipo == "rua");
        Assert.True(resultado.Count <= BuscaLugaresService.LimiteResultados);
    }

    [Theory]
    [InlineData("Ônibus", "onibus")]
    [InlineData("BRT", "brt")]
    [InlineData("VLT", "vlt")]
    [InlineData("Metrô", "metro")]
    [InlineData("Trem", "trem")]
    [InlineData("Barcas", "barca")]
    public void ModalChaveReconheceOsSeisModais(string nome, string chave)
        => Assert.Equal(chave, RotaDiretaService.ModalChave(nome));

    [Fact]
    public void EsperaEVelocidadePorModalSaoHonestas()
    {
        Assert.True(RotaDiretaService.EsperaModal("barca")
            > RotaDiretaService.EsperaModal("metro"));
        Assert.True(RotaDiretaService.VelocidadeModal("metro")
            > RotaDiretaService.VelocidadeModal("onibus"));
    }

    [Fact]
    public void RecorteSimplificaPontosQuaseRetos()
    {
        var coordenadas = Enumerable.Range(0, 101)
            .Select(i => (-22.9 + i * 0.0001, -43.2)).ToArray();
        var recorte = RotaDiretaService.RecortarGeometria(coordenadas, 0, 1);
        Assert.NotNull(recorte);
        Assert.True(recorte!.Length <= 3);
    }

}
