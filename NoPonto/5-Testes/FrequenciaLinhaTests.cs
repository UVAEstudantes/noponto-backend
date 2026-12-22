using NoPonto.API.Controllers;
using NoPonto.Application.GPS;
using NoPonto.Data.Repositories;
using Xunit;

namespace NoPonto.Tests;

public sealed class FrequenciaLinhaTests
{
    // Segunda 2026-12-21 12:00Z = 09:00 no Rio, dia util.
    private static readonly DateTimeOffset Base =
        DateTimeOffset.Parse("2026-12-21T12:00:00Z");
    private static readonly Guid Sentido = Guid.NewGuid();
    private static readonly Guid Versao = Guid.NewGuid();

    private static EventoViagem Passagem(Guid viagem, double posicao,
        DateTimeOffset cruzamento, string linha = "838", Guid? versao = null,
        int volta = 0, string? eventId = null) => new(
        eventId ?? $"passagem:{viagem:D}:{posicao}:{volta}",
        "PassagemParada", viagem, "B58147", linha, Sentido, versao ?? Versao,
        cruzamento, Guid.NewGuid(), Guid.NewGuid(), 1, posicao, cruzamento,
        cruzamento.AddSeconds(20), Volta: volta);

    // Viagem que cruza o meio do tracado no horario dado.
    private static EventoViagem[] ViagemCruzando(DateTimeOffset cruzamento,
        string linha = "838", Guid? versao = null, int volta = 0)
    {
        var viagem = Guid.NewGuid();
        return
        [
            Passagem(viagem, 0.4, cruzamento.AddMinutes(-4), linha, versao, volta),
            Passagem(viagem, 0.55, cruzamento, linha, versao, volta)
        ];
    }

    [Fact]
    public void CruzamentoDoMeioContaPassagemEIntervalo()
    {
        var frequencia = new FrequenciaService(new FrequenciaOptions());
        frequencia.ObservarPassagens(ViagemCruzando(Base));
        frequencia.ObservarPassagens(ViagemCruzando(Base.AddMinutes(12)));
        frequencia.ObservarPassagens(ViagemCruzando(Base.AddMinutes(20)));

        var delta = Assert.Single(frequencia.DrenarDeltas());
        Assert.Equal("838", delta.CodigoLinha);
        Assert.Equal("util", delta.TipoDia);
        Assert.Equal(9, delta.Hora);
        Assert.Equal(new DateOnly(2026, 12, 21), delta.DataRio);
        Assert.Equal(3, delta.Passagens);
        Assert.Equal(2, delta.Intervalos);
        Assert.Equal(20 * 60, delta.SomaIntervalosSegundos);
        var estado = frequencia.Estado();
        Assert.True(estado.Ativo);
        Assert.Equal(3, estado.Cruzamentos);
        Assert.Equal(2, estado.IntervalosRegistrados);
    }

    [Fact]
    public void ViagemQueApareceDepoisDoMeioNaoInventaPassagem()
    {
        var frequencia = new FrequenciaService(new FrequenciaOptions());
        var viagem = Guid.NewGuid();
        frequencia.ObservarPassagens([
            Passagem(viagem, 0.8, Base),
            Passagem(viagem, 0.95, Base.AddMinutes(5))]);
        Assert.Empty(frequencia.DrenarDeltas());
        Assert.Equal(0, frequencia.Estado().Cruzamentos);
    }

    [Fact]
    public void VoltaNovaCruzaDeNovoNaCircular()
    {
        var frequencia = new FrequenciaService(new FrequenciaOptions());
        var viagem = Guid.NewGuid();
        frequencia.ObservarPassagens([
            Passagem(viagem, 0.4, Base, volta: 0),
            Passagem(viagem, 0.55, Base.AddMinutes(2), volta: 0),
            Passagem(viagem, 0.4, Base.AddMinutes(40), volta: 1),
            Passagem(viagem, 0.55, Base.AddMinutes(42), volta: 1)]);
        var delta = Assert.Single(frequencia.DrenarDeltas());
        Assert.Equal(2, delta.Passagens);
        Assert.Equal(1, delta.Intervalos);
        Assert.Equal(40 * 60, delta.SomaIntervalosSegundos);
    }

    [Fact]
    public void IntervaloImplausivelContaPassagemMasNaoIntervalo()
    {
        var frequencia = new FrequenciaService(new FrequenciaOptions());
        frequencia.ObservarPassagens(ViagemCruzando(Base));
        // Buraco de servico de 5h: passagem conta, intervalo nao.
        frequencia.ObservarPassagens(ViagemCruzando(Base.AddHours(5)));
        // Ruido de 5s depois: idem.
        frequencia.ObservarPassagens(
            ViagemCruzando(Base.AddHours(5).AddSeconds(5)));
        var deltas = frequencia.DrenarDeltas();
        Assert.Equal(3, deltas.Sum(d => d.Passagens));
        Assert.Equal(0, deltas.Sum(d => d.Intervalos));
        Assert.Equal(2, frequencia.Estado().Descartados);
    }

