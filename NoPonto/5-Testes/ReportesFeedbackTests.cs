using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Reportes;
using NoPonto.Application.Painel;
using NoPonto.Application.Reportes;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Formulario guiado, conversa, triagem e estatisticas dos reportes.
// Sem banco: validacao, sanitizacao e regras puras; a persistencia segue
// o mesmo caminho EF dos demais servicos.
public sealed class ReportesFeedbackTests
{
    private static readonly DateTimeOffset Agora =
        new(2026, 12, 24, 18, 0, 0, TimeSpan.Zero);

    private static CriarReporteRequest PedidoGuiado() => new(
        "problema", null, "Esperei 40 minutos e nao passou",
        "1.8.2-beta", "android", null,
        InstalacaoId: Guid.NewGuid().ToString(),
        UltimaFuncionalidade: "mapa",
        FluxoLogs: "abriu mapa",
        ChaveIdempotencia: Guid.NewGuid().ToString(),
        Categoria: "veiculo_nao_passou",
        Quando: "agora",
        Frequencia: "as_vezes",
        Impacto: "atrapalha",
        OcorridoEm: Agora.AddMinutes(-20),
        IncluirDiagnostico: true,
        ContextoEstruturado: new ContextoEstruturadoDto(
            Origem: "mapa", Modal: "onibus", LinhaCodigo: "838",
            LinhaNome: "838", ParadaId: "p1", ParadaNome: "Parada A",
            Sentido: "ida"),
        Diagnostico: new DiagnosticoDto(
            Versao: 2, RuntimeVersion: "1.8.2-beta", CanalOta: "production",
            UpdateIdOta: "update-1", BuildNativo: "42", Fabricante: "Xiaomi",
            ApiAndroid: 33, PermissaoLocalizacao: "concedida",
            Fontes: JsonDocument.Parse(
                """{"onibus":"ok","desconhecida":"ok"}""").RootElement.Clone(),
            Log: [new DiagnosticoLogDto(Agora, "api", "GET /veiculos 200")]));

    [Fact]
    public void ValidacaoAceitaFormularioGuiadoSemTitulo()
    {
        Assert.Empty(ReportesService.Validar(PedidoGuiado()));
    }

    [Theory]
    [InlineData("categoria_inventada")]
    [InlineData("horario")]
    public void ValidacaoRejeitaCategoriaForaDaLista(string categoria)
    {
        var pedido = PedidoGuiado() with { Categoria = categoria };
        Assert.NotEmpty(ReportesService.Validar(pedido));
    }

    [Fact]
    public void ValidacaoRejeitaRespostasForaDaListaENotaForaDaFaixa()
    {
        Assert.NotEmpty(ReportesService.Validar(
            PedidoGuiado() with { Quando = "ontem" }));
        Assert.NotEmpty(ReportesService.Validar(
            PedidoGuiado() with { Frequencia = "muito" }));
        Assert.NotEmpty(ReportesService.Validar(
            PedidoGuiado() with { Impacto = "grave" }));
        Assert.NotEmpty(ReportesService.Validar(PedidoGuiado() with { Nota = 0 }));
        Assert.NotEmpty(ReportesService.Validar(PedidoGuiado() with { Nota = 6 }));
        Assert.Empty(ReportesService.Validar(PedidoGuiado() with { Nota = 5 }));
    }

    [Fact]
    public void ValidacaoRejeitaOcorridoNoFuturoEModalInvalido()
    {
        Assert.NotEmpty(ReportesService.Validar(PedidoGuiado() with
        {
            OcorridoEm = DateTimeOffset.UtcNow.AddDays(2),
        }));
        Assert.NotEmpty(ReportesService.Validar(PedidoGuiado() with
        {
            ContextoEstruturado = new ContextoEstruturadoDto(Modal: "aviao"),
        }));
    }

