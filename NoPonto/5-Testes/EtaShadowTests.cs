using NoPonto.Application.EventosParada;
using NoPonto.Application.GPS;
using Xunit;

namespace NoPonto.Tests;

public sealed class EtaShadowTests
{
    private static readonly DateTimeOffset Agora = DateTimeOffset.Parse("2026-12-21T12:00:00Z");
    private static readonly Guid Ocorrencia = Guid.NewGuid();

    private static EtaShadowService Servico(int maxPendentes = 2000, bool regua = false) =>
        new(new EtaShadowOptions
        {
            Enabled = true,
            MaxPendentes = maxPendentes,
            LinhasAmostradas = ["621"],
            AmostraOutrasLinhasPercentual = 0,
            ReguaHonesta = regua
        });

    private static readonly Guid Sentido = Guid.NewGuid();

    private static EventoParadaDto Evento(DateTimeOffset? estimada, string linha = "621",
        string veiculo = "B58147", Guid? sentido = null,
        string papel = PapeisEstacaoEvento.Intermediate) => new(
        $"road:{veiculo}:{Ocorrencia:D}", TiposEventoParada.Arrival, Guid.NewGuid(), linha,
        "onibus", "onibus", sentido ?? Sentido, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Ocorrencia, veiculo, null, null, veiculo, null, null, estimada,
        estimada.HasValue ? (long)(estimada.Value - Agora).TotalSeconds : null,
        "PhysicalCausal", "estimativa_fisica", Agora, true, StationRole: papel);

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

    private static EtaShadowParadaCatalogo[] Catalogo(int paradasPorLinha = 10) =>
        new[] { "621", "838", "855", "884", "100", "200" }
            .SelectMany(linha => Enumerable.Range(0, paradasPorLinha)
                .Select(i => new EtaShadowParadaCatalogo(linha,
                    Guid.Parse($"00000000-0000-0000-0000-{int.Parse(linha):x4}{i:x8}"))))
            .ToArray();

    [Fact]
    public void ColetaAutomaticaRespeitaOrcamentoEDistribuiLinhas()
    {
        var catalogo = Catalogo();
        var selecionadas = EtaShadowColetaSeletor.Selecionar(catalogo,
            ["621", "838", "855", "884"], ciclo: 0, maxParadas: 8,
            incluirOutrasLinhas: true);
        Assert.Equal(8, selecionadas.Count);
        Assert.Equal(8, selecionadas.Distinct().Count());
        // Seis das amostradas e duas das demais linhas.
        var linhas = selecionadas.Select(id =>
            catalogo.First(p => p.ParadaId == id).CodigoLinha).ToArray();
        Assert.Equal(6, linhas.Count(linha => linha is "621" or "838" or "855" or "884"));
        Assert.Equal(2, linhas.Count(linha => linha is "100" or "200"));
    }

    [Fact]
    public void ColetaAutomaticaRotacionaParadasEntreCiclos()
    {
        var catalogo = Catalogo();
        var primeiro = EtaShadowColetaSeletor.Selecionar(catalogo,
            ["621", "838", "855", "884"], ciclo: 0, maxParadas: 8,
            incluirOutrasLinhas: true);
        var seguinte = EtaShadowColetaSeletor.Selecionar(catalogo,
            ["621", "838", "855", "884"], ciclo: 1, maxParadas: 8,
            incluirOutrasLinhas: true);
        Assert.NotEqual(primeiro, seguinte);
        // Ao longo dos ciclos as paradas das linhas amostradas sao cobertas.
        var cobertas = Enumerable.Range(0, 30)
            .SelectMany(ciclo => EtaShadowColetaSeletor.Selecionar(catalogo,
                ["621"], ciclo, maxParadas: 1, incluirOutrasLinhas: false))
            .Distinct().Count();
        Assert.Equal(10, cobertas);
    }

    [Fact]
    public void ColetaAutomaticaSemOutrasLinhasUsaSoAmostradas()
    {
        var selecionadas = EtaShadowColetaSeletor.Selecionar(Catalogo(),
            ["838"], ciclo: 3, maxParadas: 8, incluirOutrasLinhas: false);
        Assert.Equal(8, selecionadas.Count);
        Assert.Empty(EtaShadowColetaSeletor.Selecionar([], ["838"], 0, 8, true));
        Assert.Empty(EtaShadowColetaSeletor.Selecionar(Catalogo(), ["838"], 0, 0, true));
    }

    [Fact]
    public void OpcoesInvalidasDaColetaDesligamShadow()
    {
        Assert.False(new EtaShadowOptions { Enabled = true, MaxParadasPorCiclo = 0 }.Valid());
        Assert.False(new EtaShadowOptions { Enabled = true, IntervaloColetaSegundos = 1 }.Valid());
        Assert.True(new EtaShadowOptions { Enabled = true }.Valid());
        var servico = Servico();
        servico.RegistrarColetaAutomatica(Agora, paradas: 8, falhas: 1);
        var estado = servico.Estado();
        Assert.Equal(1, estado.ColetaCiclos);
        Assert.Equal(8, estado.ColetaParadas);
        Assert.Equal(1, estado.ColetaFalhas);
        Assert.Equal(8, estado.ParadasUltimoCicloColeta);
        Assert.Equal(Agora, estado.UltimoCicloColetaEm);
    }