    [Fact]
    public void ForaDeOrdemNaoRegrideUltimoCruzamento()
    {
        var frequencia = new FrequenciaService(new FrequenciaOptions());
        frequencia.ObservarPassagens(ViagemCruzando(Base.AddMinutes(30)));
        frequencia.ObservarPassagens(ViagemCruzando(Base.AddMinutes(10)));
        frequencia.ObservarPassagens(ViagemCruzando(Base.AddMinutes(42)));
        var delta = Assert.Single(frequencia.DrenarDeltas());
        Assert.Equal(3, delta.Passagens);
        // So o intervalo de 30 -> 42 entra; o atrasado nao vira referencia.
        Assert.Equal(1, delta.Intervalos);
        Assert.Equal(12 * 60, delta.SomaIntervalosSegundos);
    }

    [Fact]
    public void ReprocessoDoOutboxNaoContaDuasVezes()
    {
        var frequencia = new FrequenciaService(new FrequenciaOptions());
        var eventos = ViagemCruzando(Base);
        frequencia.ObservarPassagens(eventos);
        frequencia.ObservarPassagens(eventos);
        var delta = Assert.Single(frequencia.DrenarDeltas());
        Assert.Equal(1, delta.Passagens);
        Assert.Equal(2, frequencia.Estado().Duplicados);
    }

    [Fact]
    public void FiltroDeLinhasMantemSempreAmostradas()
    {
        var opcoes = new FrequenciaOptions { LinhasAmostradas = ["621"] };
        Assert.True(opcoes.LinhaColetada("621"));
        Assert.True(opcoes.LinhaColetada("838"));
        Assert.True(opcoes.LinhaColetada("855"));
        Assert.True(opcoes.LinhaColetada("884"));
        Assert.False(opcoes.LinhaColetada("999"));
        // Sem filtro coleta todas.
        Assert.True(new FrequenciaOptions().LinhaColetada("999"));

        var frequencia = new FrequenciaService(opcoes);
        frequencia.ObservarPassagens(ViagemCruzando(Base, linha: "999"));
        frequencia.ObservarPassagens(ViagemCruzando(Base, linha: "884"));
        var delta = Assert.Single(frequencia.DrenarDeltas());
        Assert.Equal("884", delta.CodigoLinha);
    }

    [Fact]
    public void DesligadaNaoObservaNada()
    {
        var frequencia = new FrequenciaService(
            new FrequenciaOptions { Enabled = false });
        frequencia.ObservarPassagens(ViagemCruzando(Base));
        Assert.Empty(frequencia.DrenarDeltas());
        Assert.False(frequencia.Estado().Ativo);
        Assert.Equal(0, frequencia.Estado().EventosObservados);
    }

    [Fact]
    public void PadroesDiferentesNaoMisturamIntervalo()
    {
        var frequencia = new FrequenciaService(new FrequenciaOptions());
        var outraVersao = Guid.NewGuid();
        frequencia.ObservarPassagens(ViagemCruzando(Base));
        frequencia.ObservarPassagens(
            ViagemCruzando(Base.AddMinutes(10), versao: outraVersao));
        var deltas = frequencia.DrenarDeltas();
        Assert.Equal(2, deltas.Count);
        Assert.All(deltas, d => Assert.Equal(0, d.Intervalos));
    }

    [Fact]
    public void TipoDiaEHoraNoHorarioDoRio()
    {
        // Sabado 2026-12-26 02:30Z = sexta 23:30 no Rio: util, hora 23.
        Assert.Equal(("util", 23, new DateOnly(2026, 12, 25)),
            FrequenciaService.PeriodoDe(
                DateTimeOffset.Parse("2026-12-26T02:30:00Z")));
        // Domingo 2026-12-27 15:00Z = 12:00 no Rio.
        Assert.Equal(("domingo", 12, new DateOnly(2026, 12, 27)),
            FrequenciaService.PeriodoDe(
                DateTimeOffset.Parse("2026-12-27T15:00:00Z")));
        // Sabado 2026-12-26 15:00Z = 12:00 no Rio.
        Assert.Equal("sabado", FrequenciaService.PeriodoDe(
            DateTimeOffset.Parse("2026-12-26T15:00:00Z")).TipoDia);
    }

    [Fact]
    public void PercentilDoHistogramaInterpolaNoBin()
    {
        var histograma = FrequenciaAgregado.HistogramaVazio();
        // 10 intervalos de 10 min: bin (8,10] min.
        histograma[FrequenciaAgregado.BinDe(600)] = 10;
        var mediana = FrequenciaAgregado.PercentilSegundos(histograma, 0.5);
        Assert.NotNull(mediana);
        Assert.InRange(mediana.Value, 480, 600);
        Assert.Null(FrequenciaAgregado.PercentilSegundos(
            FrequenciaAgregado.HistogramaVazio(), 0.5));
        // Bin aberto devolve a borda inferior, sem inventar teto.
        var aberto = FrequenciaAgregado.HistogramaVazio();
        aberto[^1] = 4;
        Assert.Equal(7200,
            FrequenciaAgregado.PercentilSegundos(aberto, 0.5));
    }

