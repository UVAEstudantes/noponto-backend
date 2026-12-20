using NoPonto.Application.EventosParada;
using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

public sealed class EtaShadowTests
{
    private static readonly DateTimeOffset Agora = DateTimeOffset.Parse("2026-12-21T12:00:00Z");
    private static readonly Guid Ocorrencia = Guid.NewGuid();

    private static EtaShadowService Servico(int maxPendentes = 2000) => new(new EtaShadowOptions
    {
        Enabled = true,
        MaxPendentes = maxPendentes,
        LinhasAmostradas = ["621"],
        AmostraOutrasLinhasPercentual = 0
    });

    private static EventoParadaDto Evento(DateTimeOffset? estimada, string linha = "621",
        string veiculo = "B58147") => new(
        $"road:{veiculo}:{Ocorrencia:D}", TiposEventoParada.Arrival, Guid.NewGuid(), linha,
        "onibus", "onibus", Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Ocorrencia, veiculo, null, null, veiculo, null, null, estimada,
        estimada.HasValue ? (long)(estimada.Value - Agora).TotalSeconds : null,
        "PhysicalCausal", "estimativa_fisica", Agora, true);

    private static EventoViagem Passagem(DateTimeOffset cruzamento, string veiculo = "B58147") => new(
        $"passagem:{Guid.NewGuid():D}", "PassagemParada", Guid.NewGuid(), veiculo, "621",
        Guid.NewGuid(), Guid.NewGuid(), cruzamento, Ocorrencia, Guid.NewGuid(), 3, 0.5,
        cruzamento, cruzamento.AddSeconds(40));

    [Fact]
    public void OpcoesInvalidasDesligamShadow()
    {
        var servico = new EtaShadowService(new EtaShadowOptions { Enabled = true, MaxPendentes = 1 });
        Assert.False(servico.Ativo);
        servico.Capturar([Evento(Agora.AddMinutes(10))], Agora);
        Assert.Equal(0, servico.Pendentes);
    }

    [Fact]
    public void CapturaFechaNoCruzamentoEDobraErro()
    {
        var servico = Servico();
        servico.Capturar([Evento(Agora.AddMinutes(9))], Agora);
        Assert.Equal(1, servico.Pendentes);
        servico.Fechar([Passagem(Agora.AddMinutes(11))]);
        Assert.Equal(0, servico.Pendentes);
        var celula = Assert.Single(servico.Drenar());
        Assert.Equal("5-10", celula.Horizonte);
        Assert.Equal(1, celula.Capturadas);
        Assert.Equal(1, celula.Fechadas);
        Assert.Equal(120, celula.SomaErroSegundos);
        Assert.Equal(1, celula.Acerto2Min);
        Assert.Equal(0, celula.SemDesfecho);
    }

    [Fact]
    public void SemPrevisaoContaCoberturaEExpiracaoViraSemDesfecho()
    {
        var servico = Servico();
        servico.Capturar([Evento(null)], Agora);
        servico.Capturar([Evento(Agora.AddMinutes(10), veiculo: "B99999")], Agora);
        Assert.Equal(1, servico.Expirar(Agora.AddMinutes(21)));
        var celulas = servico.Drenar();
        Assert.Contains(celulas, c => c.Horizonte == "sem_previsao" && c.SemPrevisao == 1);
        Assert.Contains(celulas, c => c.SemDesfecho == 1 && c.Fechadas == 0);
    }

    [Fact]
    public void TetoDePendentesDescartaSemCrescer()
    {
        var servico = Servico(maxPendentes: 10);
        for (var i = 0; i < 15; i++)
            servico.Capturar([Evento(Agora.AddMinutes(10), veiculo: $"B{i}")], Agora);
        Assert.Equal(10, servico.Pendentes);
        Assert.Equal(5, servico.DescartesOverflow);
    }

    [Fact]
    public void SaltoGrandeEntreAtualizacoesEContado()
    {
        var servico = Servico();
        servico.Capturar([Evento(Agora.AddMinutes(14))], Agora);
        servico.Capturar([Evento(Agora.AddMinutes(28))], Agora.AddSeconds(61));
        var celula = servico.Drenar().Single(c => c.ComparacoesSalto == 1);
        Assert.Equal(1, celula.SaltosAcima5Min);
    }