    [Fact]
    public void ValidacaoRejeitaDiagnosticoAcimaDoTeto()
    {
        var logGrande = Enumerable.Range(0, ReportesFormulario.MaxItensLog)
            .Select(i => new DiagnosticoLogDto(
                Agora, "api", new string('a', ReportesFormulario.MaxMensagemLog)))
            .ToList();
        var pedido = PedidoGuiado() with
        {
            Diagnostico = new DiagnosticoDto(Versao: 2, Log: logGrande),
        };
        Assert.Contains(ReportesService.Validar(pedido),
            erro => erro.Contains("32 KB"));
        var logDemais = PedidoGuiado() with
        {
            Diagnostico = new DiagnosticoDto(Versao: 2, Log:
                Enumerable.Range(0, ReportesFormulario.MaxItensLog + 1)
                    .Select(i => new DiagnosticoLogDto(Agora, "app", "x"))
                    .ToList()),
        };
        Assert.NotEmpty(ReportesService.Validar(logDemais));
        Assert.NotEmpty(ReportesService.Validar(PedidoGuiado() with
        {
            Diagnostico = new DiagnosticoDto(Versao: 3),
        }));
    }

    [Fact]
    public void TituloGeradoDaCategoriaELinha()
    {
        var reporte = ReportesService.MontarReporte(
            PedidoGuiado(), Agora, Guid.NewGuid());
        Assert.Equal("Veículo não passou — linha 838", reporte.Titulo);
        Assert.Equal("veiculo_nao_passou", reporte.Categoria);
        Assert.Equal("onibus", reporte.ModalContexto);
        Assert.Equal("838", reporte.LinhaCodigoContexto);
        Assert.Contains("linha 838", reporte.Contexto);
        Assert.NotNull(reporte.ContextoEstruturado);
        Assert.NotNull(reporte.Diagnostico);
        Assert.Equal("media", reporte.Prioridade);
    }

    [Fact]
    public void DiagnosticoDesligadoNaoPersisteContextoNemLog()
    {
        var pedido = PedidoGuiado() with { IncluirDiagnostico = false };
        var reporte = ReportesService.MontarReporte(pedido, Agora, Guid.NewGuid());
        Assert.Null(reporte.ContextoEstruturado);
        Assert.Null(reporte.Diagnostico);
        Assert.Null(reporte.FluxoLogs);
        Assert.Null(reporte.ModalContexto);
        Assert.Null(reporte.LinhaCodigoContexto);
        Assert.Null(reporte.Contexto);
        // Categoria e titulo gerado continuam, sem a linha do contexto.
        Assert.Equal("Veículo não passou", reporte.Titulo);
        Assert.Equal("veiculo_nao_passou", reporte.Categoria);
    }

    [Fact]
    public void DiagnosticoSanitizadoDescartaFonteDesconhecidaECategoriaDeLog()
    {
        var json = ReportesFormulario.MontarDiagnosticoJson(new DiagnosticoDto(
            Versao: 2, CanalOta: "production",
            Fontes: JsonDocument.Parse(
                """{"onibus":"ok","segredo":"x"}""").RootElement.Clone(),
            Log: [new DiagnosticoLogDto(Agora, "inventada", "oi")]));
        Assert.NotNull(json);
        Assert.DoesNotContain("segredo", json);
        Assert.Contains("\"categoria\":\"outro\"", json);
        var (runtime, canal, update) = ReportesFormulario.ResumoDiagnostico(json);
        Assert.Null(runtime);
        Assert.Equal("production", canal);
        Assert.Null(update);
    }

    [Fact]
    public void SoDonoComplementaEComplementoReabre()
    {
        var dono = Guid.NewGuid();
        Assert.True(ReportesService.PodeComplementar(dono, dono));
        Assert.False(ReportesService.PodeComplementar(dono, Guid.NewGuid()));
        Assert.False(ReportesService.PodeComplementar(null, dono));
        Assert.Equal("novo", ReportesService.EstadoAposComplemento("resolvido"));
        Assert.Equal("novo", ReportesService.EstadoAposComplemento("lido"));
    }

    [Fact]
    public async Task ComplementoETambemAconteceuValidamInstalacao()
    {
        var servico = new ReportesService();
        var (complemento, status, _) = await servico.ComplementarAsync(
            Guid.NewGuid(), new ComplementoReporteRequest("nao-e-uuid", "oi"));
        Assert.Null(complemento);
        Assert.Equal("instalacao_invalida", status);
        var (resultado, statusTambem) = await servico.TambemAconteceuAsync(
            Guid.NewGuid(), new TambemAconteceuRequest(null));
        Assert.Null(resultado);
        Assert.Equal("instalacao_invalida", statusTambem);
        // Sem banco, reporte valido responde como nao encontrado.
        var (_, statusSemBanco, _) = await servico.ComplementarAsync(
            Guid.NewGuid(),
            new ComplementoReporteRequest(Guid.NewGuid().ToString(), "oi"));
        Assert.Equal("nao_encontrado", statusSemBanco);
        Assert.Empty(await servico.ListarDaInstalacaoAsync(Guid.NewGuid()));
    }