    [Fact]
    public void SerieAgrupaPorHoraDoRioEHistogramaFechaP90()
    {
        var servico = Servico();
        servico.Capturar([Evento(Agora.AddMinutes(9))], Agora);
        servico.Fechar([Passagem(Agora.AddMinutes(11))]);
        var ponto = Assert.Single(servico.DrenarSerie(),
            p => p.Horizonte == "5-10");
        // 12:00 UTC e 09:00 no Rio; o balde comeca as 09:00 Rio = 12:00 UTC.
        Assert.Equal(Agora, ponto.HoraInicioUtc);
        Assert.Equal(1, ponto.Capturadas);
        Assert.Equal(1, ponto.Fechadas);
        Assert.Equal(1, ponto.HistogramaErroAbsoluto.Sum());
        // Erro de 120 s cai no bin de 60 a 120 s; o histograma nao guarda o
        // valor exato, entao o p90 interpolado e 60 + 0,9 * 60 = 114.
        Assert.Equal(114, EtaShadowSeriePonto.P90(ponto.HistogramaErroAbsoluto));
    }

    private static PosicaoVeiculoDto Posicao(Guid? sentido, string veiculo = "B58147") => new()
    {
        Ordem = veiculo, CodigoLinha = "621", SentidoId = sentido, TimestampGps = Agora
    };

    [Fact]
    public void ReguaDesligadaNaoClassificaNemHistogramiza()
    {
        var servico = Servico();
        servico.Capturar([Evento(Agora.AddMinutes(10))], Agora);
        servico.ObservarIdentidade([Posicao(Sentido)], Agora);
        servico.ObservarIdentidade([Posicao(null)], Agora.AddMinutes(1));
        servico.ObservarIdentidade([Posicao(Sentido)], Agora.AddMinutes(4));
        Assert.Equal(1, servico.Expirar(Agora.AddMinutes(21)));
        var celulas = servico.Drenar();
        Assert.Equal(1, celulas.Sum(c => c.SemDesfecho));
        Assert.Equal(0, celulas.Sum(c => c.ExpiradasIdentidade
            + c.ExpiradasSentido + c.ExpiradasTerminal
            + c.ExpiradasFimServico + c.ExpiradasDesconhecida));
        Assert.Equal(0, celulas.Sum(c =>
            EtaShadowRegua.Normalizar(c.HistogramaPerdaIdentidade).Sum()));
        // O comportamento antigo nao muda: perda e tempo invisivel contam.
        Assert.Equal(1, celulas.Sum(c => c.PerdasIdentidade));
        Assert.Equal(180, celulas.Sum(c => c.SegundosInvisivel));
    }

    [Fact]
    public void ReguaClassificaExpiradaPorIdentidade()
    {
        var servico = Servico(regua: true);
        servico.Capturar([Evento(Agora.AddMinutes(10))], Agora);
        servico.ObservarIdentidade([Posicao(Sentido)], Agora);
        servico.ObservarIdentidade([Posicao(null)], Agora.AddMinutes(5));
        Assert.Equal(1, servico.Expirar(Agora.AddMinutes(21)));
        var celula = servico.Drenar().Single(c => c.SemDesfecho == 1);
        Assert.Equal(1, celula.ExpiradasIdentidade);
        var ponto = servico.DrenarSerie().Single(p => p.SemDesfecho == 1);
        Assert.Equal(1, ponto.ExpiradasIdentidade);
    }

    [Fact]
    public void ReguaClassificaExpiradaPorTrocaDeSentido()
    {
        var servico = Servico(regua: true);
        servico.Capturar([Evento(Agora.AddMinutes(10))], Agora);
        servico.ObservarIdentidade([Posicao(Sentido)], Agora);
        servico.ObservarIdentidade([Posicao(Guid.NewGuid())], Agora.AddMinutes(12));
        Assert.Equal(1, servico.Expirar(Agora.AddMinutes(21)));
        var celula = servico.Drenar().Single(c => c.SemDesfecho == 1);
        Assert.Equal(1, celula.ExpiradasSentido);
    }

    [Fact]
    public void ReguaClassificaExpiradaPorFimDeServico()
    {
        var servico = Servico(regua: true);
        servico.Capturar([Evento(Agora.AddMinutes(10))], Agora);
        servico.ObservarIdentidade([Posicao(Sentido)], Agora);
        Assert.Equal(1, servico.Expirar(Agora.AddMinutes(21)));
        var celula = servico.Drenar().Single(c => c.SemDesfecho == 1);
        Assert.Equal(1, celula.ExpiradasFimServico);
    }

