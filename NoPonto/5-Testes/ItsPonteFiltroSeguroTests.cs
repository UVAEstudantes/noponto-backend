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
}