    [Fact]
    public void RespostaPublicaMedindoSemAmostraMinima()
    {
        var identidade = new FrequenciaPadraoIdentidade(
            Versao, Guid.NewGuid(), Sentido, "838");
        var estado = new FrequenciaService(new FrequenciaOptions()).Estado();

        var vazia = FrequenciaResposta.De(identidade, [], estado, Base);
        Assert.True(vazia.Medindo);
        Assert.True(vazia.ColetaAtiva);
        Assert.Equal(3, vazia.TiposDia.Count);
        Assert.All(vazia.TiposDia, t => Assert.Equal(24, t.Horas.Count));
        Assert.All(vazia.TiposDia.SelectMany(t => t.Horas), h =>
        {
            Assert.True(h.Medindo);
            Assert.Null(h.IntervaloTipicoMinutos);
            Assert.Null(h.ViagensPorHora);
        });

        var histograma = FrequenciaAgregado.HistogramaVazio();
        histograma[FrequenciaAgregado.BinDe(600)] = 20;
        var celula = new FrequenciaAgregado("838", Sentido, Versao, "util", 9,
            Passagens: 21, Intervalos: 20, SomaIntervalosSegundos: 20 * 600,
            histograma, DiasObservados: 3, AtualizadoEmUtc: Base);
        var resposta = FrequenciaResposta.De(identidade, [celula], estado, Base);
        Assert.False(resposta.Medindo);
        var hora9 = resposta.TiposDia[0].Horas[9];
        Assert.False(hora9.Medindo);
        Assert.Equal(21, hora9.Passagens);
        Assert.Equal(20, hora9.AmostraIntervalos);
        Assert.NotNull(hora9.IntervaloTipicoMinutos);
        Assert.InRange(hora9.IntervaloTipicoMinutos.Value, 8, 10);
        Assert.NotNull(hora9.ViagensPorHora);
        Assert.InRange(hora9.ViagensPorHora.Value, 6, 7.5);
        Assert.Equal(10, hora9.IntervaloMedioMinutos);
        // Hora vizinha continua medindo.
        Assert.True(resposta.TiposDia[0].Horas[10].Medindo);
    }

    [Fact]
    public void PorHoraAdminSoMostraMedianaComAmostraMinima()
    {
        var histograma = FrequenciaAgregado.HistogramaVazio();
        histograma[FrequenciaAgregado.BinDe(600)] = 20;
        var faixa = new FrequenciaPorHora(
            "util", 9, Passagens: 21, Intervalos: 20, Padroes: 2,
            Linhas: 1, Celulas: 2, CelulasComAmostraMinima: 2, histograma);
        var dto = AdminFrequenciaPorHoraDto.De(faixa, minAmostraIntervalos: 5);
        Assert.Equal("util", dto.TipoDia);
        Assert.Equal(9, dto.Hora);
        Assert.Equal(2, dto.CelulasComAmostraMinima);
        Assert.NotNull(dto.IntervaloMedianoMinutos);
        Assert.InRange(dto.IntervaloMedianoMinutos.Value, 8, 10);
        Assert.NotNull(dto.IntervaloP25Minutos);
        Assert.NotNull(dto.IntervaloP75Minutos);

        // Mesma faixa sem fechar a amostra minima: mediana some, a
        // contagem de amostra continua para o grafico mostrar o buraco.
        var medindo = AdminFrequenciaPorHoraDto.De(
            faixa with { Intervalos = 3 }, minAmostraIntervalos: 5);
        Assert.Equal(3, medindo.Intervalos);
        Assert.Null(medindo.IntervaloMedianoMinutos);
        Assert.Null(medindo.IntervaloP25Minutos);
        Assert.Null(medindo.IntervaloP75Minutos);
    }

    [Fact]
    public void OpcoesInvalidasNaoAtivam()
    {
        var opcoes = new FrequenciaOptions { FlushSegundos = 1 };
        Assert.False(opcoes.Valid());
        Assert.False(new FrequenciaService(opcoes).Ativo);
        // Ligada por padrao, com as sempre amostradas garantidas mesmo se a
        // configuracao tentar tirar.
        var padrao = new FrequenciaOptions
        {
            LinhasSempreAmostradas = ["621"]
        };
        Assert.True(padrao.Enabled);
        Assert.Contains("838", padrao.LinhasSempreAmostradas);
        Assert.Contains("855", padrao.LinhasSempreAmostradas);
        Assert.Contains("884", padrao.LinhasSempreAmostradas);
    }
}
