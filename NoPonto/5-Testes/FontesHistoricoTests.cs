using Microsoft.Extensions.Options;
using NoPonto.Application.GPS;
using NoPonto.Application.Health;
using Xunit;

namespace NoPonto.Tests;

public sealed class FontesHistoricoTests
{
    private sealed class Relogio : TimeProvider
    {
        public DateTimeOffset Agora = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Agora;
        public void Avancar(TimeSpan tempo) => Agora += tempo;
    }

    private static (Relogio Relogio, TransportSourceHealth Health,
        FontesHistoricoService Historico) Fixture()
    {
        var relogio = new Relogio();
        var health = new TransportSourceHealth(
            relogio, Options.Create(new HealthStatusOptions()));
        return (relogio, health, new FontesHistoricoService(health, relogio));
    }

    [Fact]
    public void AmostraFotoAtualComTodasAsFontes()
    {
        var (relogio, health, historico) = Fixture();
        health.Record(TransportFeed.Sppo, StatusFonteGps.Sucesso,
            relogio.Agora.AddSeconds(-30));
        health.Record(TransportFeed.Brt, StatusFonteGps.Sucesso, relogio.Agora);
        historico.Coletar();

        var foto = historico.Consultar(24);
        Assert.Equal(24, foto.Horas);
        Assert.Equal(relogio.Agora.AddHours(-24), foto.Desde);
        var amostra = Assert.Single(foto.Amostras);
        Assert.Equal(relogio.Agora, amostra.Em);
        Assert.Equal("healthy", amostra.Fontes.Sppo.Status);
        Assert.Equal(30, amostra.Fontes.Sppo.IdadeDadoSegundos);
        Assert.Equal("healthy", amostra.Fontes.Brt.Status);
        Assert.Equal("unknown", amostra.Fontes.Trem.Status);
        Assert.Equal("unknown", amostra.Fontes.Its.Status);
        Assert.Equal("unknown", amostra.Fontes.GtfsRt.Status);
        Assert.Empty(foto.Transicoes);
    }

    [Fact]
    public void TransicaoDerivaDaMudancaDeStatusEntreAmostras()
    {
        var (relogio, health, historico) = Fixture();
        health.Record(TransportFeed.Sppo, StatusFonteGps.Sucesso, relogio.Agora);
        historico.Coletar();
        relogio.Avancar(TimeSpan.FromMinutes(1));
        health.Record(TransportFeed.Sppo, StatusFonteGps.Falha,
            failureReason: "timeout");
        historico.Coletar();
        relogio.Avancar(TimeSpan.FromMinutes(1));
        health.Record(TransportFeed.Sppo, StatusFonteGps.Sucesso, relogio.Agora);
        historico.Coletar();

        var foto = historico.Consultar(24);
        Assert.Equal(3, foto.Amostras.Count);
        Assert.Equal(2, foto.Transicoes.Count);
        var queda = foto.Transicoes[0];
        Assert.Equal("sppo", queda.Fonte);
        Assert.Equal("healthy", queda.De);
        Assert.Equal("degraded", queda.Para);
        Assert.Equal("collection_timeout", queda.Motivo);
        var volta = foto.Transicoes[1];
        Assert.Equal("degraded", volta.De);
        Assert.Equal("healthy", volta.Para);
        Assert.Null(volta.Motivo);
    }

    [Fact]
    public void JanelaClampaHorasEFiltraAmostrasAntigas()
    {
        var (relogio, health, historico) = Fixture();
        health.Record(TransportFeed.Sppo, StatusFonteGps.Sucesso, relogio.Agora);
        historico.Coletar();
        relogio.Avancar(TimeSpan.FromHours(3));
        health.Record(TransportFeed.Sppo, StatusFonteGps.Falha,
            failureReason: "timeout");
        historico.Coletar();

        var umaHora = historico.Consultar(0);
        Assert.Equal(1, umaHora.Horas);
        Assert.Single(umaHora.Amostras);
        // A transicao na borda da janela usa a amostra anterior como base.
        var transicao = Assert.Single(umaHora.Transicoes);
        Assert.Equal("healthy", transicao.De);
        Assert.Equal("degraded", transicao.Para);

        var teto = historico.Consultar(999);
        Assert.Equal(48, teto.Horas);
        Assert.Equal(2, teto.Amostras.Count);
    }

    [Fact]
    public void AnelDescartaAmostrasComMaisDe48Horas()
    {
        var (relogio, health, historico) = Fixture();
        health.Record(TransportFeed.Sppo, StatusFonteGps.Sucesso, relogio.Agora);
        historico.Coletar();
        relogio.Avancar(TimeSpan.FromHours(49));
        health.Record(TransportFeed.Sppo, StatusFonteGps.Sucesso, relogio.Agora);
        historico.Coletar();

        var foto = historico.Consultar(48);
        Assert.Single(foto.Amostras);
        Assert.Equal(relogio.Agora, foto.Amostras[0].Em);
    }
}
