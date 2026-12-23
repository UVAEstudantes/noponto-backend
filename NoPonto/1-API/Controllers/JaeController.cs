using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Jae;
using NoPonto.Data.Repositories;

namespace NoPonto.API.Controllers;

// Demanda Jaé importada (janela móvel de 8 a 12 semanas, D-1
// validado): perfil horário por linha, embarques de estação BRT,
// índice de movimento de embarque cruzando os embarques da janela
// só com viagens GPS das mesmas datas e aceitação do Jaé como
// pagamento inferida da presença de embarques. Tudo rotulado como
// histórico: embarque por viagem é movimento, não ocupação, e nada
// aqui é tempo real. Sem importação vigente, as leituras respondem
// 404 e o app simplesmente não mostra o recurso.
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
        if (JaePerfil.Validar(importacao, HojeRio()) is { } erro)
            return BadRequest(new ProblemDetails { Status = 400, Title = erro });
        return Ok(await repository.ImportarAsync(importacao, ct));
    }

    private static DateOnly HojeRio() => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,
            TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo"))
            .DateTime);

    /// <summary>
    /// Cobertura do perfil para o painel: janela vigente e idade
    /// dela, limiares congelados vigentes, células de linha por
    /// modal/tipo de dia com e sem viagens GPS nas datas da janela
    /// e quantas fecham o índice, e o alcance da tabela diária GPS.
    /// Sem importação responde a estrutura vazia, para o painel
    /// mostrar "sem perfil" em vez de erro.
    /// </summary>
    [HttpGet("admin/jae/cobertura")]
    [ApiExplorerSettings(GroupName = "admin")]
    [ProducesResponseType(typeof(JaeCoberturaResposta), 200)]
    public async Task<ActionResult<JaeCoberturaResposta>> Cobertura(
        CancellationToken ct)
    {
        var janela = await repository.JanelaAsync(ct);
        var gps = await repository.CoberturaGpsAsync(janela, ct);
        var celulas = janela is null
            ? []
            : await repository.CoberturaCelulasAsync(janela, ct);
        return Ok(JaeCoberturaResposta.De(janela, celulas, gps, HojeRio()));
    }

    /// <summary>
    /// Perfil da linha com movimento de embarque: 24 horas por tipo de
    /// dia, embarques médios por dia e, quando há viagens GPS nas
    /// mesmas datas da janela com amostra e cobertura suficientes,
    /// embarques por viagem e faixa de movimento. 404 se a linha não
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
        var viagens = await repository.ViagensNasDatasAsync(
            codigo, janela, ct);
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
            new Dictionary<(string, int), JaeViagensCelula>(), janela));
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
            // Estação é catraca: embarques só, sem índice de linha.
            var lotacaoEstacao = JaeLotacaoResposta.De(codigoEstacao,
                celulasEstacao,
                new Dictionary<(string, int), JaeViagensCelula>(), janela);
            return Ok(JaePerfilLotacaoResposta.De(padraoVersaoId,
                paradaId, identidade, "estacao", codigoEstacao,
                lotacaoEstacao, janela));
        }

        // Modo junto do código: ônibus e van dividem numeração no
        // Jaé e o perfil de um não pode entrar na tela do outro.
        // Ônibus e BRT são a exceção: o mesmo serviço pode vir nos
        // dois modos (alimentadora como BRT, ESP01 só como BRT) e
        // a combinação só aceita célula do outro modo com a mesma
        // descrição, nunca código igual de outra linha.
        var celulas = await repository.PerfilDoServicoAsync(
            identidade.CodigoLinha, identidade.Modal, ct);
        var outroModal = identidade.Modal switch
        {
            "Ônibus" => "BRT",
            "BRT" => "Ônibus",
            _ => null
        };
        if (outroModal is not null)
        {
            var doOutroModal = await repository.PerfilDoServicoAsync(
                identidade.CodigoLinha, outroModal, ct);
            celulas = JaePerfil.CombinarCelulasLinha(
                identidade.NomeLinha, celulas, doOutroModal);
        }
        celulas = celulas
            .Where(c => !JaePerfil.EhEstacaoBrt(c.Modo, c.Servico))
            .ToArray();
        if (celulas.Count == 0) return NotFound();
        var viagens = await repository.ViagensNasDatasAsync(
            identidade.CodigoLinha, janela, ct);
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
    int JanelaDias,
    // "movimento" quando alguma célula fechou o índice com viagens
    // das mesmas datas; "embarques" quando só há embarques.
    string Base,
    // Limiares absolutos congelados do modal e a versão deles:
    // importação nova não move a régua.
    string LimiaresVersao,
    double? LimiarModeradoMovimento, double? LimiarMuitoMovimento,
    IReadOnlyList<JaeTipoDiaResposta> TiposDia)
{
    public static JaeLotacaoResposta De(string codigo,
        IReadOnlyList<JaeCelula> celulas,
        IReadOnlyDictionary<(string TipoDia, int Hora), JaeViagensCelula>
            viagensNasDatas,
        JaeJanela janela)
    {
        var modo = celulas[0].Modo;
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
            var diasTipo = doTipo.Length == 0 ? 0 : doTipo.Max(c => c.Dias);
            var horas = Enumerable.Range(0, 24).Select(hora =>
            {
                // Hora sem célula na janela é ausência de medida, não
                // zero nem faixa inventada.
                if (!embarquesDia.TryGetValue(hora, out var embarques))
                    return new JaeHoraResposta(hora, null, null, null,
                        null, null, null, 0, 0, null, true);
                var indice = JaePerfil.AvaliarIndice(modo, tipo, embarques,
                    viagensNasDatas.GetValueOrDefault((tipo, hora)),
                    diasTipo);
                return new JaeHoraResposta(hora, Math.Round(embarques, 1),
                    indice.ViagensPorHora, indice.EmbarquesPorViagem,
                    JaePerfil.FaixaCompativel(indice.FaixaMovimento),
                    indice.FaixaMovimento, indice.CoberturaGps,
                    indice.AmostraViagens, indice.AmostraDiasGps,
                    indice.MotivoSemIndice, false);
            }).ToArray();
            return new JaeTipoDiaResposta(tipo, diasTipo, horas);
        }).ToArray();
        var primeira = celulas[0];
        var limiares = JaePerfil.LimiaresDoModal(modo);
        return new JaeLotacaoResposta(codigo, primeira.Modo,
            primeira.Descricao, true, janela.JanelaInicio, janela.JanelaFim,
            janela.ImportadoEmUtc,
            janela.JanelaFim.DayNumber - janela.JanelaInicio.DayNumber + 1,
            tipos.Any(t => t.Horas.Any(h => h.FaixaMovimento is not null))
                ? "movimento" : "embarques",
            JaePerfil.LimiaresVersao,
            limiares?.ModeradoAPartirDe, limiares?.MuitoAPartirDe, tipos);
    }
}

