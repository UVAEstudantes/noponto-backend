using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Jae;
using NoPonto.Data.Repositories;

namespace NoPonto.API.Controllers;

// Demanda Jaé importada (perfil de 8 semanas, D-1 validado): perfil
// horário por linha, movimento de estação BRT, lotação inferida
// cruzando embarques com a frequência GPS e aceitação do Jaé como
// pagamento inferida da presença de embarques. Tudo rotulado como
// inferido/histórico: embarque não é ocupação e nada aqui é tempo
// real. Sem importação vigente, as leituras respondem 404 e o app
// simplesmente não mostra o recurso.
[ApiController]
[Produces("application/json")]
public sealed class JaeController(JaeRepository repository) : ControllerBase
{
    /// <summary>
    /// Importa o perfil agregado coletado fora de produção e
    /// substitui o anterior por inteiro. Validação dura: perfil
    /// inválido não toca o que já está no banco.
    /// </summary>
    [HttpPost("admin/jae/importar")]
    [ApiExplorerSettings(GroupName = "admin")]
    [ProducesResponseType(typeof(JaeImportacaoResultado), 200)]
    [ProducesResponseType(typeof(ProblemDetails), 400)]
    public async Task<ActionResult<JaeImportacaoResultado>> Importar(
        JaeImportacao importacao, CancellationToken ct)
    {
        if (JaePerfil.Validar(importacao) is { } erro)
            return BadRequest(new ProblemDetails { Status = 400, Title = erro });
        return Ok(await repository.ImportarAsync(importacao, ct));
    }

