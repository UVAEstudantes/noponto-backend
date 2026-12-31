using System.Text.Json;
using NoPonto.Application.EventosParada;
using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

public sealed class TrechosEtaTests
{
    // 12:00Z = 09:00 no Rio, faixa manha, dia util (segunda).
    private static readonly DateTimeOffset Agora = DateTimeOffset.Parse("2026-12-21T12:00:00Z");
    private static readonly Guid Sentido = Guid.NewGuid();
    private static readonly Guid Versao = Guid.NewGuid();
    private static readonly Guid[] Ocorrencias =
        [Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()];

    private static EtaShadowOptions Opcoes(bool captura = true, bool candidato = true) => new()
    {
        Enabled = true,
        LinhasAmostradas = ["838", "855", "884"],
        AmostraOutrasLinhasPercentual = 0,
        CapturaTrechos = captura,
        CandidatoTrechos = candidato
    };

    private static EventoViagem Passagem(Guid viagem, int ordem, DateTimeOffset cruzamento,
        string linha = "838", Guid? sentido = null, Guid? versao = null, int volta = 0) => new(
        $"passagem:{Guid.NewGuid():D}", "PassagemParada", viagem, "B58147", linha,
        sentido ?? Sentido, versao ?? Versao, cruzamento, Ocorrencias[ordem - 1],
        Guid.NewGuid(), ordem, ordem / 4.0, cruzamento, cruzamento.AddSeconds(30),
        Volta: volta);

    // Estrutura de 4 paradas a cada 1000 m, comprimento 4000 m.
    private static TrechosEtaService TrechosComEstrutura(EtaShadowOptions opcoes)
    {
        var trechos = new TrechosEtaService(opcoes);
        trechos.CarregarEstrutura([new EstruturaPadraoTrechos(Versao, 4000,
            Ocorrencias.Select((id, i) => new OcorrenciaEstruturaTrechos(
                id, i + 1, i / 4.0, i * 1000)).ToArray())]);
        return trechos;
    }

    private static EventoParadaDto Evento(DateTimeOffset estimada, int ordemAlvo,
        double progresso, string linha = "838", double? velocidadeKmh = null) => new(
        $"road:B58147:{Ocorrencias[ordemAlvo - 1]:D}", TiposEventoParada.Arrival,
        Guid.NewGuid(), linha, "onibus", "onibus", Sentido, Guid.NewGuid(), Versao,
        Guid.NewGuid(), Ocorrencias[ordemAlvo - 1], "B58147", null, null, "B58147",
        null, null, estimada, (long)(estimada - Agora).TotalSeconds,
        "PhysicalCausal", "estimativa_fisica", Agora, true,
        PosicaoNaRotaVeiculo: progresso,
        VelocidadeVeiculoKmh: velocidadeKmh,
        VelocidadeVeiculoConfiavel: velocidadeKmh.HasValue);

    [Fact]
    public void CapturaTrechoConsecutivoDaMesmaViagem()
    {
        var trechos = new TrechosEtaService(Opcoes());
        var viagem = Guid.NewGuid();
        trechos.ObservarPassagens([
            Passagem(viagem, 1, Agora),
            Passagem(viagem, 2, Agora.AddMinutes(3)),
            Passagem(viagem, 3, Agora.AddMinutes(7))]);
        var deltas = trechos.DrenarDeltas();
        Assert.Equal(2, deltas.Count);
        Assert.All(deltas, d =>
        {
            Assert.Equal("838", d.CodigoLinha);
            Assert.Equal("util", d.TipoDia);
            Assert.Equal("manha", d.Faixa);
            Assert.Equal(1, d.Contagem);
        });
        Assert.Equal(180, deltas.Single(d => d.OcorrenciaDestinoId == Ocorrencias[1]).SomaSegundos);
        Assert.Equal(240, deltas.Single(d => d.OcorrenciaDestinoId == Ocorrencias[2]).SomaSegundos);
        Assert.Equal(2, trechos.Estado().TrechosObservadosProcesso);
    }

    [Fact]
    public void TrechoNaoConsecutivoOuImplausivelNaoEntra()
    {
        var trechos = new TrechosEtaService(Opcoes());
        var viagem = Guid.NewGuid();
        trechos.ObservarPassagens([
            Passagem(viagem, 1, Agora),
            // Ordem pulada: identidade perdida no meio nao vira trecho.
            Passagem(viagem, 3, Agora.AddMinutes(5)),
            // Tempo absurdo para paradas consecutivas.
            Passagem(viagem, 4, Agora.AddMinutes(90))]);
        Assert.Empty(trechos.DrenarDeltas());
        Assert.Equal(2, trechos.Estado().TrechosDescartadosProcesso);

        // Troca de sentido e linha fora das piloto tambem nao entram.
        var outra = Guid.NewGuid();
        trechos.ObservarPassagens([
            Passagem(outra, 1, Agora),
            Passagem(outra, 2, Agora.AddMinutes(3), sentido: Guid.NewGuid())]);
        var fora = Guid.NewGuid();
        trechos.ObservarPassagens([
            Passagem(fora, 1, Agora, linha: "999"),
            Passagem(fora, 2, Agora.AddMinutes(3), linha: "999")]);
        Assert.Empty(trechos.DrenarDeltas());
    }

