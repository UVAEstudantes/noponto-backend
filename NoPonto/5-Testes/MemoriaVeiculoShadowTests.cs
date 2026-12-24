using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

public sealed class MemoriaVeiculoShadowTests
{
    private static readonly DateTimeOffset Agora = DateTimeOffset.Parse("2026-12-21T12:00:00Z");
    private static readonly Guid SentidoA = Guid.NewGuid();
    private static readonly Guid SentidoB = Guid.NewGuid();

    private static MemoriaVeiculoShadowService Servico(int maxVeiculos = 5000) =>
        new(new MemoriaVeiculoOptions { Enabled = true, MaxVeiculos = maxVeiculos });

    private static PosicaoVeiculoDto Posicao(Guid? sentido, string veiculo = "B58147",
        string linha = "838", string fonte = "GTFSRT_BUS", DateTimeOffset? gps = null,
        double? progresso = null) => new()
    {
        Ordem = veiculo,
        CodigoLinha = linha,
        SentidoId = sentido,
        TimestampGps = gps ?? Agora,
        TimestampServidor = Agora,
        ProvedorFonte = fonte,
        ModalFonte = "onibus",
        PosicaoNaRota = progresso,
    };

    [Fact]
    public void DesligadaNaoObservaNada()
    {
        var servico = new MemoriaVeiculoShadowService(new MemoriaVeiculoOptions());
        servico.ObservarCiclo([Posicao(SentidoA)], Agora);
        var estado = servico.Estado(Agora);
        Assert.False(estado.Ativo);
        Assert.Equal(0, estado.Veiculos);
        Assert.Equal(0, estado.CiclosObservados);
    }

    [Fact]
    public void ClassificaSumicoERetornos()
    {
        var servico = Servico();
        servico.ObservarCiclo([Posicao(SentidoA)], Agora);
        servico.ObservarCiclo([], Agora.AddSeconds(15));
        servico.ObservarCiclo([Posicao(null)], Agora.AddSeconds(30));
        servico.ObservarCiclo([], Agora.AddSeconds(45));
        servico.ObservarCiclo([Posicao(SentidoB)], Agora.AddSeconds(60));
        servico.ObservarCiclo([], Agora.AddSeconds(75));
        servico.ObservarCiclo([Posicao(SentidoB)], Agora.AddSeconds(90));
        var estado = servico.Estado(Agora.AddSeconds(90));
        Assert.Equal(3, estado.SumiuDaFonte);
        Assert.Equal(1, estado.VoltouSemSentido);
        Assert.Equal(1, estado.VoltouOutroSentido);
        Assert.Equal(1, estado.Recuperados);
    }

    [Fact]
    public void ForaDeOrdemNaoRegrideEstado()
    {
        var servico = Servico();
        servico.ObservarCiclo([Posicao(SentidoA, gps: Agora.AddMinutes(2))], Agora);
        servico.ObservarCiclo([Posicao(SentidoB, gps: Agora)], Agora.AddSeconds(15));
        var estado = servico.Estado(Agora.AddSeconds(15));
        Assert.Equal(1, estado.ForaDeOrdemIgnoradas);
        Assert.Equal(0, estado.ConflitosEntreFontes);
        Assert.Equal(1, estado.Confirmados);
    }

    [Fact]
    public void ConflitoEntreFontesEhContado()
    {
        var servico = Servico();
        servico.ObservarCiclo([Posicao(SentidoA, fonte: "GTFSRT_BUS")], Agora);
        servico.ObservarCiclo(
            [Posicao(SentidoB, fonte: "ITS_CURRENT", gps: Agora.AddSeconds(15))],
            Agora.AddSeconds(15));
        Assert.Equal(1, servico.Estado(Agora.AddSeconds(15)).ConflitosEntreFontes);
    }

    [Fact]
    public void TetoRecusaVeiculoNovoEContaOverflow()
    {
        var servico = Servico(maxVeiculos: 100);
        var posicoes = Enumerable.Range(0, 101)
            .Select(i => Posicao(SentidoA, veiculo: $"B{i:00000}")).ToArray();
        servico.ObservarCiclo(posicoes, Agora);
        var estado = servico.Estado(Agora);
        Assert.Equal(100, estado.Veiculos);
        Assert.Equal(1, estado.DescartesOverflow);
    }

    [Fact]
    public void EpisodioExpiraPorIdadeECampoViraHerdado()
    {
        var servico = Servico();
        servico.ObservarCiclo([Posicao(SentidoA)], Agora);
        var herdado = servico.Estado(Agora.AddMinutes(5));
        Assert.Equal(0, herdado.Confirmados);
        Assert.Equal(1, herdado.Herdados);
        servico.ObservarCiclo([], Agora.AddMinutes(31));
        var estado = servico.Estado(Agora.AddMinutes(31));
        Assert.Equal(0, estado.Veiculos);
        Assert.Equal(1, estado.EpisodiosExpirados);
    }

    [Fact]
    public void FunilPresencaHerancaETerminalSaoSoMetricas()
    {
        var servico = Servico();
        servico.ObservarPresencaBruta([Posicao(SentidoA)], Agora);
        servico.ObservarFunil(new ContinuidadeFunil(10, 9, 1, 2, 1, 4, 1));
        servico.ObservarCiclo([Posicao(SentidoA, progresso: 0.99),
            Posicao(SentidoA, veiculo: "B58148")], Agora);
        servico.ObservarCiclo([Posicao(null, veiculo: "B58148", gps: Agora.AddSeconds(60))],
            Agora.AddSeconds(60));
        servico.ObservarCiclo([Posicao(SentidoB, gps: Agora.AddSeconds(120)),
            Posicao(SentidoB, veiculo: "B58148", gps: Agora.AddSeconds(120))],
            Agora.AddSeconds(120));
        var estado = servico.Estado(Agora.AddSeconds(120));
        Assert.Equal(10, estado.Funil!.EntradaBruta);
        Assert.Equal(1, estado.PresencaBrutaVeiculos);
        Assert.Equal(1, estado.Ausentes61a120s);
        Assert.Equal(1, estado.TerminalCandidatos);
        Assert.Equal(1, estado.TerminalRetornosOutroSentido);
        Assert.Equal(1, estado.HerancaSimulada180s);
        Assert.Equal(1, estado.HerancaDivergiu);
    }

    [Fact]
    public void OpcoesInvalidasDesligam()
    {
        var servico = new MemoriaVeiculoShadowService(
            new MemoriaVeiculoOptions { Enabled = true, MaxVeiculos = 1 });
        Assert.False(servico.Ativo);
        servico.ObservarCiclo([Posicao(SentidoA)], Agora);
        Assert.Equal(0, servico.Estado(Agora).Veiculos);
    }
}