    [Fact]
    public void LimiteDeComplementoLiberaNaJanelaCerta()
    {
        var nove = Enumerable.Range(0, 9)
            .Select(i => Agora.AddMinutes(-5 - i)).ToList();
        Assert.Null(ReportesService.AvaliarLimiteComplemento(nove, Agora));
        var dez = nove.Append(Agora.AddMinutes(-50)).ToList();
        Assert.Equal(600, ReportesService.AvaliarLimiteComplemento(dez, Agora));
    }

    [Fact]
    public void MeuReporteTrazRespostaAntigaComoMensagemDaEquipe()
    {
        var reporte = new Reporte
        {
            Id = Guid.NewGuid(), Tipo = "problema", Titulo = "Titulo",
            Texto = "Texto", Estado = "resolvido", CriadoEm = Agora.AddDays(-1),
            Resposta = "Corrigido na 1.8.3", RespondidoEm = Agora,
        };
        var meu = ReportesService.ParaMeuReporte(reporte, [], tambemAconteceu: 3);
        Assert.Equal(3, meu.TambemAconteceu);
        Assert.Equal("Corrigido na 1.8.3", meu.Resposta);
        Assert.Equal(meu.RespondidoEm, meu.RespostaEm);
        var mensagem = Assert.Single(meu.Mensagens);
        Assert.Equal("equipe", mensagem.Autor);
    }

