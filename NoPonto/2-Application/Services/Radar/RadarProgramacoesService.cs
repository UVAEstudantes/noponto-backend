using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NoPonto.Data.Repositories;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Radar;

public sealed record RadarProgramacaoRequest
{
    [Required, StringLength(80, MinimumLength = 1)] public string Nome { get; init; } = "";
    [Required, StringLength(100)] public string Fuso { get; init; } = "";
    public TimeOnly HoraLocal { get; init; }
    public DateOnly? DataLocal { get; init; }
    [Required, MaxLength(7)] public DayOfWeek[] Dias { get; init; } = [];
    public bool Ativa { get; init; } = true;
    public long RevisaoEsperada { get; init; }
    // Mudanca estrutural (parada ou linhas) durante a sessao originada
    // desta programacao so entra na sessao corrente com confirmacao;
    // sem ela vale so para as proximas ocorrencias.
    public bool ConfirmarEstrutural { get; init; }
    [Required] public RadarConfigurarRequest Configuracao { get; init; } = new();
}

public sealed record RadarProgramacaoResponse(Guid Id, string Nome, string Fuso, TimeOnly HoraLocal,
    DateOnly? DataLocal, DayOfWeek[] Dias, string Estado, RadarConfigurarRequest Configuracao,
    DateTimeOffset? ProximaExecucaoUtc, DateTimeOffset? UltimaOcorrenciaUtc, string? UltimoResultado, long Revisao,
    string? EstadoOcorrencia = null, string? MotivoOcorrencia = null,
    DateTimeOffset? FimOcorrenciaUtc = null,
    bool AplicouNaSessaoAtiva = false, bool Estrutural = false)
{
    internal static RadarProgramacaoResponse From(RadarProgramacao p,
        RadarEstadoOcorrencia? ocorrencia = null) => new(p.Id, p.Nome, p.Fuso,
        p.HoraLocal, p.DataLocal, p.Dias.Select(x => (DayOfWeek)x).ToArray(), p.Estado,
        JsonSerializer.Deserialize<RadarConfigurarRequest>(p.Configuracao, RadarService.Json)!,
        p.ProximaExecucaoUtc, ocorrencia?.UltimaOcorrenciaUtc ?? p.UltimaOcorrenciaUtc,
        p.UltimoResultado, p.Revisao,
        ocorrencia?.Estado, ocorrencia?.Motivo, ocorrencia?.FimOcorrenciaUtc);
}

// OcorrenciaUtc obrigatoria: sem ela o pulo cairia na proxima ocorrencia
// qualquer que fosse, e repetir um pulo ja feito pularia a seguinte. Com
// ela, so pula aquela; se a programacao foi editada ou a ocorrencia ja
// comecou, nao pula outra no lugar. O app sempre manda (toast, acao da
// notificacao e pendente nativo carregam o instante da ocorrencia).
public sealed record RadarPularOcorrenciaRequest
{
    public DateTimeOffset? OcorrenciaUtc { get; init; }
}

public sealed record RadarPularOcorrenciaResponse(Guid ProgramacaoId, DateTimeOffset? OcorrenciaUtc,
    bool Pulada, string Estado, DateTimeOffset? ProximaExecucaoUtc);

// Pulo pelo botao Silenciar com o processo morto: sem credencial, o token
// assinado do aviso previo autoriza somente esta ocorrencia (ver
// RadarAvisoPrevioToken). ToString redigido para o token nao ir a log.
public sealed record RadarPularOcorrenciaAssinadoRequest
{
    public DateTimeOffset OcorrenciaUtc { get; init; }
    public string Token { get; init; } = "";
    public override string ToString() => "RadarPularOcorrenciaAssinadoRequest(redacted)";
}

// Antecipar a ocorrencia do aviso previo: ativa a sessao agora, com fim
// no horario normal (inicio programado + 1h). OcorrenciaUtc opcional no
// caminho autenticado (toast em primeiro plano): sem ela vale a proxima
// ocorrencia, se estiver na janela. Com ela, so antecipa aquela.
public sealed record RadarAnteciparOcorrenciaRequest
{
    public DateTimeOffset? OcorrenciaUtc { get; init; }
}