    [Fact]
    public void ReguaClassificaExpiradaEmTerminalComVeiculoAtivo()
    {
        var servico = Servico(regua: true);
        servico.Capturar([Evento(Agora.AddMinutes(10),
            papel: PapeisEstacaoEvento.Destination)], Agora);
        servico.ObservarIdentidade([Posicao(Sentido)], Agora);
        servico.ObservarIdentidade([Posicao(Sentido)], Agora.AddMinutes(12));
        Assert.Equal(1, servico.Expirar(Agora.AddMinutes(21)));
        var celula = servico.Drenar().Single(c => c.SemDesfecho == 1);
        Assert.Equal(1, celula.ExpiradasTerminal);
    }

    [Fact]
    public void ReguaClassificaDesconhecidaSemRegistroOuAtivoMesmoSentido()
    {
        var servico = Servico(regua: true);
        // Sem nenhuma observacao de identidade do veiculo.
        servico.Capturar([Evento(Agora.AddMinutes(10), veiculo: "B11111")], Agora);
        // Ativo no mesmo sentido depois do horario previsto, sem cruzamento.
        servico.Capturar([Evento(Agora.AddMinutes(10), veiculo: "B22222")], Agora);
        servico.ObservarIdentidade([Posicao(Sentido, "B22222")], Agora);
        servico.ObservarIdentidade([Posicao(Sentido, "B22222")], Agora.AddMinutes(12));
        Assert.Equal(2, servico.Expirar(Agora.AddMinutes(21)));
        var celulas = servico.Drenar();
        Assert.Equal(2, celulas.Sum(c => c.ExpiradasDesconhecida));
        Assert.Equal(2, celulas.Sum(c => c.SemDesfecho));
    }

    [Fact]
    public void ReguaHistogramaDaDuracaoDaPerdaRecuperada()
    {
        var servico = Servico(regua: true);
        servico.ObservarIdentidade([Posicao(Sentido)], Agora);
        servico.ObservarIdentidade([Posicao(null)], Agora.AddMinutes(1));
        servico.ObservarIdentidade([Posicao(Sentido)], Agora.AddMinutes(4));
        servico.ObservarIdentidade([Posicao(null)], Agora.AddMinutes(5));
        servico.ObservarIdentidade([Posicao(Sentido)], Agora.AddMinutes(35));
        var celula = Assert.Single(servico.Drenar());
        var histograma = EtaShadowRegua.Normalizar(celula.HistogramaPerdaIdentidade);
        Assert.Equal(2, histograma.Sum());
        Assert.Equal(1, histograma[EtaShadowRegua.BinPerdaIdentidade(180)]);
        Assert.Equal(1, histograma[EtaShadowRegua.BinPerdaIdentidade(1800)]);
        var totais = EtaShadowTotais.De([celula]);
        Assert.Equal(2, totais.PerdasIdentidadeRecuperadas);
        Assert.Equal(2, totais.HistogramaPerdaIdentidade!.Sum());
    }

    [Fact]
    public void BinsDaPerdaRespeitamAsBordas()
    {
        Assert.Equal(0, EtaShadowRegua.BinPerdaIdentidade(30));
        Assert.Equal(1, EtaShadowRegua.BinPerdaIdentidade(31));
        Assert.Equal(9, EtaShadowRegua.BinPerdaIdentidade(7200));
        Assert.Equal(10, EtaShadowRegua.HistogramaVazio().Length);
    }

    [Fact]
    public void TotaisDaReguaPercentualSobreClassificadas()
    {
        var celula = new EtaShadowCelula("atual", "838", "5-10", "util", "pico_manha",
            Capturadas: 20, SemPrevisao: 0, Fechadas: 10, SemDesfecho: 10,
            SomaErroSegundos: 0, SomaErroAbsolutoSegundos: 0, SomaQuadradosErro: 0,
            Acerto1Min: 0, Acerto2Min: 0, Acerto5Min: 0, DentroIntervaloIncerteza: 0,
            SaltosAcima3Min: 0, SaltosAcima5Min: 0, ComparacoesSalto: 0,
            AtualizacoesSemSentido: 0, PerdasIdentidade: 0, SegundosInvisivel: 0,
            ExpiradasIdentidade: 1, ExpiradasSentido: 1, ExpiradasTerminal: 0,
            ExpiradasFimServico: 1, ExpiradasDesconhecida: 1);
        var totais = EtaShadowTotais.De([celula]);
        // Quatro classificadas de dez expiradas: o resto e anterior a regua.
        Assert.Equal(4, totais.ExpiradasClassificadas);
        Assert.Equal(25, totais.ExpiradasIdentidadePercentual);
        Assert.Equal(0, totais.ExpiradasTerminalPercentual);
    }

    [Fact]
    public void P90InterpolaDentroDoBin()
    {
        var histograma = new long[12];
        histograma[1] = 10; // todos entre 30 e 60 segundos
        Assert.Equal(57, EtaShadowSeriePonto.P90(histograma));
        Assert.Null(EtaShadowSeriePonto.P90(new long[12]));
    }
}