    [Fact]
    public void FiltrosAdminGeramConsultaComBuscaCategoriaEPrioridade()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened",
                    x => x.UseNetTopologySuite())
                .Options);
        var filtro = new FiltroReportesAdmin(
            Estado: "novo", Tipo: "problema", Busca: "838%",
            Categoria: "horario_eta", Versao: "1.8.2", Contexto: "838",
            Prioridade: "alta");
        var sql = ReportesService.AplicarFiltros(
            db.Reportes.AsNoTracking(), filtro).ToQueryString();
        Assert.Contains("ILIKE", sql);
        Assert.Contains("\"Categoria\"", sql);
        Assert.Contains("\"Prioridade\"", sql);
        Assert.Contains("\"LinhaCodigoContexto\"", sql);
        // % da busca vai escapado, nao vira curinga.
        Assert.Equal("%838\\%%", ReportesService.PadraoBusca("838%"));
    }

    [Fact]
    public async Task TriagemValidaPrioridadeETags()
    {
        var servico = new ReportesService();
        var (_, errosPrioridade) = await servico.TriagemAsync(
            Guid.NewGuid(), new TriagemReporteRequest(Prioridade: "urgente"));
        Assert.NotEmpty(errosPrioridade);
        var (_, errosTags) = await servico.TriagemAsync(
            Guid.NewGuid(), new TriagemReporteRequest(Tags:
                Enumerable.Range(0, ReportesFormulario.MaxTags + 1)
                    .Select(i => $"tag{i}").ToList()));
        Assert.NotEmpty(errosTags);
        var (tags, erros) = ReportesFormulario.NormalizarTags(
            [" Mapa ", "mapa", "ETA"]);
        Assert.Empty(erros);
        Assert.Equal(["mapa", "eta"], tags);
        Assert.Equal(tags, ReportesFormulario.LerTags(
            ReportesFormulario.MontarTagsJson(tags)));
    }

    [Fact]
    public void DuplicadoSugeridoExigeCategoriaLinhaEVersaoIguais()
    {
        var referencia = new Reporte
        {
            Id = Guid.NewGuid(), Tipo = "problema",
            Categoria = "horario_eta", LinhaCodigoContexto = "838",
            ModalContexto = "onibus", VersaoApp = "1.8.2-beta",
        };
        var igual = new Reporte
        {
            Id = Guid.NewGuid(), Tipo = "problema",
            Categoria = "horario_eta", LinhaCodigoContexto = "838",
            ModalContexto = "onibus", VersaoApp = "1.8.2-beta",
        };
        Assert.True(ReportesService.EhDuplicadoSugerido(referencia, igual));
        Assert.False(ReportesService.EhDuplicadoSugerido(referencia, referencia));
        igual.LinhaCodigoContexto = "855";
        Assert.False(ReportesService.EhDuplicadoSugerido(referencia, igual));
        igual.LinhaCodigoContexto = "838";
        igual.VersaoApp = "1.8.1-beta";
        Assert.False(ReportesService.EhDuplicadoSugerido(referencia, igual));
        igual.VersaoApp = "1.8.2-beta";
        igual.Categoria = "mapa";
        Assert.False(ReportesService.EhDuplicadoSugerido(referencia, igual));
        // Sem categoria nem linha, nao sugere nada.
        var fraco = new Reporte { Id = Guid.NewGuid(), Tipo = "problema" };
        Assert.False(ReportesService.EhDuplicadoSugerido(fraco, igual));
    }

    [Fact]
    public void EstatisticasPorCategoriaECanalOta()
    {
        var diagnostico = ReportesFormulario.MontarDiagnosticoJson(
            new DiagnosticoDto(Versao: 2, CanalOta: "production",
                UpdateIdOta: "update-1"));
        var reportes = new[]
        {
            new ReporteResumo("problema", "novo", "android", "1.8.2-beta",
                Agora.AddHours(-1), null, "horario_eta", diagnostico),
            new ReporteResumo("pergunta", "lido", "android", "1.8.2-beta",
                Agora.AddHours(-2), null, "duvida_uso", diagnostico),
            new ReporteResumo("linha_faltando", "novo", "android", "1.8.1-beta",
                Agora.AddHours(-3), null, null, null),
        };
        var foto = PainelReportes.Agregar(reportes, dias: 7, Agora);
        Assert.Equal(1, foto.PorCategoria!
            .Single(c => c.Chave == "horario_eta").Total);
        Assert.Equal(1, foto.PorCategoria!
            .Single(c => c.Chave == "não informado").Total);
        Assert.Equal(2, foto.PorCanalOta!
            .Single(c => c.Chave == "production").Total);
        Assert.Equal(2, foto.PorUpdateOta!
            .Single(c => c.Chave == "update-1").Total);
        Assert.Equal(1, foto.PorTipo.Single(c => c.Chave == "pergunta").Total);
        Assert.Equal(1, foto.PorTipo
            .Single(c => c.Chave == "linha_faltando").Total);
        Assert.Equal(1, foto.PorDia[^1].Pergunta);
        Assert.Equal(1, foto.PorDia[^1].LinhaFaltando);
    }

    [Fact]
    public void RetencaoCorteRespeitaDiasEZeroDesliga()
    {
        Assert.Equal(Agora.AddDays(-180),
            ReportesService.CorteRetencao(Agora, 180));
        Assert.Null(ReportesService.CorteRetencao(Agora, 0));
        Assert.Equal(180, new ReportesOptions().RetencaoDias());
    }

    [Fact]
    public void DiscordTrazCategoriaContextoOtaELinkDoPainel()
    {
        var reporte = ReportesService.MontarReporte(
            PedidoGuiado(), Agora, Guid.NewGuid());
        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(
            NotificadorReportesDiscord.MontarPayload(
                reporte, "https://painel.exemplo.com/")));
        var embed = doc.RootElement.GetProperty("embeds")[0];
        Assert.Equal($"https://painel.exemplo.com/reportes/{reporte.Id}",
            embed.GetProperty("url").GetString());
        var campos = embed.GetProperty("fields").EnumerateArray()
            .ToDictionary(c => c.GetProperty("name").GetString()!,
                c => c.GetProperty("value").GetString());
        Assert.Equal("Veículo não passou", campos["Categoria"]);
        Assert.Contains("linha 838", campos["Contexto"]);
        Assert.Equal("mapa", campos["Última tela"]);
        Assert.Contains("production", campos["OTA"]);
        Assert.Contains("update-1", campos["OTA"]);
        // Sem base configurada ou com http, sem link.
        Assert.Null(NotificadorReportesDiscord.LinkAdmin(null, reporte.Id));
        Assert.Null(NotificadorReportesDiscord.LinkAdmin(
            "http://painel.exemplo.com", reporte.Id));
    }
}