// Antecipar com o processo morto: token assinado proprio da acao
// antecipar, no mesmo padrao do silenciar. ToString redigido.
public sealed record RadarAnteciparOcorrenciaAssinadoRequest
{
    public DateTimeOffset OcorrenciaUtc { get; init; }
    public string Token { get; init; } = "";
    public override string ToString() => "RadarAnteciparOcorrenciaAssinadoRequest(redacted)";
}

// Status: ativada (esta chamada ativou; InicioUtc e o comeco real da
// sessao e FimUtc o fim normal), ja_ativada (repeticao idempotente, sem
// estender), sessao_ja_ativa (outra sessao ativa; ocorrencia nao
// consumida, executor tenta no horario), pulada, cedo_demais (antes da
// janela de 30 min), expirada (fim normal ja passou), ocorrencia_invalida
// (editada, pausada ou nao e a proxima) e credencial_invalida (token
// assinado valido, mas a instalacao nao existe mais no store; ocorrencia
// nao consumida). Todos com HTTP 200; 401 so token/credencial invalido,
// 404 programacao inexistente, 422 contexto sem equivalente e 429/503
// transitorios seguem o padrao RadarException do controller.
public sealed record RadarAnteciparOcorrenciaResponse(Guid ProgramacaoId,
    DateTimeOffset? OcorrenciaUtc, string Status, Guid? SessaoId,
    DateTimeOffset? InicioUtc, DateTimeOffset? FimUtc, bool PushDisponivel,
    string Estado, DateTimeOffset? ProximaExecucaoUtc,
    RadarSessaoAtivaInfo? SessaoAtiva = null);

