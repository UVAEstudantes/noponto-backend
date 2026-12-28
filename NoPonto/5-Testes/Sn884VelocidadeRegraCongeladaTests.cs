using NoPonto.API.Controllers;
using NoPonto.Application.GPS;
using NoPonto.Application.Services.EventosParada;
using Xunit;

namespace NoPonto.Tests;

// SN884 operacional, velocidade ausente/implausivel sem descartar a
// posicao, regra congelada da ponte e permanencia no terminal. Puro,
// sem rede nem banco.
public sealed class Sn884VelocidadeRegraCongeladaTests
{
    private static readonly DateTimeOffset Agora =
        DateTimeOffset.Parse("2026-12-28T12:00:00Z");

    private static GpsDatarioVehicleDto Registro(
        string? servico = "SN884", double? velocidade = 30) => new()
    {
        IdVeiculo = "D86227",
        Fornecedor = "zirix",
        Sistema = "sppo",
        Modo = "onibus",
        Servico = servico,
        Latitude = -22.9000,
        Longitude = -43.2000,
        Velocidade = velocidade,
        Datetime = "2026-12-28T12:00:00Z",
    };

    [Fact]
    public void Sn884Vira884NoOperacionalSemRemoverPrefixoGenerico()
    {
        Assert.Equal("884", ItsServicoCodigo.Mapear("SN884"));
        Assert.Equal("884", ItsServicoCodigo.Mapear(" sn884 "));
        // Outro servico SN* nao e a linha numerica correspondente.
        Assert.Equal("SN855", ItsServicoCodigo.Mapear("SN855"));
        Assert.Equal("884", ItsServicoCodigo.Mapear("884"));
        Assert.Null(ItsServicoCodigo.Mapear(" "));
        Assert.Null(ItsServicoCodigo.Mapear(null));

        var observacao = DatarioGpsSource.Map(Registro());
        Assert.NotNull(observacao);
        Assert.Equal("884", observacao!.ServiceCode);
        Assert.True(observacao.SpeedReliable);
        Assert.Equal(30, observacao.SpeedKmh);
    }

    [Theory]
    [InlineData(null, "ausente")]
    [InlineData(180.0, "implausivel")]
    [InlineData(-5.0, "implausivel")]
    public void VelocidadeAusenteOuImplausivelMantemPosicaoForaDoEta(
        double? velocidade, string fonte)
    {
        var observacao = DatarioGpsSource.Map(
            Registro(velocidade: velocidade));
        Assert.NotNull(observacao);
        Assert.False(observacao!.SpeedReliable);
        Assert.Equal(0, observacao.SpeedKmh);
        Assert.Equal(fonte, observacao.Quality?.SpeedSource);
        Assert.Equal(-22.9000, observacao.Latitude);

        var posicao = GpsObservationMapper.ToPosition(observacao, "ONIBUS");
        Assert.False(posicao.VelocidadeConfiavel);
        Assert.Equal("884", posicao.CodigoLinha);
    }

    [Fact]
    public void SemVelocidadeConfiavelNaoEntraNoEtaFisicoNemNoDeParada()
    {
        var fixture = PhysicalEtaMvpTests.Fixture();
        var semVelocidade = fixture with
        {
            Posicao = fixture.Posicao with
            {
                Velocidade = 0,
                VelocidadeMedia = null,
                VelocidadeConfiavel = false,
            },
        };
        var fixtureEm = DateTimeOffset.Parse("2026-10-14T12:00:00Z");
        var resultado = PhysicalEta.Apply(semVelocidade, fixtureEm,
            new PhysicalEtaOptions { Enabled = true }).Posicao;
        Assert.Null(resultado.EtaProximaParadaSegundos);
        Assert.Equal(semVelocidade.Posicao.Ordem, resultado.Ordem);

        // Mesmo com media antiga presente, nao confiavel fica fora.
        var comMedia = fixture with
        {
            Posicao = fixture.Posicao with { VelocidadeConfiavel = false },
        };
        Assert.Null(PhysicalEta.Apply(comMedia, fixtureEm,
            new PhysicalEtaOptions { Enabled = true })
            .Posicao.EtaProximaParadaSegundos);
        Assert.Null(EventosParadaService.EstimateRoadSeconds(
            comMedia.Posicao,
            PhysicalEtaMvpTests.Stop(comMedia.Posicao), 1000));
    }

