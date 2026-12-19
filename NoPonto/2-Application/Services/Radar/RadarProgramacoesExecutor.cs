using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;
using NoPonto.Data.Repositories;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Radar;

public sealed class RadarProgramacoesExecutor(TransporteDbContext db, RadarProgramacoesRepository repository,
    RadarService radar, IRadarStore store, IOptions<RadarOptions> options, TimeProvider clock,
    ILogger<RadarProgramacoesExecutor> logger, RadarTokenProtector protector,
    IAvisosPushDispatcher? push = null)
{
    // Antecedencia do aviso de que a programacao vai comecar.
    internal static readonly TimeSpan AntecedenciaAviso = TimeSpan.FromMinutes(30);
    // Categoria de acoes e canal registrados no app para o aviso previo,
    // enviados dentro dos dados: a mensagem Expo vai so com dados (sem
    // titulo/corpo), senao o FCM posta direto na bandeja em segundo plano
    // e os botoes da categoria nunca sao anexados. A categoria nao pode
    // ter '-' nem ':' (limitacao do expo-notifications); o mode nos dados
    // segue com hifen, pois quem interpreta e o proprio app.
    internal const string CategoriaAvisoPrevio = "radar_aviso_previo";
    internal const string CanalAvisoPrevio = "radar-aviso-previo-v1";
    // Retry do aviso previo dentro da janela: ate 4 tentativas, com
    // espera crescente entre elas. O estado vive na propria linha da
    // ocorrencia, sem migration: "aviso_previo" e o aviso entregue (e o
    // legado ja marcado), "aviso_previo_enviando:{n}:{claimUnix}" e a
    // tentativa em curso e "aviso_previo_falha:{n}:{proximaUnix}" e a
    // falha definitiva aguardando a proxima tentativa. O executor e o
    // pular tratam qualquer estado aviso_previo* como nao final.
    internal const int MaxTentativasAviso = 4;
    private static readonly TimeSpan[] EsperaEntreTentativasAviso =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(7)];
    // Claim mais velho que isso e de um worker que morreu no meio do
    // envio; a tentativa seguinte reaproveita o mesmo rotulo de
    // notificacao, entao um eventual aceite perdido substitui a
    // notificacao anterior em vez de duplicar na bandeja.
    private static readonly TimeSpan ClaimAvisoValido = TimeSpan.FromMinutes(3);

    internal static bool EhEstadoAvisoPrevio(string? resultado)
        => resultado is not null
            && (resultado == "aviso_previo" || resultado.StartsWith("aviso_previo_"));

    private static bool TentarLerEstadoAviso(string resultado, string prefixo,
        out int tentativas, out DateTimeOffset instante)
    {
        tentativas = 0;
        instante = default;
        var partes = resultado.Split(':');
        if (partes.Length != 3 || partes[0] != prefixo
            || !int.TryParse(partes[1], out tentativas)
            || !long.TryParse(partes[2], out var unix))
            return false;
        instante = DateTimeOffset.FromUnixTimeSeconds(unix);
        return true;
    }

    public Task<List<RadarProgramacao>> VencidasAsync(CancellationToken ct)
        => db.RadarProgramacoes.AsNoTracking().Where(x => x.Estado == "ativa"
            && x.ProximaExecucaoUtc <= clock.GetUtcNow())
            .OrderBy(x => x.ProximaExecucaoUtc).ThenBy(x => x.Id).Take(100).ToListAsync(ct);

    public Task<List<RadarProgramacao>> ParaAvisarAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        return db.RadarProgramacoes.AsNoTracking().Where(x => x.Estado == "ativa"
            && x.ProximaExecucaoUtc > now && x.ProximaExecucaoUtc <= now + AntecedenciaAviso)
            .OrderBy(x => x.ProximaExecucaoUtc).ThenBy(x => x.Id).Take(100).ToListAsync(ct);
    }

    // Aviso previo com retry limitado: cada tentativa reserva a
    // ocorrencia sob o lock da instalacao antes de enviar, para dois
    // ciclos do worker nao enviarem juntos. Falha definitiva (sem token,
    // bloqueado, recusado) agenda a proxima tentativa dentro da janela;
    // falha ambigua (o provedor pode ter aceito) nao repete, para nao
    // duplicar. O envio reaproveita o dispatcher de avisos (gateway
    // Expo, push:halt e limite global compartilhado) e expira no inicio
    // da ocorrencia.
    public async Task AvisarAsync(Guid owner, Guid id, CancellationToken ct)
    {
        RadarProgramacao p;
        DateTimeOffset occurrence;
        string claim;
        int tentativa;
        await using (var transaction = await repository.BloquearInstalacaoAsync(owner, ct))
        {
            var found = await repository.BuscarAsync(owner, id, ct);
            var now = clock.GetUtcNow();
            if (found is null || found.Estado != "ativa" || !found.ProximaExecucaoUtc.HasValue
                || found.ProximaExecucaoUtc <= now || found.ProximaExecucaoUtc > now + AntecedenciaAviso)
                return;
            p = found;
            occurrence = found.ProximaExecucaoUtc.Value;
            var execucao = await repository.BuscarExecucaoAsync(id, occurrence, ct);
            if (execucao is null)
            {
                tentativa = 1;
                claim = $"aviso_previo_enviando:{tentativa}:{now.ToUnixTimeSeconds()}";
                repository.AdicionarExecucao(new()
                {
                    ProgramacaoId = id, OcorrenciaUtc = occurrence,
                    SessaoId = SessaoId(id, occurrence), Resultado = claim
                });
            }
            else if (TentarLerEstadoAviso(execucao.Resultado, "aviso_previo_falha",
                         out var falhas, out var proximaTentativa))
            {
                if (falhas >= MaxTentativasAviso || now < proximaTentativa) return;
                tentativa = falhas + 1;
                claim = $"aviso_previo_enviando:{tentativa}:{now.ToUnixTimeSeconds()}";
                execucao.Resultado = claim;
            }
            else if (TentarLerEstadoAviso(execucao.Resultado, "aviso_previo_enviando",
                         out var emCurso, out var claimEm))
            {
                if (emCurso >= MaxTentativasAviso || now - claimEm < ClaimAvisoValido) return;
                tentativa = emCurso + 1;
                claim = $"aviso_previo_enviando:{tentativa}:{now.ToUnixTimeSeconds()}";
                execucao.Resultado = claim;
            }
            // Ja entregue, pulada ou executada: nao avisa de novo.
            else return;
            await repository.SalvarAsync(ct);
            await transaction.CommitAsync(ct);
        }
        AvisosPushResultado resultado;
        if (push is null)
        {
            resultado = new("indisponivel", 0, 0, 0);
        }
        else
        {
            // Editada, pausada, excluida ou pulada entre a reserva e o
            // envio: nao avisa. A linha sai do estado de aviso pelo
            // caminho que a alterou (pular) ou o executor finaliza.
            db.ChangeTracker.Clear();
            var atual = await db.RadarProgramacoes.AsNoTracking()
                .SingleOrDefaultAsync(x => x.Id == id && x.InstalacaoId == owner, ct);
            var execucaoAtual = await db.RadarProgramacaoExecucoes.AsNoTracking()
                .SingleOrDefaultAsync(x => x.ProgramacaoId == id && x.OcorrenciaUtc == occurrence, ct);
            if (atual is null || atual.Estado != "ativa" || atual.ProximaExecucaoUtc != occurrence
                || execucaoAtual?.Resultado != claim)
                return;
            var hora = p.HoraLocal.ToString("HH:mm");
            // Minutos restantes de verdade: se o worker atrasar, o corpo nao
            // promete 30 min que ja passaram.
            var minutos = (int)Math.Ceiling((occurrence - clock.GetUtcNow()).TotalMinutes);
            var (titulo, mensagem) = RadarPushText.FormatAvisoPrevio(p.Nome, hora, minutos);
            var rotulo = $"radar-aviso-{id:N}";
            try
            {
                resultado = await push.EnviarParaInstalacaoRadarAsync(owner,
                    titulo, mensagem,
                    new
                    {
                        mode = "radar-aviso-previo",
                        programacaoId = id,
                        nome = p.Nome,
                        horaLocal = hora,
                        ocorrenciaUtc = occurrence,
                        inicioUtc = occurrence,
                        titulo,
                        mensagem,
                        categoryId = CategoriaAvisoPrevio,
                        channelId = CanalAvisoPrevio,
                        rotulo,
                        fimUtc = occurrence.AddHours(1),
                        // Tokens escopados por acao, so para esta ocorrencia: o
                        // receiver nativo executa Silenciar e Antecipar com o
                        // processo morto, sem a credencial da instalacao. Um
                        // token nao serve para a outra acao; app antigo ignora
                        // anteciparToken e segue silenciando como hoje. A
                        // categoria radar_aviso_previo passa a ter os dois
                        // botoes no app novo; backend nao muda categoria/canal.
                        silenciarToken = RadarAvisoPrevioToken.Criar(protector, owner, id, occurrence),
                        anteciparToken = RadarAvisoPrevioToken.Criar(protector, owner, id, occurrence,
                            RadarAvisoPrevioToken.AcaoAntecipar)
                    },
                    occurrence, rotulo, ct, somenteDados: true, prioridadeAlta: true);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                // Dispatcher nao deveria lancar; se lancar, o aceite e
                // ambiguo e nao repete.
                logger.LogWarning("Radar aviso previo programacao {ProgramacaoId}: envio ambiguo ({Categoria}).",
                    id, e.GetType().Name);
                resultado = new("falhou", 1, 0, 1, Ambiguo: true);
            }
        }
        var entregue = resultado.Enviados > 0;
        // Ambiguo pode ter sido aceito pelo provedor: marca entregue e
        // nao repete. O receipt acompanha a saude do token.
        var estadoFinal = entregue || resultado.Ambiguo
            ? "aviso_previo"
            : EstadoFalhaAviso(tentativa, occurrence);
        await using (var transaction = await repository.BloquearInstalacaoAsync(owner, ct))
        {
            db.ChangeTracker.Clear();
            var execucao = await repository.BuscarExecucaoAsync(id, occurrence, ct);
            // Silenciada ou finalizada durante o envio: nao sobrescreve.
            if (execucao?.Resultado == claim)
            {
                execucao.Resultado = estadoFinal;
                await repository.SalvarAsync(ct);
                await transaction.CommitAsync(ct);
            }
        }
        logger.LogInformation(
            "Radar aviso previo programacao {ProgramacaoId} ocorrencia {OcorrenciaUtc} tentativa {Tentativa}: {Status}.",
            id, occurrence, tentativa, resultado.Status);
    }

    private string EstadoFalhaAviso(int tentativa, DateTimeOffset occurrence)
    {
        var now = clock.GetUtcNow();
        var proxima = tentativa < MaxTentativasAviso
            ? now + EsperaEntreTentativasAviso[tentativa - 1]
            : occurrence;
        // Sem tempo util antes do inicio, nao agenda retry que chegaria
        // com a ocorrencia ja comecando.
        if (proxima >= occurrence.AddSeconds(-30)) proxima = occurrence;
        return $"aviso_previo_falha:{tentativa}:{proxima.ToUnixTimeSeconds()}";
    }

    // Antecipar: ativa a sessao da ocorrencia agora, com fim no horario
    // normal (ocorrencia + 1h), sem tocar nas proximas ocorrencias.
    // Janela: a partir do aviso previo (30 min antes) ate o fim normal.
    // Idempotente pela linha da ocorrencia e pelo id deterministico da
    // sessao no store: repetir nao duplica nem estende. Ao ativar, ja
    // avanca ProximaExecucaoUtc, entao o executor nao reativa no horario
    // original; se o commit falhar depois do Redis, o executor recupera
    // a mesma sessao pelo resultado guardado da ocorrencia no store.
    public async Task<RadarAnteciparOcorrenciaResponse> AnteciparAsync(
        Guid owner, Guid id, DateTimeOffset? ocorrenciaPedida, CancellationToken ct)
    {
        await using var transaction = await repository.BloquearInstalacaoAsync(owner, ct);
        var p = await repository.BuscarAsync(owner, id, ct)
            ?? throw new RadarException(404, "programacao_inexistente");
        var now = clock.GetUtcNow();

        RadarAnteciparOcorrenciaResponse Resposta(string status, DateTimeOffset? ocorrencia,
            Guid? sessao = null, DateTimeOffset? inicio = null, bool pushDisponivel = true,
            RadarSessaoAtivaInfo? sessaoAtiva = null)
        {
            // Recusa de negocio tambem deixa rastro: sem isso, o app so
            // mostrava falha generica e o servidor nao tinha a causa.
            if (status is not ("ativada" or "ja_ativada"))
                logger.LogWarning(
                    "Radar programacao {ProgramacaoId} ocorrencia {OcorrenciaUtc} nao antecipada: {Status}.",
                    p.Id, ocorrencia, status);
            return new(p.Id, ocorrencia, status, sessao, inicio,
                ocorrencia?.AddHours(1), pushDisponivel, p.Estado, p.ProximaExecucaoUtc,
                sessaoAtiva);
        }

        if (ocorrenciaPedida is { } pedida && pedida != p.ProximaExecucaoUtc)
        {
            var anterior = await repository.BuscarExecucaoAsync(p.Id, pedida, ct);
            // Repeticao depois de ativar/antecipar: mesma sessao, mesmo fim.
            if (anterior?.Resultado is "ativada" or "ativada_sem_push"
                or "antecipada" or "antecipada_sem_push")
                return Resposta("ja_ativada", pedida, SessaoId(p.Id, pedida),
                    pushDisponivel: !anterior.Resultado.EndsWith("_sem_push"));
            if (anterior?.Resultado == "pulada")
                return Resposta("pulada", pedida);
            // Editada, antiga ou nunca foi a proxima: nao antecipa outra.
            return Resposta("ocorrencia_invalida", pedida);
        }
        if (p.Estado != "ativa" || !p.ProximaExecucaoUtc.HasValue)
            return Resposta("ocorrencia_invalida", ocorrenciaPedida);
        var occurrence = p.ProximaExecucaoUtc.Value;
        var session = SessaoId(p.Id, occurrence);
        if (now < occurrence - AntecedenciaAviso)
            return Resposta("cedo_demais", occurrence);
        if (now >= occurrence.AddHours(1))
            return Resposta("expirada", occurrence);

        var execucao = await repository.BuscarExecucaoAsync(id, occurrence, ct);
        if (execucao?.Resultado == "pulada")
            return Resposta("pulada", occurrence);
        if (execucao?.Resultado is "ativada" or "ativada_sem_push"
            or "antecipada" or "antecipada_sem_push")
            return Resposta("ja_ativada", occurrence, session,
                pushDisponivel: !execucao.Resultado.EndsWith("_sem_push"));

        var config = JsonSerializer.Deserialize<RadarConfigurarRequest>(p.Configuracao, RadarService.Json)
            ?? throw new RadarException(422, "configuracao_invalida");
        config = await radar.RemapearEValidarAsync(config, ct);
        var payload = JsonSerializer.Serialize(config, RadarService.Json);
        if (payload != p.Configuracao)
            logger.LogInformation(
                "Radar programacao {ProgramacaoId}: contexto remapeado para a versao atual do padrao ao antecipar.",
                id);
        p.Configuracao = payload;
        var response = await store.ExecutarAsync(new("scheduled-activate-early", owner, "",
            payload, SessaoId: session, MaxSessoes: options.Value.MaxSessoesAtivas,
            OcorrenciaMs: occurrence.ToUnixTimeMilliseconds(), ProgramacaoId: id), ct);
        if (response.Status is 429 or >= 500)
            throw new RadarException(response.Status == 429 ? 429 : 503,
                response.Status == 429 ? response.Payload : "execucao_temporariamente_indisponivel");
        // Outra sessao ativa ou credencial perdida: ocorrencia nao e
        // consumida. O executor tenta de novo no horario original e a
        // sessao manual nunca e substituida.
        var erroStore = RadarErroStore.TentarLer(response.Payload);
        if (response.Status == 409 && erroStore?.Codigo == "sessao_ja_ativa")
            return Resposta("sessao_ja_ativa", occurrence,
                sessaoAtiva: erroStore.SessaoAtiva);
        if (response.Status == 401)
            return Resposta("credencial_invalida", occurrence);
        if (response.Status == 409 && response.Payload == "ocorrencia_fora_da_janela")
            return Resposta(now < occurrence ? "cedo_demais" : "expirada", occurrence);
        if (response.Status >= 400)
            throw new RadarException(response.Status, response.Payload);

        var sessao = JsonSerializer.Deserialize<RadarStoredSession>(response.Payload, RadarService.Json);
        var result = now < occurrence ? "antecipada" : "ativada";
        var pushDisponivel = await TemTokenPushAsync(owner, ct);
        if (!pushDisponivel)
        {
            result += "_sem_push";
            logger.LogWarning("Radar programacao {ProgramacaoId} antecipada sem token de push; ocorrencia {OcorrenciaUtc} nao gera notificacao.",
                id, occurrence);
        }
        if (execucao is null)
            repository.AdicionarExecucao(new() { ProgramacaoId = id, OcorrenciaUtc = occurrence,
                SessaoId = session, Resultado = result });
        else
            execucao.Resultado = result;
        p.UltimaOcorrenciaUtc = occurrence;
        p.UltimoResultado = result;
        // Estritamente depois desta ocorrencia: Proxima(now) devolveria a
        // propria ocorrencia antecipada quando ela ainda nao comecou.
        p.ProximaExecucaoUtc = RadarProgramacoesService.Agenda(p).Proxima(occurrence);
        if (p.ProximaExecucaoUtc is null) p.Estado = "concluida";
        await repository.SalvarAsync(ct);
        await transaction.CommitAsync(ct);
        logger.LogInformation(
            "Radar programacao {ProgramacaoId} ocorrencia {OcorrenciaUtc} antecipada: {Resultado}.",
            id, occurrence, result);
        return Resposta("ativada", occurrence, session,
            sessao is null ? now : DateTimeOffset.FromUnixTimeMilliseconds(sessao.CriadaEmMs),
            pushDisponivel);
    }

    // Execucao da ocorrencia vencida com sessao unica: se outro
    // monitoramento estiver ativo, a ocorrencia aguarda dentro da
    // janela de validade e ativa quando liberar, sempre com o fim
    // original; falha transitoria e credencial invalida repetem com
    // backoff dentro da janela; falha definitiva nao repete. A linha
    // da ocorrencia e o id deterministico da sessao garantem que a
    // ocorrencia nao inicia duas vezes.
    public async Task ExecutarAsync(Guid owner, Guid id, CancellationToken ct)
    {
        await using var transaction = await repository.BloquearInstalacaoAsync(owner, ct);
        var p = await repository.BuscarAsync(owner, id, ct);
        var now = clock.GetUtcNow();
        if (p is null || p.Estado != "ativa" || !p.ProximaExecucaoUtc.HasValue || p.ProximaExecucaoUtc > now) return;
        var occurrence = p.ProximaExecucaoUtc.Value;
        var session = SessaoId(p.Id, occurrence);
        // Linha preexistente da ocorrencia: aviso previo enviado, espera
        // ou retry em curso, ocorrencia pulada ou resultado final de
        // uma tentativa anterior.
        var execucao = await repository.BuscarExecucaoAsync(id, occurrence, ct);
        var atual = execucao?.Resultado;
        string result;
        if (atual == "pulada" || RadarOcorrenciaResultado.EhFinal(atual))
            result = atual!;
        else
        {
            var prazo = RadarOcorrenciaResultado.PrazoInicio(occurrence,
                options.Value.JanelaValidadeOcorrenciaMinutos);
            var aguardando = RadarOcorrenciaResultado.TentarLerAguardando(atual,
                out var sessaoAtiva, out var tentativas, out var proximaTentativa, out var motivo);
            // Espera ou backoff ainda correndo: o worker volta no ciclo
            // seguinte, sem segurar o lock da instalacao.
            if (aguardando && now < proximaTentativa && now <= prazo) return;
            if (now > prazo)
            {
                result = aguardando && sessaoAtiva ? "nao_executada_sessao_ativa"
                    : aguardando && motivo == RadarOcorrenciaResultado.MotivoCredencialInvalida
                        ? "falhou_credencial_invalida"
                    : aguardando ? "falhou_transitorio"
                    : "nao_executada_janela_expirada";
                logger.LogWarning(
                    "Radar programacao {ProgramacaoId} ocorrencia {OcorrenciaUtc} nao executada: {Resultado}.",
                    id, occurrence, result);
            }
            else
            {
                var tentativa = tentativas + 1;
                string? espera = null;
                try
                {
                    var config = JsonSerializer.Deserialize<RadarConfigurarRequest>(p.Configuracao, RadarService.Json)
                        ?? throw new RadarException(422, "configuracao_invalida");
                    // Padrao republicado nao derruba a programacao em erro:
                    // remapeia para a versao atual do mesmo padrao, ativa com
                    // ela e persiste a configuracao nova no mesmo commit.
                    config = await radar.RemapearEValidarAsync(config, ct);
                    var payload = JsonSerializer.Serialize(config, RadarService.Json);
                    if (payload != p.Configuracao)
                        logger.LogInformation(
                            "Radar programacao {ProgramacaoId}: contexto remapeado para a versao atual do padrao na ocorrencia {OcorrenciaUtc}.",
                            id, occurrence);
                    p.Configuracao = payload;
                    var response = await store.ExecutarAsync(new("scheduled-activate", owner, "",
                        payload, SessaoId: session, MaxSessoes: options.Value.MaxSessoesAtivas,
                        OcorrenciaMs: occurrence.ToUnixTimeMilliseconds(), ProgramacaoId: id), ct);
                    if (response.Status < 400)
                    {
                        result = "ativada";
                        // Sessao ativada sem token de push nao avisa ninguem:
                        // registrar o resultado proprio em vez de mascarar.
                        if (!await TemTokenPushAsync(owner, ct))
                        {
                            result = "ativada_sem_push";
                            logger.LogWarning("Radar programacao {ProgramacaoId} ativada sem token de push; ocorrencia {OcorrenciaUtc} nao gera notificacao.",
                                id, occurrence);
                        }
                    }
                    else
                    {
                        var codigo = RadarErroStore.TentarLer(response.Payload)?.Codigo
                            ?? response.Payload;
                        if (response.Status == 409 && codigo == "sessao_ja_ativa")
                        {
                            // Sessao unica ocupada: aguarda e tenta de novo
                            // no proximo ciclo, ate o prazo de inicio.
                            var proxima = now.AddSeconds(options.Value.IntervalSeconds);
                            if (proxima > prazo) proxima = prazo;
                            espera = RadarOcorrenciaResultado.AguardandoSessao(tentativa, proxima);
                            result = espera;
                        }
                        else if (response.Status == 401
                            || response.Status is 429 or >= 500)
                        {
                            // Credencial invalida costuma ser o Redis sem
                            // persistencia perdendo a instalacao num restart:
                            // transitorio, repete com backoff na janela e
                            // nao suspende a programacao.
                            var motivoRetry = response.Status == 401
                                ? RadarOcorrenciaResultado.MotivoCredencialInvalida
                                : RadarOcorrenciaResultado.MotivoTransitorio;
                            var proxima = now + RadarOcorrenciaResultado.EsperaRetry(tentativa);
                            if (proxima > prazo) proxima = prazo;
                            espera = RadarOcorrenciaResultado.AguardandoRetry(
                                tentativa, proxima, motivoRetry);
                            result = espera;
                            logger.LogWarning(
                                "Radar programacao {ProgramacaoId} ocorrencia {OcorrenciaUtc} tentativa {Tentativa} falhou ({Motivo}); nova tentativa em {ProximaTentativa}.",
                                id, occurrence, tentativa, motivoRetry, proxima);
                        }
                        else if (codigo == "ocorrencia_fora_da_janela")
                            result = "nao_executada_janela_expirada";
                        else
                        {
                            // Definitiva: nao repete e suspende ate corrigir.
                            result = "falhou_" + codigo;
                            p.Estado = "erro";
                        }
                    }
                }
                catch (RadarException e) when (e.Status is 400 or 422)
                { result = "falhou_" + e.Codigo; p.Estado = "erro"; }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Catalogo, banco ou store indisponivel no meio da
                    // tentativa: transitorio, repete com backoff dentro
                    // da janela em vez de perder a ocorrencia.
                    var proxima = now + RadarOcorrenciaResultado.EsperaRetry(tentativa);
                    if (proxima > prazo) proxima = prazo;
                    espera = RadarOcorrenciaResultado.AguardandoRetry(tentativa, proxima,
                        RadarOcorrenciaResultado.MotivoTransitorio);
                    result = espera;
                    logger.LogWarning(
                        "Radar programacao {ProgramacaoId} ocorrencia {OcorrenciaUtc} tentativa {Tentativa} indisponivel ({Categoria}); nova tentativa em {ProximaTentativa}.",
                        id, occurrence, tentativa, e.GetType().Name, proxima);
                }
                if (espera is not null)
                {
                    // Nao avanca a proxima ocorrencia: ela continua sendo
                    // esta, aguardando. Ultima e resultado refletem a
                    // espera para o card mostrar o estado real.
                    if (execucao is null)
                        repository.AdicionarExecucao(new() { ProgramacaoId = id,
                            OcorrenciaUtc = occurrence, SessaoId = session,
                            Resultado = espera });
                    else
                        execucao.Resultado = espera;
                    p.UltimaOcorrenciaUtc = occurrence;
                    p.UltimoResultado = espera;
                    await repository.SalvarAsync(ct);
                    await transaction.CommitAsync(ct);
                    return;
                }
            }
        }
        if (execucao is null)
            repository.AdicionarExecucao(new() { ProgramacaoId = id, OcorrenciaUtc = occurrence,
                SessaoId = session, Resultado = result });
        else
            execucao.Resultado = result;
        p.UltimaOcorrenciaUtc = occurrence;
        p.UltimoResultado = result;
        p.ProximaExecucaoUtc = p.Estado == "ativa" ? RadarProgramacoesService.Agenda(p).Proxima(now) : null;
        if (p.Estado == "ativa" && p.ProximaExecucaoUtc is null)
            // Sem proxima ocorrencia, falha que impediu a ativacao nao e
            // conclusao: fica em erro visivel para o usuario corrigir/repetir.
            p.Estado = result.StartsWith("nao_executada") || result.StartsWith("falhou")
                || result is "credencial_invalida" or "sessao_ja_ativa" or "perdida"
                ? "erro" : "concluida";
        // Retencao das execucoes desta programacao, no mesmo commit.
        await repository.RemoverExecucoesAntigasAsync(p.Id,
            now - RadarOcorrenciaResultado.RetencaoExecucoes, occurrence, ct);
        // Revisao e da configuracao, nao da execucao: incrementar aqui quebrava
        // editar/excluir com a lista aberta (revisao_desatualizada). A protecao
        // contra edicao concorrente segue no servico, sob o mesmo lock.
        await repository.SalvarAsync(ct);
        await transaction.CommitAsync(ct);
    }

    // Limpeza global da retencao de execucoes, em lote limitado.
    public Task<int> LimparExecucoesAntigasAsync(CancellationToken ct)
        => repository.LimparExecucoesAntigasAsync(
            clock.GetUtcNow() - RadarOcorrenciaResultado.RetencaoExecucoes, ct);

    // Consulta interna ao store, sem credencial do app. Falha na consulta nao
    // desfaz a ativacao: assume que ha token e deixa o dispatch decidir.
    private async Task<bool> TemTokenPushAsync(Guid owner, CancellationToken ct)
    {
        try
        {
            var status = await store.ExecutarAsync(new("scheduled-push-status", owner, "", ""), ct);
            if (status.Status >= 400) return true;
            var push = JsonSerializer.Deserialize<RadarPushStatus>(status.Payload, RadarService.Json);
            // Token sem prova de posse nao recebe push: nao mascarar.
            return push is null || (push.Registered && push.PossessionConfirmed);
        }
        catch (RadarException) { return true; }
    }

    internal static Guid SessaoId(Guid programacao, DateTimeOffset ocorrencia)
        => new(SHA256.HashData(Encoding.UTF8.GetBytes($"radar-agenda-v1:{programacao:N}:{ocorrencia.ToUnixTimeMilliseconds()}"))
            .AsSpan(0, 16));
}