public sealed class RadarProgramacoesService(IRadarService auth, RadarService radar,
    RadarProgramacoesRepository repository, TimeProvider clock,
    RadarTokenProtector protector,
    ILogger<RadarProgramacoesService>? logger = null,
    RadarProgramacoesExecutor? executor = null,
    IOptions<RadarOptions>? options = null)
{
    public async Task<RadarProgramacaoResponse> BuscarAsync(string credential, Guid id, CancellationToken ct)
    {
        var owner = await auth.InstalacaoAsync(credential, false, ct);
        var p = await repository.BuscarAsync(owner.InstalacaoId, id, ct)
            ?? throw new RadarException(404, "programacao_inexistente");
        return (await ResponderAsync([p], credential, ct))[0];
    }

    public async Task<RadarProgramacaoResponse[]> ListarAsync(string credential, CancellationToken ct)
    {
        var owner = await auth.InstalacaoAsync(credential, false, ct);
        return await ResponderAsync(
            await repository.ListarAsync(owner.InstalacaoId, ct), credential, ct);
    }

    // Estado real da ocorrencia para o card: sessao ativa da propria
    // programacao e executando; ocorrencia vencida aguardando sessao ou
    // retry e aguardando com o fim original; o resto deriva do ultimo
    // resultado e da proxima ocorrencia.
    internal async Task<RadarProgramacaoResponse[]> ResponderAsync(
        IReadOnlyList<RadarProgramacao> programacoes, string credential, CancellationToken ct)
    {
        if (programacoes.Count == 0) return [];
        RadarSessaoResponse? sessao = null;
        try { sessao = await auth.ConsultarAsync(credential, ct); }
        catch (RadarException e) when (e.Status >= 500)
        {
            logger?.LogWarning(
                "Radar programacoes: sessao indisponivel para derivar estado ({Codigo}).",
                e.Codigo);
        }
        var ocorrencias = programacoes
            .Where(p => p.ProximaExecucaoUtc.HasValue)
            .Select(p => p.ProximaExecucaoUtc!.Value).Distinct().ToArray();
        var execucoes = ocorrencias.Length == 0 ? []
            : await repository.ListarExecucoesAsync(
                programacoes.Select(p => p.Id).ToArray(), ocorrencias, ct);
        var resultados = execucoes.ToDictionary(
            x => (x.ProgramacaoId, x.OcorrenciaUtc), x => x.Resultado);
        var agora = clock.GetUtcNow();
        var janela = options?.Value.JanelaValidadeOcorrenciaMinutos ?? 15;
        return programacoes.Select(p => RadarProgramacaoResponse.From(p,
            RadarOcorrenciaEstado.Derivar(p,
                p.ProximaExecucaoUtc is { } proxima
                    && resultados.TryGetValue((p.Id, proxima), out var resultado)
                    ? resultado : null,
                sessao, agora, janela))).ToArray();
    }

    public async Task<RadarProgramacaoResponse> SalvarAsync(string credential, Guid? id,
        RadarProgramacaoRequest r, CancellationToken ct)
    {
        var owner = await auth.InstalacaoAsync(credential, false, ct);
        if (string.IsNullOrWhiteSpace(r.Nome) || r.Nome.Length > 80 || r.Dias is null
            || r.Dias.Length > 7 || r.Dias.Distinct().Count() != r.Dias.Length || r.Configuracao is null
            || r.Configuracao.SessaoId.HasValue || r.Configuracao.RevisaoEsperada != 0
            || (id.HasValue ? r.RevisaoEsperada < 1 : r.RevisaoEsperada != 0))
            throw new RadarException(400, "programacao_invalida");
        var agenda = new RadarAgendaHorario(r.Fuso, r.HoraLocal, r.DataLocal, r.Dias);
        var now = clock.GetUtcNow();
        var next = agenda.Proxima(now);
        if (r.Ativa && next is null && !id.HasValue)
            throw new RadarException(422, "horario_sem_ocorrencia_futura");
        // Pausar nao valida contexto: dado operacional republicado nao
        // pode impedir o usuario de desligar a programacao. Ativa
        // remapeia contexto de versao republicada para a versao atual
        // do mesmo padrao e grava ja remapeado, em vez de devolver 422
        // para uma programacao que so ficou velha.
        var configuracao = r.Ativa
            ? await radar.RemapearEValidarAsync(r.Configuracao, ct)
            : r.Configuracao;
        await using var transaction = await repository.BloquearInstalacaoAsync(owner.InstalacaoId, ct);
        var p = id.HasValue ? await repository.BuscarAsync(owner.InstalacaoId, id.Value, ct)
            ?? throw new RadarException(404, "programacao_inexistente")
            : new RadarProgramacao { Id = Guid.NewGuid(), InstalacaoId = owner.InstalacaoId };
        if (id.HasValue && p.Revisao != r.RevisaoEsperada)
            throw new RadarException(409, "revisao_desatualizada");
        // Edicao durante a sessao originada desta programacao: sessao e
        // configuracao anterior sao lidas sob o mesmo lock do executor,
        // para a ativacao concorrente nao ser sobrescrita em silencio.
        RadarSessaoResponse? sessaoAtual = null;
        var estrutural = false;
        if (id.HasValue)
        {
            var anterior = JsonSerializer.Deserialize<RadarConfigurarRequest>(
                p.Configuracao, RadarService.Json);
            estrutural = anterior is not null && EhEstrutural(anterior, configuracao);
            var mesmaAgenda = p.Fuso == r.Fuso && p.HoraLocal == r.HoraLocal
                && p.DataLocal == r.DataLocal
                && p.Dias.SequenceEqual(r.Dias.Select(x => (int)x));
            // Ocorrencia vencida aguardando sessao ou retry nao se perde
            // ao editar sem mudar a agenda: a proxima continua sendo ela.
            if (r.Ativa && mesmaAgenda && p.ProximaExecucaoUtc is { } pendente
                && pendente <= now)
                next = pendente;
            if (r.Ativa && next is null)
                throw new RadarException(422, "horario_sem_ocorrencia_futura");
            try { sessaoAtual = await auth.ConsultarAsync(credential, ct); }
            catch (RadarException e) when (e.Status >= 500)
            {
                logger?.LogWarning(
                    "Radar programacao {ProgramacaoId}: sessao indisponivel na edicao ({Codigo}).",
                    p.Id, e.Codigo);
            }
        }
        var existentes = await repository.ListarAsync(owner.InstalacaoId, ct);
        if (!id.HasValue && existentes.Count >= 20) throw new RadarException(422, "limite_de_programacoes");
        if (r.Ativa && existentes.Any(x => x.Id != p.Id && x.Estado == "ativa"
            && RadarAgendaConflitos.Sobrepoe(agenda, Agenda(x), now)))
            throw new RadarException(409, "horarios_sobrepostos");
        // Pausar tambem encerra a sessao da ocorrencia ja ativada, igual a
        // excluir; capturado antes de sobrescrever a proxima execucao.
        var sessoes = id.HasValue && !r.Ativa ? SessoesDaProgramacao(p, now) : [];
        p.Nome = r.Nome.Trim();
        p.Fuso = r.Fuso;
        p.HoraLocal = r.HoraLocal;
        p.DataLocal = r.DataLocal;
        p.Dias = r.Dias.Select(x => (int)x).ToArray();
        p.Configuracao = JsonSerializer.Serialize(configuracao, RadarService.Json);
        p.Estado = r.Ativa ? "ativa" : "pausada";
        p.ProximaExecucaoUtc = r.Ativa ? next : null;
        if (id.HasValue) p.Revisao++;
        else repository.Adicionar(p);
        await repository.SalvarAsync(ct);
        await transaction.CommitAsync(ct);
        if (sessoes.Length > 0)
            await EncerrarSessaoDaProgramacaoAsync(credential, p.Id, sessoes, ct);
        // Aplica na sessao corrente somente se ela nasceu desta
        // programacao, preservando inicio e fim. Estrutural sem
        // confirmacao fica so para as proximas ocorrencias; sessao de
        // outra origem nunca e tocada.
        var aplicou = false;
        if (sessaoAtual is { Estado: "ativa" } && sessaoAtual.ProgramacaoId == p.Id)
        {
            if (!r.Ativa) aplicou = true;
            else if (!estrutural || r.ConfirmarEstrutural)
            {
                if (MesmaConfiguracao(sessaoAtual, configuracao)) aplicou = true;
                else
                {
                    try
                    {
                        await radar.ConfigurarAsync(credential, configuracao with
                        {
                            SessaoId = sessaoAtual.SessaoId,
                            RevisaoEsperada = sessaoAtual.Revisao
                        }, false, ct);
                        aplicou = true;
                    }
                    catch (RadarException e)
                    {
                        logger?.LogWarning(
                            "Radar programacao {ProgramacaoId}: edicao nao aplicada na sessao ativa ({Codigo}).",
                            p.Id, e.Codigo);
                    }
                }
            }
        }
        var resposta = (await ResponderAsync([p], credential, ct))[0];
        return resposta with
        {
            AplicouNaSessaoAtiva = aplicou,
            Estrutural = estrutural
        };
    }

    // Estrutural e trocar parada, linhas ou contextos (linha, sentido
    // ou padrao); versao republicada do mesmo padrao, antecedencia e
    // prioritarias sao compativeis com a sessao corrente.
    internal static bool EhEstrutural(RadarConfigurarRequest anterior,
        RadarConfigurarRequest nova)
        => anterior.ParadaId != nova.ParadaId
            || !anterior.LinhasSelecionadas.ToHashSet().SetEquals(nova.LinhasSelecionadas)
            || !anterior.Contextos
                .Select(c => (c.LinhaId, c.SentidoId, c.PadraoOperacionalId)).ToHashSet()
                .SetEquals(nova.Contextos
                    .Select(c => (c.LinhaId, c.SentidoId, c.PadraoOperacionalId)));

    private static bool MesmaConfiguracao(RadarSessaoResponse sessao,
        RadarConfigurarRequest configuracao)
        => sessao.ParadaId == configuracao.ParadaId
            && sessao.Contextos.SequenceEqual(configuracao.Contextos)
            && sessao.LinhasSelecionadas.SequenceEqual(configuracao.LinhasSelecionadas)
            && sessao.LinhasPrioritarias.SequenceEqual(configuracao.LinhasPrioritarias)
            && sessao.AntecedenciaMinutos == configuracao.AntecedenciaMinutos;

    public async Task RemoverAsync(string credential, Guid id, long revisao, CancellationToken ct)
    {
        var owner = await auth.InstalacaoAsync(credential, false, ct);
        await using var transaction = await repository.BloquearInstalacaoAsync(owner.InstalacaoId, ct);
        var p = await repository.BuscarAsync(owner.InstalacaoId, id, ct);
        if (p is null) return;
        if (p.Revisao != revisao) throw new RadarException(409, "revisao_desatualizada");
        var sessoes = SessoesDaProgramacao(p, clock.GetUtcNow());
        repository.Remover(p);
        await repository.SalvarAsync(ct);
        await transaction.CommitAsync(ct);
        // Excluir tambem encerra a sessao da ocorrencia ja ativada, senao ela
        // segue enviando push ate expirar mesmo sem a programacao existir.
        await EncerrarSessaoDaProgramacaoAsync(credential, id, sessoes, ct);
    }

    // Sessao deterministica da ultima ocorrencia registrada e, se houver
    // ocorrencia vencida ainda nao registrada (falha entre ativar no Redis e
    // commitar no Postgres), tambem a dela.
    private static Guid[] SessoesDaProgramacao(RadarProgramacao p, DateTimeOffset now)
    {
        var sessoes = new List<Guid>();
        if (p.UltimaOcorrenciaUtc is { } ultima)
            sessoes.Add(RadarProgramacoesExecutor.SessaoId(p.Id, ultima));
        if (p.ProximaExecucaoUtc is { } proxima && proxima <= now && proxima != p.UltimaOcorrenciaUtc)
            sessoes.Add(RadarProgramacoesExecutor.SessaoId(p.Id, proxima));
        return [.. sessoes];
    }

    private Task EncerrarSessaoDaProgramacaoAsync(string credential, Guid programacaoId,
        Guid[] sessoes, CancellationToken ct)
        => EncerrarSessaoDaProgramacaoAsync(
            sessao => auth.EncerrarAsync(credential, sessao, ct), programacaoId, sessoes);

    private async Task EncerrarSessaoDaProgramacaoAsync(Func<Guid, Task> encerrar,
        Guid programacaoId, Guid[] sessoes)
    {
        // O store so encerra se a sessao corrente tiver exatamente esse id:
        // sessao manual ou de outra programacao nao e afetada. A exclusao ou
        // pausa ja foi commitada, entao falha aqui nao desfaz nem bloqueia;
        // no pior caso a sessao expira sozinha em ate 1h.
        foreach (var sessao in sessoes)
        {
            try { await encerrar(sessao); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger?.LogWarning(e,
                    "Radar programacao {ProgramacaoId}: falha ao encerrar sessao da ocorrencia.",
                    programacaoId);
            }
        }
    }

    // Silencia so a ocorrencia pedida: marca a
    // linha dela como pulada e ja avanca ProximaExecucaoUtc para a seguinte,
    // para a lista do app refletir o pulo na hora em vez de seguir mostrando
    // a ocorrencia silenciada como proxima ate o executor rodar nela.
    // Idempotente: repetir com a mesma ocorrencia nao pula outra. Se a
    // sessao dessa ocorrencia ja estiver ativa (silenciou depois do inicio
    // ou o executor ativou sem commitar), encerra essa sessao, igual a
    // excluir/pausar; sessao manual ou de outra programacao nao e afetada.
    public async Task<RadarPularOcorrenciaResponse> PularOcorrenciaAsync(string credential, Guid id,
        RadarPularOcorrenciaRequest? request, CancellationToken ct)
    {
        if (request?.OcorrenciaUtc is null)
            throw new RadarException(400, "ocorrencia_obrigatoria");
        var owner = await auth.InstalacaoAsync(credential, false, ct);
        return await PularOcorrenciaCoreAsync(owner.InstalacaoId, id, request,
            sessao => auth.EncerrarAsync(credential, sessao, ct), ct);
    }

    // Mesmo pulo, autenticado pelo token assinado do aviso previo: o
    // receiver nativo chama com o processo morto, sem a credencial. O
    // token fixa instalacao, programacao e ocorrencia; fora disso, 401
    // generico sem revelar qual parte falhou.
    public async Task<RadarPularOcorrenciaResponse> PularOcorrenciaAssinadoAsync(Guid id,
        RadarPularOcorrenciaAssinadoRequest? request, CancellationToken ct)
    {
        var instalacaoId = request is null ? null
            : RadarAvisoPrevioToken.Validar(protector, request.Token, id,
                request.OcorrenciaUtc, clock.GetUtcNow());
        if (instalacaoId is not { } owner || request is null)
            throw new RadarException(401, "token_silenciar_invalido");
        return await PularOcorrenciaCoreAsync(owner, id,
            new() { OcorrenciaUtc = request.OcorrenciaUtc },
            sessao => auth.EncerrarSessaoProgramacaoAsync(owner, sessao, ct), ct);
    }

    // Antecipa a ocorrencia do aviso previo com a credencial da
    // instalacao (toast em primeiro plano). A ativacao em si e do
    // executor, dono da sessao programada.
    public async Task<RadarAnteciparOcorrenciaResponse> AnteciparOcorrenciaAsync(
        string credential, Guid id, RadarAnteciparOcorrenciaRequest? request, CancellationToken ct)
    {
        var owner = await auth.InstalacaoAsync(credential, false, ct);
        return await Executor().AnteciparAsync(owner.InstalacaoId, id, request?.OcorrenciaUtc, ct);
    }

    // Mesmo antecipar pelo botao da notificacao com o processo morto:
    // token assinado de escopo unico da acao antecipar. Token do
    // silenciar nao antecipa e vice-versa; fora do escopo, 401 generico.
    public async Task<RadarAnteciparOcorrenciaResponse> AnteciparOcorrenciaAssinadoAsync(Guid id,
        RadarAnteciparOcorrenciaAssinadoRequest? request, CancellationToken ct)
    {
        var instalacaoId = request is null ? null
            : RadarAvisoPrevioToken.Validar(protector, request.Token, id,
                request.OcorrenciaUtc, clock.GetUtcNow(), RadarAvisoPrevioToken.AcaoAntecipar);
        if (instalacaoId is not { } owner || request is null)
        {
            // Sem token no log: so o fato e a programacao, para separar
            // token/origem errada de recusa de negocio na investigacao.
            logger?.LogWarning(
                "Radar programacao {ProgramacaoId}: antecipar assinado recusado, token invalido.",
                id);
            throw new RadarException(401, "token_antecipar_invalido");
        }
        return await Executor().AnteciparAsync(owner, id, request.OcorrenciaUtc, ct);
    }

    private RadarProgramacoesExecutor Executor() => executor
        ?? throw new RadarException(503, "radar_programacoes_indisponiveis");

    private async Task<RadarPularOcorrenciaResponse> PularOcorrenciaCoreAsync(Guid ownerId, Guid id,
        RadarPularOcorrenciaRequest? request, Func<Guid, Task> encerrarSessao, CancellationToken ct)
    {
        RadarPularOcorrenciaResponse resposta;
        Guid? sessaoParaEncerrar = null;
        await using (var transaction = await repository.BloquearInstalacaoAsync(ownerId, ct))
        {
            var p = await repository.BuscarAsync(ownerId, id, ct)
                ?? throw new RadarException(404, "programacao_inexistente");
            RadarPularOcorrenciaResponse Resposta(bool pulada, DateTimeOffset? ocorrencia)
                => new(p.Id, ocorrencia, pulada, p.Estado, p.ProximaExecucaoUtc);

            if (request?.OcorrenciaUtc is { } pedida && pedida != p.ProximaExecucaoUtc)
            {
                var anterior = await repository.BuscarExecucaoAsync(p.Id, pedida, ct);
                // Repeticao do mesmo pulo: sucesso sem pular a seguinte.
                if (anterior?.Resultado == "pulada")
                {
                    sessaoParaEncerrar = RadarProgramacoesExecutor.SessaoId(p.Id, pedida);
                    resposta = Resposta(true, pedida);
                }
                // Silenciou depois do inicio: a ocorrencia ja ativou e a
                // proxima ja avancou; encerra a sessao dela sem reescrever o
                // resultado registrado.
                else if (pedida == p.UltimaOcorrenciaUtc
                    && anterior?.Resultado is "ativada" or "ativada_sem_push"
                        or "antecipada" or "antecipada_sem_push")
                {
                    sessaoParaEncerrar = RadarProgramacoesExecutor.SessaoId(p.Id, pedida);
                    resposta = Resposta(true, pedida);
                }
                // Editada ou ocorrencia antiga: nao pula outra no lugar.
                else resposta = Resposta(false, pedida);
            }
            // Pausada, concluida ou em erro: nada a pular, sem quebrar o fluxo.
            else if (p.Estado != "ativa" || !p.ProximaExecucaoUtc.HasValue)
                resposta = Resposta(false, request?.OcorrenciaUtc);
            else
            {
                var proxima = p.ProximaExecucaoUtc.Value;
                var execucao = await repository.BuscarExecucaoAsync(p.Id, proxima, ct);
                if (execucao is not null && !RadarOcorrenciaResultado.EhNaoFinal(execucao.Resultado))
                {
                    // Ja pulada: idempotente. Ja ativada/antecipada com a
                    // proxima ainda apontando para ela (falha entre ativar
                    // e avancar): silenciar encerra a sessao. Outro
                    // resultado: ja executada.
                    var encerra = execucao.Resultado is "pulada" or "ativada"
                        or "ativada_sem_push" or "antecipada" or "antecipada_sem_push";
                    if (encerra)
                        sessaoParaEncerrar = RadarProgramacoesExecutor.SessaoId(p.Id, proxima);
                    resposta = Resposta(encerra, proxima);
                }
                else
                {
                    if (execucao is null)
                        repository.AdicionarExecucao(new()
                        {
                            ProgramacaoId = p.Id, OcorrenciaUtc = proxima,
                            SessaoId = RadarProgramacoesExecutor.SessaoId(p.Id, proxima),
                            Resultado = "pulada"
                        });
                    else execucao.Resultado = "pulada";
                    p.UltimaOcorrenciaUtc = proxima;
                    p.UltimoResultado = "pulada";
                    // Estritamente depois da pulada: Proxima(now) devolveria
                    // a propria ocorrencia silenciada.
                    p.ProximaExecucaoUtc = Agenda(p).Proxima(proxima);
                    if (p.ProximaExecucaoUtc is null) p.Estado = "concluida";
                    await repository.SalvarAsync(ct);
                    await transaction.CommitAsync(ct);
                    sessaoParaEncerrar = RadarProgramacoesExecutor.SessaoId(p.Id, proxima);
                    resposta = Resposta(true, proxima);
                }
            }
        }
        if (sessaoParaEncerrar is { } sessao)
            await EncerrarSessaoDaProgramacaoAsync(encerrarSessao, id, [sessao]);
        return resposta;
    }

    internal static RadarAgendaHorario Agenda(RadarProgramacao p)
        => new(p.Fuso, p.HoraLocal, p.DataLocal, p.Dias.Select(x => (DayOfWeek)x).ToArray());
}