    private static ItsPonteCongeladaCandidata Candidata(
        double ausencia = 120, string? servico = "884",
        string? direction = "ida", bool sentidoConhecido = true,
        string? sentidoIts = "ida", double? progresso = 0.40,
        int gpsSegundos = -30) => new(
        ausencia, "884", servico, direction, sentidoConhecido,
        sentidoIts, progresso, Agora.AddSeconds(gpsSegundos), Agora);

    [Fact]
    public void RegraCongeladaAceitaRecorteCompletoERecusaCadaLimiar()
    {
        Assert.Equal(ItsPonteCongeladaRecusa.Nenhuma,
            ItsPonteRegraCongelada.Avaliar(Candidata()));
        Assert.Equal(ItsPonteCongeladaRecusa.Nenhuma,
            ItsPonteRegraCongelada.Avaliar(Candidata(ausencia: 61)));
        Assert.Equal(ItsPonteCongeladaRecusa.Nenhuma,
            ItsPonteRegraCongelada.Avaliar(Candidata(ausencia: 180)));
        Assert.Equal(ItsPonteCongeladaRecusa.Ausencia,
            ItsPonteRegraCongelada.Avaliar(Candidata(ausencia: 60)));
        Assert.Equal(ItsPonteCongeladaRecusa.Ausencia,
            ItsPonteRegraCongelada.Avaliar(Candidata(ausencia: 181)));
        Assert.Equal(ItsPonteCongeladaRecusa.Linha,
            ItsPonteRegraCongelada.Avaliar(Candidata(servico: "999")));
        Assert.Equal(ItsPonteCongeladaRecusa.Sentido,
            ItsPonteRegraCongelada.Avaliar(Candidata(sentidoIts: "volta")));
        Assert.Equal(ItsPonteCongeladaRecusa.Sentido,
            ItsPonteRegraCongelada.Avaliar(Candidata(sentidoIts: null)));
        Assert.Equal(ItsPonteCongeladaRecusa.Sentido,
            ItsPonteRegraCongelada.Avaliar(
                Candidata(sentidoConhecido: false)));
        // Progresso abaixo de 80%: 80% exato ja fica fora.
        Assert.Equal(ItsPonteCongeladaRecusa.Progresso,
            ItsPonteRegraCongelada.Avaliar(Candidata(progresso: 0.80)));
        Assert.Equal(ItsPonteCongeladaRecusa.Progresso,
            ItsPonteRegraCongelada.Avaliar(Candidata(progresso: null)));
        Assert.Equal(ItsPonteCongeladaRecusa.Gps,
            ItsPonteRegraCongelada.Avaliar(Candidata(gpsSegundos: -61)));
        Assert.Equal(ItsPonteCongeladaRecusa.Gps,
            ItsPonteRegraCongelada.Avaliar(Candidata(gpsSegundos: 30)));
    }

    private static ItsPonteCongeladaEstado Estado(
        long avaliadas, long entradas, long correta, long errada,
        long semRetorno) => new(
        avaliadas, entradas, 0, 0, 0, 0, 0, 0, correta, errada,
        0, errada, 0, 0, semRetorno);

    [Fact]
    public void CriteriosDaRegraCongeladaSoJulgamComAmostraMinima()
    {
        // Sem 1000 julgadas e coletando, mesmo sem erro nenhum.
        var coletando = Estado(2000, 500, 400, 0, 10);
        Assert.Equal("coletando", coletando.Veredito);
        Assert.False(coletando.AmostraMinimaAtingida);
        Assert.Equal(25, coletando.CoberturaPercentual);

        // 11 erros em 1000 julgadas e sem retorno de 10% aprovam.
        var aprovada = Estado(4000, 1200, 989, 11, 111);
        Assert.Equal("aprovada", aprovada.Veredito);
        Assert.Equal(11, aprovada.ErrosPor1000Julgadas);
        Assert.True(aprovada.SemRetornoPercentual <= 10);

        // 12 erros em 1000 julgadas reprovam.
        Assert.Equal("reprovada", Estado(4000, 1200, 988, 12, 0).Veredito);
        // Sem retorno acima de 10% dos desfechos reprova.
        Assert.Equal("reprovada",
            Estado(4000, 1300, 1000, 0, 112).Veredito);

        // 12o erro antes de 1000 julgadas reprova antecipado.
        var antecipada = Estado(2000, 500, 100, 12, 0);
        Assert.True(antecipada.ReprovadaAntecipada);
        Assert.Equal("reprovada", antecipada.Veredito);

        var dto = ItsPonteCongeladaDto.De(aprovada);
        Assert.Equal("aprovada", dto.Veredito);
        Assert.Equal(1000, dto.JulgadasMinimas);
        Assert.Equal(11, dto.ErrosMaximosPor1000);
        Assert.Equal(10, dto.SemRetornoMaximoPercentual);
        Assert.Equal(30, dto.CoberturaPercentual);
    }

