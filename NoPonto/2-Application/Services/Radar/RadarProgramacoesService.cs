using System.ComponentModel.DataAnnotations;
using System.Text.Json;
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
    [Required] public RadarConfigurarRequest Configuracao { get; init; } = new();
}

public sealed record RadarProgramacaoResponse(Guid Id, string Nome, string Fuso, TimeOnly HoraLocal,
    DateOnly? DataLocal, DayOfWeek[] Dias, string Estado, RadarConfigurarRequest Configuracao,
    DateTimeOffset? ProximaExecucaoUtc, DateTimeOffset? UltimaOcorrenciaUtc, string? UltimoResultado, long Revisao)
{
    internal static RadarProgramacaoResponse From(RadarProgramacao p) => new(p.Id, p.Nome, p.Fuso,
        p.HoraLocal, p.DataLocal, p.Dias.Select(x => (DayOfWeek)x).ToArray(), p.Estado,
        JsonSerializer.Deserialize<RadarConfigurarRequest>(p.Configuracao, RadarService.Json)!,
        p.ProximaExecucaoUtc, p.UltimaOcorrenciaUtc, p.UltimoResultado, p.Revisao);
}

// OcorrenciaUtc opcional: quando informada (veio do aviso previo), so pula
// se ela ainda for a proxima; se a programacao foi editada ou a ocorrencia ja
// comecou, nao pula outra no lugar.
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

public sealed class RadarProgramacoesService(IRadarService auth, RadarService radar,
    RadarProgramacoesRepository repository, TimeProvider clock,
    RadarTokenProtector protector,
    ILogger<RadarProgramacoesService>? logger = null)
{
    public async Task<RadarProgramacaoResponse> BuscarAsync(string credential, Guid id, CancellationToken ct)
    {
        var owner = await auth.InstalacaoAsync(credential, false, ct);
        return RadarProgramacaoResponse.From(await repository.BuscarAsync(owner.InstalacaoId, id, ct)
            ?? throw new RadarException(404, "programacao_inexistente"));
    }

    public async Task<RadarProgramacaoResponse[]> ListarAsync(string credential, CancellationToken ct)
    {
        var owner = await auth.InstalacaoAsync(credential, false, ct);
        return (await repository.ListarAsync(owner.InstalacaoId, ct)).Select(RadarProgramacaoResponse.From).ToArray();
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
        if (r.Ativa && next is null) throw new RadarException(422, "horario_sem_ocorrencia_futura");
        // Pausar nao valida contexto: dado operacional republicado nao
        // pode impedir o usuario de desligar a programacao.
        if (r.Ativa) await radar.ValidarAsync(r.Configuracao, ct);
        await using var transaction = await repository.BloquearInstalacaoAsync(owner.InstalacaoId, ct);
        var p = id.HasValue ? await repository.BuscarAsync(owner.InstalacaoId, id.Value, ct)
            ?? throw new RadarException(404, "programacao_inexistente")
            : new RadarProgramacao { Id = Guid.NewGuid(), InstalacaoId = owner.InstalacaoId };
        if (id.HasValue && p.Revisao != r.RevisaoEsperada)
            throw new RadarException(409, "revisao_desatualizada");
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
        p.Configuracao = JsonSerializer.Serialize(r.Configuracao, RadarService.Json);
        p.Estado = r.Ativa ? "ativa" : "pausada";
        p.ProximaExecucaoUtc = r.Ativa ? next : null;
        if (id.HasValue) p.Revisao++;
        else repository.Adicionar(p);
        await repository.SalvarAsync(ct);
        await transaction.CommitAsync(ct);
        if (sessoes.Length > 0)
            await EncerrarSessaoDaProgramacaoAsync(credential, p.Id, sessoes, ct);
        return RadarProgramacaoResponse.From(p);
    }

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

    // Silencia so a ocorrencia pedida (ou a proxima, sem corpo): marca a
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
                    && anterior?.Resultado is "ativada" or "ativada_sem_push")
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
                if (execucao is not null && execucao.Resultado != "aviso_previo")
                {
                    // Ja pulada: idempotente. Outro resultado: ja executada.
                    if (execucao.Resultado == "pulada")
                        sessaoParaEncerrar = RadarProgramacoesExecutor.SessaoId(p.Id, proxima);
                    resposta = Resposta(execucao.Resultado == "pulada", proxima);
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