public sealed record JaeTipoDiaResposta(
    string TipoDia, int Dias, IReadOnlyList<JaeHoraResposta> Horas);

public sealed record JaeHoraResposta(
    int Hora, double? EmbarquesDia, double? ViagensPorHora,
    double? EmbarquesPorViagem,
    // Nome antigo da faixa, para cliente anterior; cliente novo usa
    // FaixaMovimento (pouco/moderado/muito movimento).
    string? Faixa, string? FaixaMovimento,
    // Fração das datas do tipo de dia na janela com viagem GPS
    // observada na célula; abaixo do mínimo o índice some.
    double? CoberturaGps, long AmostraViagens, int AmostraDiasGps,
    // Por que a célula não tem índice: sem_viagens_mesmas_datas,
    // amostra_insuficiente, cobertura_gps_baixa ou sem_limiar_modal.
    string? MotivoSemIndice, bool Medindo);

// Contrato da tela da linha, na mesma chave da frequência
// (por-padrao-versao): o app não conhece código de serviço do Jaé.
// Escopo "linha" é o perfil da linha aberta (ônibus, BRT sem
// estação, van); escopo "estacao" é a catraca da estação BRT
// selecionada, casada pelo nome da parada, só com embarques.
// Tipos de dia são os do gráfico (util/sabado/domingo); feriado
// fica nas rotas por código.
public sealed record JaePerfilLotacaoResposta(
    Guid PadraoVersaoId, Guid? ParadaId, string CodigoLinha,
    string Modal, string Escopo, string? CodigoEstacaoJae,
    DateTimeOffset AtualizadoEmUtc, DateOnly BaseAte,
    DateOnly JanelaInicio,
    // Presenca de embarques na janela infere aceitacao do Jae
    // como pagamento; a tela rotula como inferido, nao e cadastro
    // curado. Sem perfil a rota responde 404 e a tag nao aparece.
    bool AceitaJaeInferido,
    string Base, string LimiaresVersao,
    IReadOnlyList<JaePerfilTipoDiaResposta> TiposDia)
{
    public static JaePerfilLotacaoResposta De(Guid padraoVersaoId,
        Guid? paradaId, JaePadraoIdentidade identidade, string escopo,
        string? codigoEstacaoJae, JaeLotacaoResposta lotacao,
        JaeJanela janela) =>
        new(padraoVersaoId, paradaId, identidade.CodigoLinha,
            identidade.Modal, escopo, codigoEstacaoJae,
            janela.ImportadoEmUtc, janela.JanelaFim, janela.JanelaInicio,
            lotacao.AceitaJaeInferido,
            lotacao.Base, lotacao.LimiaresVersao,
            lotacao.TiposDia
                .Where(t => t.TipoDia != "feriado")
                .Select(t => new JaePerfilTipoDiaResposta(t.TipoDia,
                    t.Horas.Select(h => new JaePerfilHoraResposta(
                        h.Hora, h.EmbarquesDia, h.EmbarquesPorViagem,
                        h.Faixa, h.FaixaMovimento, h.CoberturaGps,
                        h.AmostraViagens, h.AmostraDiasGps,
                        h.MotivoSemIndice, t.Dias, h.Medindo)).ToArray()))
                .ToArray());
}

