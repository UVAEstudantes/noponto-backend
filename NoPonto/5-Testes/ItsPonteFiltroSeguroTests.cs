using NoPonto.API.Controllers;
using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

// Filtro seguro da ponte ITS: cada criterio recusando sozinho e o caso
// completo entrando no subgrupo. Puro, sem rede nem banco.
public sealed class ItsPonteFiltroSeguroTests
{
    private static readonly DateTimeOffset Agora =
        DateTimeOffset.Parse("2026-12-24T12:00:00Z");

    private static ItsPonteCandidata Candidata(
        string linha = "884", string? servico = "884",
        string? direction = "ida", bool sentidoConhecido = true,
        string? sentidoIts = "ida", double? progresso = 0.40,
        double latIts = -22.9010, int gpsItsSegundos = 60,
        int agoraSegundos = 80) => new(
        linha, servico, direction, sentidoConhecido, sentidoIts, progresso,
        -22.9000, -43.2000, Agora,
        latIts, -43.2000, Agora.AddSeconds(gpsItsSegundos),
        Agora.AddSeconds(agoraSegundos));

    [Fact]
    public void MesmaLinhaMesmoSentidoAvancandoEGpsNovoEntra()
    {
        Assert.Equal(ItsPonteRecusa.Nenhuma,
            ItsPonteFiltroSeguro.Avaliar(Candidata()));
    }

    [Fact]
    public void LinhaDivergenteOuAusenteRecusa()
    {
        Assert.Equal(ItsPonteRecusa.Linha,
            ItsPonteFiltroSeguro.Avaliar(Candidata(servico: "999")));
        Assert.Equal(ItsPonteRecusa.Linha,
            ItsPonteFiltroSeguro.Avaliar(Candidata(servico: null)));
    }

    [Fact]
    public void SentidoDivergenteAusenteOuAnteriorDesconhecidoRecusa()
    {
        Assert.Equal(ItsPonteRecusa.Sentido,
            ItsPonteFiltroSeguro.Avaliar(Candidata(sentidoIts: "volta")));
        Assert.Equal(ItsPonteRecusa.Sentido,
            ItsPonteFiltroSeguro.Avaliar(Candidata(sentidoIts: null)));
        Assert.Equal(ItsPonteRecusa.Sentido,
            ItsPonteFiltroSeguro.Avaliar(Candidata(direction: null)));
        Assert.Equal(ItsPonteRecusa.Sentido,
            ItsPonteFiltroSeguro.Avaliar(
                Candidata(sentidoConhecido: false)));
    }

    [Fact]
    public void ProgressoDesconhecidoNoFimParadoOuSaltoRecusa()
    {
        Assert.Equal(ItsPonteRecusa.Progresso,
            ItsPonteFiltroSeguro.Avaliar(Candidata(progresso: null)));
        // Perto do terminal o sentido pode virar: fora do subgrupo.
        Assert.Equal(ItsPonteRecusa.Progresso,
            ItsPonteFiltroSeguro.Avaliar(Candidata(progresso: 0.97)));
        // Parado na mesma posicao nao e avanco.
        Assert.Equal(ItsPonteRecusa.Progresso,
            ItsPonteFiltroSeguro.Avaliar(Candidata(latIts: -22.9000)));
        // Salto de ~5,5 km em 60s nao e deslocamento coerente.
        Assert.Equal(ItsPonteRecusa.Progresso,
            ItsPonteFiltroSeguro.Avaliar(Candidata(latIts: -22.9500)));
        // GPS da ITS nao mais novo que o ultimo do GTFS nao prova avanco.
        Assert.Equal(ItsPonteRecusa.Progresso,
            ItsPonteFiltroSeguro.Avaliar(Candidata(gpsItsSegundos: 0)));
    }

    [Fact]
    public void GpsComMaisDe60sOuFuturoRecusa()
    {
        // Util aceita ate 90s; o subgrupo seguro exige ate 60s.
        Assert.Equal(ItsPonteRecusa.Gps,
            ItsPonteFiltroSeguro.Avaliar(
                Candidata(gpsItsSegundos: 10, agoraSegundos: 80)));
        Assert.Equal(ItsPonteRecusa.Gps,
            ItsPonteFiltroSeguro.Avaliar(
                Candidata(gpsItsSegundos: 100, agoraSegundos: 80)));
    }

    [Fact]
    public void DtoSegueContratoDoPainelComPercentuais()
    {
        // Contrato adm PR #49: total/acertou/divergiu/semRetorno/
        // outroSentido/outraLinha/progressoRegressivo/erradaDistancia e
        // percentuais derivados dos mesmos contadores.
        var dto = ItsPonteSeguraDto.De(new ItsPonteSeguraEstado(
            Avaliadas: 10, Seguras: 6, RecusadaLinha: 0,
            RecusadaSentido: 2, RecusadaProgresso: 1, RecusadaGps: 1,
            Pendentes: 0, Correta: 4, Errada: 1, ErradaLinha: 0,
            ErradaSentido: 1, ErradaProgresso: 0, ErradaDistancia: 0,
            SemRetorno: 1));
        Assert.Equal(6, dto.Total);
        Assert.Equal(4, dto.Acertou);
        Assert.Equal(1, dto.Divergiu);
        Assert.Equal(1, dto.SemRetorno);
        Assert.Equal(1, dto.OutroSentido);
        Assert.Equal(0, dto.OutraLinha);
        Assert.Equal(0, dto.ProgressoRegressivo);
        Assert.Equal(0, dto.ErradaDistancia);
        Assert.Equal(6, dto.Desfechos);
        Assert.Equal(0, dto.Pendentes);
        Assert.Equal(20, dto.DivergenciaPercentual);
        Assert.Equal(16.67, dto.SemRetornoPercentual);
        Assert.Equal(60, dto.CoberturaPercentual);
        // Sem base, percentual nulo em vez de zero enganoso.
        var vazio = ItsPonteSeguraDto.De(new ItsPonteSeguraEstado(
            0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0));
        Assert.Null(vazio.DivergenciaPercentual);
        Assert.Null(vazio.SemRetornoPercentual);
        Assert.Null(vazio.CoberturaPercentual);
    }
}

public sealed class ItsPonteSeguraDtoReconciliacaoTests
{
    [Fact]
    public void EntradasFechamComDesfechosEPendentes()
    {
        // Caso real de 2026-12-24: 10 entraram, 8 fecharam, 2 aguardam.
        // Sem retorno e sobre os 8 desfechos, nao sobre as 10 entradas;
        // pendente derivado fecha a conta tambem no acumulado, onde o
        // medidor instantaneo vem zerado.
        var dto = ItsPonteSeguraDto.Criar(
            avaliadas: 40, seguras: 10, recusadaLinha: 10,
            recusadaSentido: 10, recusadaProgresso: 5, recusadaGps: 5,
            pendentes: 0, correta: 6, errada: 1, erradaLinha: 0,
            erradaSentido: 1, erradaProgresso: 0, erradaDistancia: 0,
            semRetorno: 1);
        Assert.Equal(10, dto.Total);
        Assert.Equal(8, dto.Desfechos);
        Assert.Equal(2, dto.Pendentes);
        Assert.Equal(dto.Total, dto.Desfechos + dto.Pendentes);
        Assert.Equal(14.29, dto.DivergenciaPercentual);
        Assert.Equal(12.5, dto.SemRetornoPercentual);
        Assert.Equal(25, dto.CoberturaPercentual);
    }
}