    [Fact]
    public void FlagsDesligadasNaoCapturamNemEstimam()
    {
        var opcoes = Opcoes(captura: false, candidato: false);
        var trechos = TrechosComEstrutura(opcoes);
        var viagem = Guid.NewGuid();
        trechos.ObservarPassagens([
            Passagem(viagem, 1, Agora), Passagem(viagem, 2, Agora.AddMinutes(3))]);
        Assert.Empty(trechos.DrenarDeltas());
        Assert.Null(trechos.Estimar(Evento(Agora.AddMinutes(10), 4, 0.1),
            Agora, "util", "manha"));
    }

    [Fact]
    public void CandidatoSemTabelaUsaVelocidadePadraoDe20Kmh()
    {
        var trechos = TrechosComEstrutura(Opcoes());
        // Veiculo no inicio, alvo na parada 4: 3000 m a 20 km/h = 540 s.
        var estimativa = trechos.Estimar(Evento(Agora.AddMinutes(10), 4, 0),
            Agora, "util", "manha");
        Assert.NotNull(estimativa);
        Assert.Equal(540, (estimativa!.EstimadaPara - Agora).TotalSeconds, precision: 0);
        Assert.Equal(0, estimativa.FracaoDistanciaComTabela);
        Assert.Equal(3, estimativa.Trechos);
        Assert.Equal(0, estimativa.TrechosComTabela);
    }

    [Fact]
    public void CandidatoUsaTabelaAposContagemMinima()
    {
        var opcoes = Opcoes();
        var trechos = TrechosComEstrutura(opcoes);
        // Trecho 1->2 com 3 observacoes de 600 s (congestionado): sai do
        // fallback. Os demais seguem a 20 km/h.
        for (var i = 0; i < 3; i++)
        {
            var viagem = Guid.NewGuid();
            trechos.ObservarPassagens([
                Passagem(viagem, 1, Agora.AddHours(i)),
                Passagem(viagem, 2, Agora.AddHours(i).AddMinutes(10))]);
        }
        var estimativa = trechos.Estimar(Evento(Agora.AddMinutes(20), 4, 0),
            Agora, "util", "manha");
        Assert.NotNull(estimativa);
        // 600 s do trecho tabelado + 2000 m a 20 km/h (360 s).
        Assert.Equal(960, (estimativa!.EstimadaPara - Agora).TotalSeconds, precision: 0);
        Assert.Equal(1, estimativa.TrechosComTabela);
        Assert.Equal(1.0 / 3, estimativa.FracaoDistanciaComTabela, precision: 3);
    }

    [Fact]
    public void CandidatoPontuaNasMesmasPrevisoesEDia()
    {
        var opcoes = Opcoes();
        var trechos = TrechosComEstrutura(opcoes);
        var servico = new EtaShadowService(opcoes, trechos);
        // Previsao atual de 12 min (horizonte 10-20, vies entra), candidato
        // de 9 min pelo fallback. Cruzamento real aos 10 min.
        servico.Capturar([Evento(Agora.AddMinutes(12), 4, 0)], Agora);
        servico.Fechar([Passagem(Guid.NewGuid(), 4, Agora.AddMinutes(10))]);

        var celulas = servico.Drenar();
        var atual = celulas.Single(c => c.Metodo == "atual");
        var candidato = celulas.Single(c => c.Metodo == "candidato_trechos");
        var vies = celulas.Single(c => c.Metodo == "vies_longe");
        Assert.Equal(-120, atual.SomaErroSegundos);
        Assert.Equal(60, candidato.SomaErroSegundos);
        // Vies: 12 min * 0,85 = 10,2 min, erro de -12 s.
        Assert.Equal(-12, vies.SomaErroSegundos, precision: 0);
        Assert.Equal(1, candidato.Fechadas);
        Assert.Equal(1, candidato.Acerto2Min);

        var dia = servico.DrenarCandidatoDia();
        Assert.Equal(3, dia.Count);
        Assert.All(dia, d => Assert.Equal(new DateOnly(2026, 12, 21), d.Dia));
        var diaCandidato = dia.Single(d => d.Metodo == "candidato_trechos");
        Assert.Equal(1, diaCandidato.Capturadas);
        Assert.Equal(1, diaCandidato.Fallback);
        Assert.Equal(0, diaCandidato.ComTabela);
        Assert.Equal(1, dia.Single(d => d.Metodo == "atual").Fechadas);
    }

