using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;
using Xunit;

namespace NoPonto.Tests;

/// <summary>Equivalência da transição em memória com a semântica do SQL
/// de OcorrenciaParadaRepository, sem banco.</summary>
public sealed class CacheEstruturaViagemTests
{
    private static readonly Guid Versao = Guid.NewGuid();
    private static OcorrenciaParada O(int ordem, double p) =>
        new(Guid.NewGuid(), Versao, Guid.NewGuid(), ordem, p);
    private static OcorrenciaParada[] Sequencia() =>
        [O(1, .1), O(2, .3), O(3, .5), O(4, .9)];

    [Fact]
    public void Baseline_IncorporaAtePosicaoAnterior_SemUltrapassadas()
    {
        var seq = Sequencia();
        var r = TransicaoParadasMemoria.Calcular(seq, .5, .5, Guid.Empty, 0, true, false, 0);
        Assert.Equal(ViagemObservadaStatus.Updated, r.Status);
        Assert.Equal(seq[2].Id, r.UltimaId);
        Assert.Equal(3, r.UltimaOrdem);
        Assert.Empty(r.Ultrapassadas);
        Assert.Equal(seq[3].Id, r.Proxima!.Id);
        Assert.Equal(seq[3].Id, r.Terminal!.Id);
    }

    [Fact]
    public void Avanco_CruzaEntreAnteriorEAtual()
    {
        var seq = Sequencia();
        var r = TransicaoParadasMemoria.Calcular(seq, .3, .9, seq[1].Id, 2, false, false, 0);
        Assert.Equal([seq[2].Id, seq[3].Id], r.Ultrapassadas.Select(o => o.Id));
        Assert.Equal(4, r.UltimaOrdem);
        Assert.Null(r.Proxima);
    }

    [Fact]
    public void RegressaoLinear_NaoCruzaNemReabreCursor()
    {
        var seq = Sequencia();
        var r = TransicaoParadasMemoria.Calcular(seq, .9, .3, seq[3].Id, 4, false, false, 0);
        Assert.Empty(r.Ultrapassadas);
        Assert.Equal(4, r.UltimaOrdem);
    }

    [Fact]
    public void WrapCircular_CruzaFimEInicioComVolta()
    {
        var seq = Sequencia();
        var r = TransicaoParadasMemoria.Calcular(seq, .8, .2, seq[2].Id, 3, false, true, 1);
        Assert.True(r.HouveWrap);
        Assert.Equal(2, r.Volta);
        Assert.Equal([seq[3].Id, seq[0].Id], r.Ultrapassadas.Select(o => o.Id));
        Assert.Equal([1, 2], r.Ultrapassadas.Select(o => o.Volta));
        Assert.Equal(1, r.UltimaOrdem);
        Assert.Equal(seq[1].Id, r.Proxima!.Id);
    }

    [Fact]
    public void SequenciaInvalida_EUltimaEstrangeira()
    {
        var duplicada = new[] { O(1, .1), O(1, .2) };
        Assert.Equal(ViagemObservadaStatus.InvalidSequence,
            TransicaoParadasMemoria.Calcular(duplicada, .1, .2, Guid.Empty, 0, true, false, 0).Status);
        var seq = Sequencia();
        Assert.Equal(ViagemObservadaStatus.OccurrenceNotFromItinerary,
            TransicaoParadasMemoria.Calcular(seq, .1, .2, Guid.NewGuid(), 1, false, false, 0).Status);
        Assert.Equal(ViagemObservadaStatus.InvalidSequence,
            TransicaoParadasMemoria.Calcular(seq, .1, .2, seq[0].Id, 2, false, false, 0).Status);
    }

    [Fact]
    public void Cache_RespeitaTetoComExpulsaoFifo()
    {
        var cache = new CachePadraoVersao<int>(2);
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid();
        cache.Guardar(a, 1); cache.Guardar(b, 2); cache.Guardar(c, 3);
        Assert.False(cache.TentarObter(a, out _));
        Assert.True(cache.TentarObter(c, out var valor));
        Assert.Equal(3, valor);
    }
}