    [Fact]
    public void PerdaDeSentidoContaTempoInvisivel()
    {
        var servico = Servico();
        var comSentido = new PosicaoVeiculoDto
        {
            Ordem = "B58147", CodigoLinha = "621", SentidoId = Guid.NewGuid(),
            TimestampGps = Agora
        };
        var semSentido = comSentido with { SentidoId = null };
        servico.ObservarIdentidade([comSentido], Agora);
        servico.ObservarIdentidade([semSentido], Agora.AddMinutes(1));
        servico.ObservarIdentidade([comSentido], Agora.AddMinutes(4));
        var celula = Assert.Single(servico.Drenar());
        Assert.Equal(1, celula.PerdasIdentidade);
        Assert.Equal(180, celula.SegundosInvisivel);
    }

    [Fact]
    public void EstadoMostraColetaVivaEFlush()
    {
        var servico = Servico();
        servico.Capturar([Evento(Agora.AddMinutes(9))], Agora);
        servico.Fechar([Passagem(Agora.AddMinutes(11))]);
        servico.RegistrarFlush(Agora.AddMinutes(12), 1, 16384);
        var estado = servico.Estado();
        Assert.True(estado.Ativo);
        Assert.Null(estado.MotivoInativo);
        Assert.Equal(1, estado.CapturadasProcesso);
        Assert.Equal(1, estado.FechadasProcesso);
        Assert.Equal(Agora, estado.UltimaCapturaEm);
        Assert.Equal(1, estado.TotalFlushes);
        Assert.Equal(16384, estado.UltimoTamanhoBytes);
        Assert.Equal(1, estado.CelulasEmMemoria);
    }

    [Fact]
    public void TotaisDerivamCoberturaErroESaltos()
    {
        var celula = new EtaShadowCelula("atual", "838", "5-10", "util", "pico_manha",
            Capturadas: 10, SemPrevisao: 10, Fechadas: 8, SemDesfecho: 2,
            SomaErroSegundos: 480, SomaErroAbsolutoSegundos: 960, SomaQuadradosErro: 28800,
            Acerto1Min: 2, Acerto2Min: 4, Acerto5Min: 8, DentroIntervaloIncerteza: 4,
            SaltosAcima3Min: 3, SaltosAcima5Min: 1, ComparacoesSalto: 4,
            AtualizacoesSemSentido: 5, PerdasIdentidade: 2, SegundosInvisivel: 180);
        var totais = EtaShadowTotais.De([celula]);
        Assert.Equal(50, totais.CoberturaPercentual);
        Assert.Equal(80, totais.TaxaFechamentoPercentual);
        Assert.Equal(20, totais.TaxaSemDesfechoPercentual);
        Assert.Equal(60, totais.ErroMedioSegundos);
        Assert.Equal(120, totais.ErroAbsolutoMedioSegundos);
        Assert.Equal(60, totais.RmseSegundos);
        Assert.Equal(25, totais.SaltosAcima5MinPercentual);
        Assert.Equal(90, totais.SegundosInvisivelMedioPorPerda);
    }

    [Fact]
    public void ConfiguracaoInvalidaApareceNoEstado()
    {
        var servico = new EtaShadowService(new EtaShadowOptions
        {
            Enabled = false, ConfiguracaoInvalida = true
        });
        var estado = servico.Estado();
        Assert.False(estado.Ativo);
        Assert.False(estado.ConfiguracaoValida);
        Assert.Equal("configuracao_invalida", estado.MotivoInativo);
    }

    [Fact]
    public void LinhasAmostradasDuplicadasSaoDeduplicadas()
    {
        // O binder soma o array do appsettings ao padrao da classe.
        var opcoes = new EtaShadowOptions();
        opcoes.LinhasAmostradas = [.. opcoes.LinhasAmostradas, .. opcoes.LinhasAmostradas,
            " 838 ", ""];
        Assert.Equal(13, opcoes.LinhasAmostradas.Length);
        Assert.Single(opcoes.LinhasAmostradas, linha => linha == "838");
        Assert.Equal("621", opcoes.LinhasAmostradas[0]);
    }

    [Fact]
    public void LinhaForaDaAmostraNaoCaptura()
    {
        var servico = Servico();
        servico.Capturar([Evento(Agora.AddMinutes(10), linha: "999")], Agora);
        Assert.Equal(0, servico.Pendentes);
    }
}