public sealed record JaePerfilTipoDiaResposta(
    string TipoDia, IReadOnlyList<JaePerfilHoraResposta> Horas);

public sealed record JaePerfilHoraResposta(
    int Hora, double? EmbarquesPorHora, double? EmbarquesPorViagem,
    // NivelLotacao é o nome antigo; FaixaMovimento é a linguagem
    // vigente (pouco/moderado/muito movimento, nunca ocupação).
    string? NivelLotacao, string? FaixaMovimento,
    double? CoberturaGps, long AmostraViagens, int AmostraDiasGps,
    string? MotivoSemIndice, int AmostraDias, bool Medindo);

// Cobertura do painel admin: idade e tamanho da janela, se ela
// está na janela móvel de 8 a 12 semanas, limiares vigentes e, por
// modal/tipo de dia, células com/sem viagens nas datas da janela e
// com índice exibível.
public sealed record JaeCoberturaResposta(
    DateTimeOffset GeradoEmUtc,
    DateOnly? JanelaInicio, DateOnly? JanelaFim,
    DateTimeOffset? ImportadoEmUtc,
    int? JanelaDias, int? IdadeJanelaDias, int? IdadeImportacaoDias,
    bool JanelaMovelValida,
    string LimiaresVersao,
    IReadOnlyList<JaeLimiaresModal> Limiares,
    long Celulas, long CelulasComViagens, long CelulasComIndice,
    long CelulasSemViagens,
    JaeCoberturaGpsResposta Gps,
    IReadOnlyList<JaeCoberturaCelulasResposta> PorModalTipoDia)
{
    public static JaeCoberturaResposta De(JaeJanela? janela,
        IReadOnlyList<JaeCoberturaCelulas> celulas, JaeCoberturaGps gps,
        DateOnly hoje) =>
        new(DateTimeOffset.UtcNow,
            janela?.JanelaInicio, janela?.JanelaFim,
            janela?.ImportadoEmUtc,
            janela is null ? null
                : janela.JanelaFim.DayNumber
                    - janela.JanelaInicio.DayNumber + 1,
            janela is null ? null
                : hoje.DayNumber - janela.JanelaFim.DayNumber,
            janela is null ? null
                : (int)(DateTimeOffset.UtcNow - janela.ImportadoEmUtc)
                    .TotalDays,
            janela is not null && JaePerfil.JanelaMovelValida(
                janela.JanelaInicio, janela.JanelaFim),
            JaePerfil.LimiaresVersao, JaePerfil.Limiares,
            celulas.Sum(c => c.Celulas),
            celulas.Sum(c => c.CelulasComViagens),
            celulas.Sum(c => c.CelulasComIndice),
            celulas.Sum(c => c.CelulasSemViagens),
            new JaeCoberturaGpsResposta(gps.PrimeiraData, gps.UltimaData,
                gps.DatasNaJanela, gps.CelulasDiariasNaJanela),
            celulas.Select(c => new JaeCoberturaCelulasResposta(
                c.Modo, c.TipoDia, c.Celulas, c.CelulasComViagens,
                c.CelulasComIndice, c.CelulasSemViagens)).ToArray());
}

public sealed record JaeCoberturaGpsResposta(
    DateOnly? PrimeiraData, DateOnly? UltimaData,
    long DatasNaJanela, long CelulasDiariasNaJanela);

public sealed record JaeCoberturaCelulasResposta(
    string Modo, string TipoDia, long Celulas, long CelulasComViagens,
    long CelulasComIndice, long CelulasSemViagens);
