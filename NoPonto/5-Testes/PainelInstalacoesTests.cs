using NoPonto.Application.Avisos;
using NoPonto.Application.Painel;
using Xunit;

namespace NoPonto.Tests;

public sealed class PainelInstalacoesTests
{
    private static readonly DateTimeOffset Agora =
        new(2026, 12, 20, 15, 0, 0, TimeSpan.Zero);

    private static AvisosPushToken Proprio(
        string plataforma, string versao, DateTimeOffset atualizadoEm) => new(
        Guid.Empty, "criptografado", Guid.NewGuid().ToString("N"),
        Confirmado: true, Proprio: true,
        Plataforma: plataforma, VersaoApp: versao, AtualizadoEm: atualizadoEm);

    private static AvisosPushToken Radar(bool confirmado) => new(
        Guid.NewGuid(), "criptografado", Guid.NewGuid().ToString("N"), confirmado);

    [Fact]
    public void AgregaPropriosRadarConfirmadosEAtualizacoes()
    {
        var tokens = new[]
        {
            Proprio("android", "1.7.28-beta", Agora.AddHours(-2)),
            Proprio("android", "1.7.27-beta", Agora.AddDays(-3)),
            Proprio("ios", "1.7.28-beta", Agora.AddDays(-30)),
            Radar(confirmado: true),
            Radar(confirmado: false),
        };

        var foto = PainelInstalacoes.Agregar(tokens, Agora);
        Assert.Equal(Agora, foto.GeradoEm);
        Assert.Equal(5, foto.Total);
        Assert.Equal(4, foto.Confirmados);
        Assert.Equal(3, foto.Proprios);
        Assert.Equal(2, foto.Radar);
        Assert.Equal(1, foto.Atualizados24h);
        Assert.Equal(2, foto.Atualizados7d);
        Assert.Equal(
            [new ChaveTotalDto("android", 2), new ChaveTotalDto("não informado", 2),
             new ChaveTotalDto("ios", 1)],
            foto.PorPlataforma);
        Assert.Equal(
            [new ChaveTotalDto("1.7.28-beta", 2), new ChaveTotalDto("não informado", 2),
             new ChaveTotalDto("1.7.27-beta", 1)],
            foto.PorVersao);
    }

    [Fact]
    public void SemTokensDevolveZerosEListasVazias()
    {
        var foto = PainelInstalacoes.Agregar([], Agora);
        Assert.Equal(0, foto.Total);
        Assert.Empty(foto.PorPlataforma);
        Assert.Empty(foto.PorVersao);
    }
}