    [Fact]
    public void PermanenciaNoTerminalContaFaixasEDesfechos()
    {
        var sentidoA = Guid.NewGuid();
        var sentidoB = Guid.NewGuid();
        var servico = new MemoriaVeiculoShadowService(
            new MemoriaVeiculoOptions { Enabled = true });
        PosicaoVeiculoDto Posicao(Guid sentido, double progresso,
            DateTimeOffset gps) => new()
        {
            Ordem = "D86227",
            CodigoLinha = "884",
            SentidoId = sentido,
            PosicaoNaRota = progresso,
            TimestampGps = gps,
            TimestampServidor = gps,
            ProvedorFonte = "GTFSRT_BUS",
            ModalFonte = "onibus",
        };

        servico.ObservarCiclo([Posicao(sentidoA, 0.99, Agora)], Agora);
        var emPermanencia = servico.Estado(Agora);
        Assert.Equal(1, emPermanencia.TerminalEmPermanencia);

        // Volta em outro sentido 240s depois: faixa 181-300.
        servico.ObservarCiclo(
            [Posicao(sentidoB, 0.02, Agora.AddSeconds(240))],
            Agora.AddSeconds(240));
        var estado = servico.Estado(Agora.AddSeconds(240));
        Assert.Equal(1, estado.TerminalCandidatos);
        Assert.Equal(1, estado.TerminalRetornosOutroSentido);
        Assert.Equal(1, estado.TerminalPermanencia181a300s);
        Assert.Equal(240, estado.TerminalPermanenciaSomaSegundos);
        Assert.Equal(0, estado.TerminalEmPermanencia);

        // Entra de novo e sai no mesmo sentido: desfecho a parte,
        // sem entrar na faixa/media do retorno em outro sentido.
        servico.ObservarCiclo(
            [Posicao(sentidoB, 0.99, Agora.AddSeconds(300))],
            Agora.AddSeconds(300));
        servico.ObservarCiclo(
            [Posicao(sentidoB, 0.50, Agora.AddSeconds(360))],
            Agora.AddSeconds(360));
        estado = servico.Estado(Agora.AddSeconds(360));
        Assert.Equal(1, estado.TerminalSaiuMesmoSentido);
        Assert.Equal(240, estado.TerminalPermanenciaSomaSegundos);

        var dto = MemoriaVeiculoDto.De(estado);
        Assert.NotNull(dto.TerminalPermanencia);
        Assert.Equal(240, dto.TerminalPermanencia!.MediaSegundos);
        Assert.Equal(1, dto.TerminalPermanencia.RetornosOutroSentido);
    }

    [Fact]
    public void AgregadosGravamRegraCongeladaEPermanencia()
    {
        var its = new ItsDirecionadaShadowService(
            new ItsDirecionadaShadowOptions { Enabled = true }, null!)
            .Estado(Agora) with { PonteCongelada = Estado(10, 4, 3, 1, 0) };
        var contadores = ColetaAgregadosService.ContadoresIts(its);
        Assert.Equal(10, contadores["ponte_congelada_avaliadas"]);
        Assert.Equal(4, contadores["ponte_congelada"]);
        Assert.Equal(3, contadores["ponte_congelada_correta"]);
        Assert.Equal(1, contadores["ponte_congelada_errada"]);

        var memoria = new MemoriaVeiculoShadowService(
            new MemoriaVeiculoOptions { Enabled = true }).Estado(Agora) with
        {
            TerminalPermanencia181a300s = 2,
            TerminalPermanenciaSomaSegundos = 480,
            TerminalSaiuMesmoSentido = 1,
            TerminalEmPermanencia = 3,
        };
        var contadoresMemoria =
            ColetaAgregadosService.ContadoresContinuidade(memoria);
        Assert.Equal(2,
            contadoresMemoria["terminal_permanencia_181_300s"]);
        Assert.Equal(480,
            contadoresMemoria["terminal_permanencia_soma_segundos"]);
        Assert.Equal(3, ColetaAgregadosService
            .MedidoresContinuidade(memoria)["terminal_em_permanencia"]);
    }
}