    [Fact]
    public void CandidatoExpiraSemDesfechoEViesSoNoHorizonteLongo()
    {
        var opcoes = Opcoes();
        var trechos = TrechosComEstrutura(opcoes);
        var servico = new EtaShadowService(opcoes, trechos);
        // Horizonte curto: vies nao pontua.
        servico.Capturar([Evento(Agora.AddMinutes(4), 4, 0)], Agora);
        Assert.Equal(1, servico.Expirar(Agora.AddMinutes(15)));
        var celulas = servico.Drenar();
        Assert.Equal(1, celulas.Single(c => c.Metodo == "candidato_trechos").SemDesfecho);
        Assert.DoesNotContain(celulas, c => c.Metodo == "vies_longe");
        var dia = servico.DrenarCandidatoDia();
        Assert.Equal(1, dia.Single(d => d.Metodo == "atual").SemDesfecho);
    }

    [Fact]
    public void SemEstruturaPrevisaoSegueSemCandidato()
    {
        var opcoes = Opcoes();
        var trechos = new TrechosEtaService(opcoes);
        var servico = new EtaShadowService(opcoes, trechos);
        servico.Capturar([Evento(Agora.AddMinutes(12), 4, 0)], Agora);
        var celulas = servico.Drenar();
        Assert.Single(celulas);
        Assert.Equal("atual", celulas[0].Metodo);
        Assert.Equal(1, trechos.Estado().EstimativasSemEstruturaProcesso);
    }

    [Fact]
    public void ProgressoDoVeiculoNaoVaiParaOJsonPublico()
    {
        var json = JsonSerializer.Serialize(Evento(Agora.AddMinutes(10), 4, 0.25),
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.DoesNotContain("posicaoNaRotaVeiculo", json);
        Assert.Contains("estimatedAt", json);
    }

    [Fact]
    public void HibridoPertoPesaVelocidadeELongePesaTabela()
    {
        // Perto: candidato 120 s, velocidade daria 60 s, peso 0,8 -> 72 s.
        var perto = TrechosEtaService.EstimarHibrido(
            Evento(Agora.AddMinutes(2), 4, 0, velocidadeKmh: 36),
            new EstimativaCandidatoTrechos(Agora.AddSeconds(120), 1, 1, 1, 600, 120),
            Agora);
        Assert.Equal(72, (perto!.Value - Agora).TotalSeconds, precision: 0);
        // Longe: candidato 1200 s, velocidade daria 600 s, peso 0,2 -> 1080 s.
        var longe = TrechosEtaService.EstimarHibrido(
            Evento(Agora.AddMinutes(20), 4, 0, velocidadeKmh: 36),
            new EstimativaCandidatoTrechos(Agora.AddSeconds(1200), 1, 3, 3, 6000, 1200),
            Agora);
        Assert.Equal(1080, (longe!.Value - Agora).TotalSeconds, precision: 0);
        // Sem velocidade confiavel nao ha hibrido.
        Assert.Null(TrechosEtaService.EstimarHibrido(
            Evento(Agora.AddMinutes(2), 4, 0),
            new EstimativaCandidatoTrechos(Agora.AddSeconds(120), 1, 1, 1, 600, 120),
            Agora));
    }

    [Fact]
    public void PareadoFechaTresMetodosNaMesmaPrevisao()
    {
        var opcoes = Opcoes();
        var trechos = TrechosComEstrutura(opcoes);
        var servico = new EtaShadowService(opcoes, trechos);
        // Atual promete 10 min; candidato sem tabela: 3000 m a 20 km/h = 9 min;
        // hibrido com 24 km/h mistura e fica entre os dois.
        servico.Capturar([Evento(Agora.AddMinutes(10), 4, 0, velocidadeKmh: 24)], Agora);
        var viagem = Guid.NewGuid();
        servico.Fechar([Passagem(viagem, 4, Agora.AddMinutes(9))]);
        var pareado = Assert.Single(servico.DrenarPareado());
        Assert.Equal(1, pareado.Capturadas);
        Assert.Equal(1, pareado.Comparacoes);
        Assert.Equal(0, pareado.SemDesfecho);
        Assert.Equal(-60, pareado.SomaErroAtual);
        Assert.Equal(0, pareado.SomaErroCandidato, precision: 0);
        Assert.True(pareado.SomaAbsHibrido < pareado.SomaAbsAtual);
        Assert.Equal(1, pareado.VitoriasCandidato);
        Assert.Equal(0, pareado.VitoriasAtual + pareado.VitoriasHibrido);
        var celulas = servico.Drenar();
        Assert.Equal(1, celulas.Single(c => c.Metodo == "hibrido").Fechadas);
    }

    [Fact]
    public void PareadoExpiraSemDesfecho()
    {
        var opcoes = Opcoes();
        var trechos = TrechosComEstrutura(opcoes);
        var servico = new EtaShadowService(opcoes, trechos);
        servico.Capturar([Evento(Agora.AddMinutes(10), 4, 0, velocidadeKmh: 36)], Agora);
        Assert.Equal(1, servico.Expirar(Agora.AddMinutes(21)));
        var pareado = Assert.Single(servico.DrenarPareado());
        Assert.Equal(1, pareado.SemDesfecho);
        Assert.Equal(0, pareado.Comparacoes);
    }
}
