using NoPonto.Application.Painel;
using Xunit;

namespace NoPonto.Tests;

public sealed class PainelReportesTests
{
    // 20/12/2026 15:00 no Rio (UTC-3).
    private static readonly DateTimeOffset Agora =
        new(2026, 12, 20, 18, 0, 0, TimeSpan.Zero);

    private static ReporteResumo Reporte(
        string tipo, string estado, DateTimeOffset criadoEm,
        DateTimeOffset? respondidoEm = null,
        string? plataforma = "android", string? versao = "1.7.28-beta") =>
        new(tipo, estado, plataforma, versao, criadoEm, respondidoEm);

    [Fact]
    public void AgregaJanelaEstadosTiposETempoDeResposta()
    {
        var reportes = new[]
        {
            Reporte("problema", "novo", Agora.AddHours(-2)),
            Reporte("sugestão", "lido", Agora.AddDays(-1)),
            Reporte("outro", "resolvido", Agora.AddDays(-2),
                Agora.AddDays(-2).AddHours(12)),
            Reporte("Problema", "resolvido", Agora.AddDays(-3),
                Agora.AddDays(-3).AddHours(24), plataforma: null, versao: null),
            // Fora da janela de 7 dias.
            Reporte("problema", "novo", Agora.AddDays(-30)),
        };

        var foto = PainelReportes.Agregar(reportes, dias: 7, Agora);
        Assert.Equal(7, foto.Dias);
        Assert.Equal(4, foto.Total);
        Assert.Equal(1, foto.Novos);
        Assert.Equal(1, foto.Lidos);
        Assert.Equal(2, foto.Resolvidos);
        Assert.Equal(2, foto.Respondidos);
        Assert.Equal(18, foto.TempoRespostaMedioHoras);
        Assert.Equal(
            [new ChaveTotalDto("problema", 2), new ChaveTotalDto("sugestao", 1),
             new ChaveTotalDto("pergunta", 0),
             new ChaveTotalDto("linha_faltando", 0),
             new ChaveTotalDto("outro", 1)],
            foto.PorTipo);
        Assert.Equal(
            [new ChaveTotalDto("novo", 1), new ChaveTotalDto("lido", 1),
             new ChaveTotalDto("resolvido", 2)],
            foto.PorEstado);
        Assert.Equal(
            [new ChaveTotalDto("android", 3), new ChaveTotalDto("não informado", 1)],
            foto.PorPlataforma);
        Assert.Equal(7, foto.PorDia.Count);
        Assert.Equal("2026-12-14", foto.PorDia[0].Dia);
        Assert.Equal("2026-12-20", foto.PorDia[^1].Dia);
        Assert.Equal(1, foto.PorDia[^1].Total);
        Assert.Equal(1, foto.PorDia[^1].Problema);
        Assert.Equal(0, foto.PorDia[0].Total);
    }

    [Fact]
    public void DiaSegueFusoDoRioENaoUtc()
    {
        // 21/12 01:30 UTC ainda e 20/12 22:30 no Rio.
        var agora = new DateTimeOffset(2026, 12, 21, 1, 30, 0, TimeSpan.Zero);
        var reportes = new[]
        {
            Reporte("problema", "novo",
                new DateTimeOffset(2026, 12, 21, 0, 30, 0, TimeSpan.Zero)),
        };

        var foto = PainelReportes.Agregar(reportes, dias: 7, agora);
        Assert.Equal("2026-12-20", foto.PorDia[^1].Dia);
        Assert.Equal(1, foto.PorDia[^1].Total);
    }

    [Fact]
    public void DiasClampaEntre7E90ESemRespostaTempoNulo()
    {
        var foto = PainelReportes.Agregar([], dias: 1, Agora);
        Assert.Equal(7, foto.Dias);
        Assert.Equal(7, foto.PorDia.Count);
        Assert.Null(foto.TempoRespostaMedioHoras);
        Assert.Equal(90, PainelReportes.Agregar([], dias: 365, Agora).Dias);
    }
}