    /// <summary>
    /// Perfil da linha com lotação inferida: 24 horas por tipo de
    /// dia, embarques médios por dia, viagens por hora da frequência
    /// GPS quando há amostra e faixa qualitativa. 404 se a linha não
    /// tem embarque Jaé na janela (ou nada foi importado).
    /// </summary>
    [HttpGet("jae/linhas/{codigo}/lotacao")]
    [ProducesResponseType(typeof(JaeLotacaoResposta), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<JaeLotacaoResposta>> LotacaoLinha(
        string codigo, CancellationToken ct)
    {
        Response.Headers.CacheControl = "public, max-age=3600";
        var janela = await repository.JanelaAsync(ct);
        if (janela is null) return NotFound();
        var celulas = await repository.PerfilDoServicoAsync(codigo, null, ct);
        // Estação BRT não é linha: ela responde na rota de estações.
        celulas = celulas
            .Where(c => !JaePerfil.EhEstacaoBrt(c.Modo, c.Servico)).ToArray();
        if (celulas.Count == 0) return NotFound();
        var viagens = await repository.ViagensPorHoraAsync(codigo, ct);
        return Ok(JaeLotacaoResposta.De(codigo, celulas, viagens, janela));
    }

    /// <summary>
    /// Aceitação do Jaé como pagamento, inferida da presença de
    /// embarques na janela importada. Não é cadastro curado: linha
    /// nova ou sem embarque responde aceitaJaeInferido=false.
    /// </summary>
    [HttpGet("jae/linhas/{codigo}/pagamento")]
    [ProducesResponseType(typeof(JaePagamentoResposta), 200)]
    public async Task<ActionResult<JaePagamentoResposta>> PagamentoLinha(
        string codigo, CancellationToken ct)
    {
        Response.Headers.CacheControl = "public, max-age=3600";
        var janela = await repository.JanelaAsync(ct);
        IReadOnlyList<JaeCelula> celulas = janela is null
            ? []
            : await repository.PerfilDoServicoAsync(codigo, null, ct);
        var linha = celulas
            .Where(c => !JaePerfil.EhEstacaoBrt(c.Modo, c.Servico)).ToArray();
        return Ok(new JaePagamentoResposta(
            codigo, linha.Length > 0,
            linha.Select(c => c.Modo).Distinct().ToArray(),
            linha.Sum(c => c.Passageiros),
            janela?.JanelaInicio, janela?.JanelaFim,
            "inferido dos embarques Jaé na janela; não é cadastro curado"));
    }

    /// <summary>Estações BRT com embarque na janela, da mais movimentada.</summary>
    [HttpGet("jae/brt/estacoes")]
    [ProducesResponseType(typeof(JaeEstacoesResposta), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<JaeEstacoesResposta>> EstacoesBrt(
        CancellationToken ct)
    {
        Response.Headers.CacheControl = "public, max-age=3600";
        var janela = await repository.JanelaAsync(ct);
        if (janela is null) return NotFound();
        var estacoes = await repository.EstacoesBrtAsync(ct);
        return Ok(new JaeEstacoesResposta(
            janela.JanelaInicio, janela.JanelaFim, janela.ImportadoEmUtc,
            estacoes.Select(e => new JaeEstacaoResumoResposta(
                e.Servico, e.Descricao, e.Passageiros)).ToArray()));
    }

    /// <summary>
    /// Movimento típico da estação BRT: embarques médios por dia em
    /// 24 horas por tipo de dia e faixa relativa ao pico da estação.
    /// Código é o do Jaé (ex.: TBTIG). 404 se não existe na janela.
    /// </summary>
    [HttpGet("jae/brt/estacoes/{codigo}")]
    [ProducesResponseType(typeof(JaeLotacaoResposta), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<JaeLotacaoResposta>> EstacaoBrt(
        string codigo, CancellationToken ct)
    {
        Response.Headers.CacheControl = "public, max-age=3600";
        var janela = await repository.JanelaAsync(ct);
        if (janela is null) return NotFound();
        var celulas = await repository.PerfilDoServicoAsync(codigo, "BRT", ct);
        if (celulas.Count == 0
            || !JaePerfil.EhEstacaoBrt(celulas[0].Modo, celulas[0].Servico))
            return NotFound();
        return Ok(JaeLotacaoResposta.De(codigo, celulas,
            new Dictionary<(string, int), double>(), janela));
    }

    /// <summary>
    /// Perfil de lotação da tela da linha, na mesma chave da
    /// frequência: resolve a linha pelo padrão e, no BRT com parada
    /// selecionada, a estação do Jaé pelo nome da parada. Sem
    /// importação, sem perfil da linha ou estação sem casamento
    /// único, 404 e a série some do gráfico.
    /// </summary>
    [HttpGet("jae/perfil-lotacao/por-padrao-versao/{padraoVersaoId:guid}")]
    [ProducesResponseType(typeof(JaePerfilLotacaoResposta), 200)]
    [ProducesResponseType(404)]
    public async Task<ActionResult<JaePerfilLotacaoResposta>>
        PerfilLotacaoPorPadraoVersao(Guid padraoVersaoId,
            [FromQuery] Guid? paradaId, CancellationToken ct)
    {
        Response.Headers.CacheControl = "public, max-age=3600";
        var janela = await repository.JanelaAsync(ct);
        if (janela is null) return NotFound();
        var identidade = await repository.IdentidadeDoPadraoAsync(
            padraoVersaoId, paradaId, ct);
        if (identidade is null) return NotFound();

        var ehBrt = string.Equals(identidade.Modal, "BRT",
            StringComparison.OrdinalIgnoreCase);
        if (ehBrt && paradaId is not null)
        {
            if (identidade.ParadaNome is null) return NotFound();
            var estacoes = await repository.EstacoesBrtAsync(ct);
            var codigoEstacao = JaePerfil.CasarEstacaoBrt(
                identidade.ParadaNome,
                estacoes.Select(e => (e.Servico, e.Descricao)));
            if (codigoEstacao is null) return NotFound();
            var celulasEstacao = await repository.PerfilDoServicoAsync(
                codigoEstacao, "BRT", ct);
            if (celulasEstacao.Count == 0) return NotFound();
            var lotacaoEstacao = JaeLotacaoResposta.De(codigoEstacao,
                celulasEstacao,
                new Dictionary<(string, int), double>(), janela);
            return Ok(JaePerfilLotacaoResposta.De(padraoVersaoId,
                paradaId, identidade, "estacao", codigoEstacao,
                lotacaoEstacao, janela));
        }

        // Modo junto do código: ônibus e van dividem numeração no
        // Jaé e o perfil de um não pode entrar na tela do outro.
        var celulas = await repository.PerfilDoServicoAsync(
            identidade.CodigoLinha, identidade.Modal, ct);
        celulas = celulas
            .Where(c => !JaePerfil.EhEstacaoBrt(c.Modo, c.Servico))
            .ToArray();
        if (celulas.Count == 0) return NotFound();
        var viagens = await repository.ViagensPorHoraAsync(
            identidade.CodigoLinha, ct);
        var lotacao = JaeLotacaoResposta.De(identidade.CodigoLinha,
            celulas, viagens, janela);
        return Ok(JaePerfilLotacaoResposta.De(padraoVersaoId, paradaId,
            identidade, "linha", null, lotacao, janela));
    }
}

public sealed record JaePagamentoResposta(
    string Codigo, bool AceitaJaeInferido, IReadOnlyList<string> Modos,
    long PassageirosJanela, DateOnly? JanelaInicio, DateOnly? JanelaFim,
    string Base);

public sealed record JaeEstacoesResposta(
    DateOnly JanelaInicio, DateOnly JanelaFim, DateTimeOffset ImportadoEmUtc,
    IReadOnlyList<JaeEstacaoResumoResposta> Estacoes);

public sealed record JaeEstacaoResumoResposta(
    string Codigo, string Nome, long PassageirosJanela);

public sealed record JaeLotacaoResposta(
    string Codigo, string Modo, string Descricao,
    bool AceitaJaeInferido,
    DateOnly JanelaInicio, DateOnly JanelaFim, DateTimeOffset ImportadoEmUtc,
    // Como a faixa foi calculada: "frequencia" quando há viagens/hora
    // do GPS na célula, "relativa" quando é só posição no pico.
    string Base,
    IReadOnlyList<JaeTipoDiaResposta> TiposDia)
{
    public static JaeLotacaoResposta De(string codigo,
        IReadOnlyList<JaeCelula> celulas,
        IReadOnlyDictionary<(string TipoDia, int Hora), double> viagensPorHora,
        JaeJanela janela)
    {
        var tipos = JaePerfil.TiposDia.Select(tipo =>
        {
            var doTipo = celulas.Where(c => c.TipoDia == tipo).ToArray();
            var porHora = doTipo.GroupBy(c => c.Hora).ToDictionary(
                g => g.Key,
                g => (Passageiros: g.Sum(c => c.Passageiros),
                      Dias: g.Max(c => c.Dias)));
            var embarquesDia = porHora.ToDictionary(
                kv => kv.Key,
                kv => kv.Value.Dias > 0
                    ? (double)kv.Value.Passageiros / kv.Value.Dias : 0);
            var pico = embarquesDia.Count == 0 ? 0 : embarquesDia.Values.Max();
            var horas = Enumerable.Range(0, 24).Select(hora =>
            {
                // Hora sem célula na janela é ausência de medida, não
                // zero nem faixa tranquila inventada.
                if (!embarquesDia.TryGetValue(hora, out var embarques))
                    return new JaeHoraResposta(hora, null, null, null,
                        null, true);
                double? viagens = viagensPorHora.TryGetValue((tipo, hora),
                    out var v) ? v : null;
                double? porViagem = viagens is > 0
                    ? Math.Round(embarques / viagens.Value, 1) : null;
                return new JaeHoraResposta(hora, Math.Round(embarques, 1),
                    viagens, porViagem,
                    JaePerfil.FaixaLotacao(porViagem, embarques, pico),
                    false);
            }).ToArray();
            return new JaeTipoDiaResposta(tipo,
                doTipo.Length == 0 ? 0 : doTipo.Max(c => c.Dias), horas);
        }).ToArray();
        var primeira = celulas[0];
        return new JaeLotacaoResposta(codigo, primeira.Modo,
            primeira.Descricao, true, janela.JanelaInicio, janela.JanelaFim,
            janela.ImportadoEmUtc,
            viagensPorHora.Count > 0 ? "frequencia" : "relativa", tipos);
    }
}

public sealed record JaeTipoDiaResposta(
    string TipoDia, int Dias, IReadOnlyList<JaeHoraResposta> Horas);

public sealed record JaeHoraResposta(
    int Hora, double? EmbarquesDia, double? ViagensPorHora,
    double? EmbarquesPorViagem, string? Faixa, bool Medindo);

// Contrato da tela da linha, na mesma chave da frequência
// (por-padrao-versao): o app não conhece código de serviço do Jaé.
// Escopo "linha" é o perfil da linha aberta (ônibus, BRT sem
// estação, van); escopo "estacao" é a catraca da estação BRT
// selecionada, casada pelo nome da parada. Tipos de dia são os do
// gráfico (util/sabado/domingo); feriado fica nas rotas por código.
public sealed record JaePerfilLotacaoResposta(
    Guid PadraoVersaoId, Guid? ParadaId, string CodigoLinha,
    string Modal, string Escopo, string? CodigoEstacaoJae,
    DateTimeOffset AtualizadoEmUtc, DateOnly BaseAte,
    DateOnly JanelaInicio,
    IReadOnlyList<JaePerfilTipoDiaResposta> TiposDia)
{
    public static JaePerfilLotacaoResposta De(Guid padraoVersaoId,
        Guid? paradaId, JaePadraoIdentidade identidade, string escopo,
        string? codigoEstacaoJae, JaeLotacaoResposta lotacao,
        JaeJanela janela) =>
        new(padraoVersaoId, paradaId, identidade.CodigoLinha,
            identidade.Modal, escopo, codigoEstacaoJae,
            janela.ImportadoEmUtc, janela.JanelaFim, janela.JanelaInicio,
            lotacao.TiposDia
                .Where(t => t.TipoDia != "feriado")
                .Select(t => new JaePerfilTipoDiaResposta(t.TipoDia,
                    t.Horas.Select(h => new JaePerfilHoraResposta(
                        h.Hora, h.EmbarquesDia, h.EmbarquesPorViagem,
                        h.Faixa, t.Dias, h.Medindo)).ToArray()))
                .ToArray());
}

public sealed record JaePerfilTipoDiaResposta(
    string TipoDia, IReadOnlyList<JaePerfilHoraResposta> Horas);

public sealed record JaePerfilHoraResposta(
    int Hora, double? EmbarquesPorHora, double? EmbarquesPorViagem,
    string? NivelLotacao, int AmostraDias, bool Medindo);
