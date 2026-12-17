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

    // Aviso previo: marca a ocorrencia como avisada antes de enviar, para nao
    // duplicar se o worker reiniciar. O envio reaproveita o dispatcher de
    // avisos (gateway Expo, push:halt e limite global compartilhado) e expira
    // no inicio da ocorrencia.
    public async Task AvisarAsync(Guid owner, Guid id, CancellationToken ct)
    {
        RadarProgramacao p;
        DateTimeOffset occurrence;
        await using (var transaction = await repository.BloquearInstalacaoAsync(owner, ct))
        {
            var found = await repository.BuscarAsync(owner, id, ct);
            var now = clock.GetUtcNow();
            if (found is null || found.Estado != "ativa" || !found.ProximaExecucaoUtc.HasValue
                || found.ProximaExecucaoUtc <= now || found.ProximaExecucaoUtc > now + AntecedenciaAviso)
                return;
            p = found;
            occurrence = found.ProximaExecucaoUtc.Value;
            // Ja avisada, pulada ou executada: nao avisa de novo.
            if (await repository.BuscarExecucaoAsync(id, occurrence, ct) is not null) return;
            repository.AdicionarExecucao(new()
            {
                ProgramacaoId = id, OcorrenciaUtc = occurrence,
                SessaoId = SessaoId(id, occurrence), Resultado = "aviso_previo"
            });
            await repository.SalvarAsync(ct);
            await transaction.CommitAsync(ct);
        }
        if (push is null) return;
        // Editada, pausada, excluida ou pulada entre a marca e o envio: nao avisa.
        db.ChangeTracker.Clear();
        var atual = await db.RadarProgramacoes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Id == id && x.InstalacaoId == owner, ct);
        var execucao = await db.RadarProgramacaoExecucoes.AsNoTracking()
            .SingleOrDefaultAsync(x => x.ProgramacaoId == id && x.OcorrenciaUtc == occurrence, ct);
        if (atual is null || atual.Estado != "ativa" || atual.ProximaExecucaoUtc != occurrence
            || execucao?.Resultado != "aviso_previo")
            return;
        var hora = p.HoraLocal.ToString("HH:mm");
        // Minutos restantes de verdade: se o worker atrasar, o corpo nao
        // promete 30 min que ja passaram.
        var minutos = (int)Math.Ceiling((occurrence - clock.GetUtcNow()).TotalMinutes);
        var (titulo, mensagem) = RadarPushText.FormatAvisoPrevio(p.Nome, hora, minutos);
        var rotulo = $"radar-aviso-{id:N}";
        var resultado = await push.EnviarParaInstalacaoRadarAsync(owner,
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
        logger.LogInformation(
            "Radar aviso previo programacao {ProgramacaoId} ocorrencia {OcorrenciaUtc}: {Status}.",
            id, occurrence, resultado.Status);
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
            Guid? sessao = null, DateTimeOffset? inicio = null, bool pushDisponivel = true)
            => new(p.Id, ocorrencia, status, sessao, inicio,
                ocorrencia?.AddHours(1), pushDisponivel, p.Estado, p.ProximaExecucaoUtc);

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
            OcorrenciaMs: occurrence.ToUnixTimeMilliseconds()), ct);
        if (response.Status is 429 or >= 500)
            throw new RadarException(response.Status == 429 ? 429 : 503,
                response.Status == 429 ? response.Payload : "execucao_temporariamente_indisponivel");
        // Outra sessao ativa ou credencial perdida: ocorrencia nao e
        // consumida. O executor tenta de novo no horario original e a
        // sessao manual nunca e substituida.
        if (response.Status == 409 && response.Payload == "sessao_ja_ativa")
            return Resposta("sessao_ja_ativa", occurrence);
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

    public async Task ExecutarAsync(Guid owner, Guid id, CancellationToken ct)
    {
        await using var transaction = await repository.BloquearInstalacaoAsync(owner, ct);
        var p = await repository.BuscarAsync(owner, id, ct);
        var now = clock.GetUtcNow();
        if (p is null || p.Estado != "ativa" || !p.ProximaExecucaoUtc.HasValue || p.ProximaExecucaoUtc > now) return;
        var occurrence = p.ProximaExecucaoUtc.Value;
        var session = SessaoId(p.Id, occurrence);
        // Linha preexistente da ocorrencia: aviso previo enviado, ocorrencia
        // pulada pelo usuario ou resultado final de uma tentativa anterior.
        var execucao = await repository.BuscarExecucaoAsync(id, occurrence, ct);
        string result;
        if (execucao?.Resultado == "pulada") result = "pulada";
        else if (execucao is not null && execucao.Resultado != "aviso_previo") result = execucao.Resultado;
        else if (occurrence.AddHours(1) <= now) result = "perdida";
        else
        {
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
                    OcorrenciaMs: occurrence.ToUnixTimeMilliseconds()), ct);
                if (response.Status is 429 or >= 500) throw new RadarException(503, "execucao_temporariamente_indisponivel");
                result = response.Status < 400 ? "ativada" : response.Payload;
                // Credencial invalida costuma ser o Redis sem persistencia perdendo
                // a instalacao num restart: transitorio, nao suspende a programacao.
                // Ela segue ativa, reagenda a proxima ocorrencia e volta a funcionar
                // quando o app revalidar a credencial.
                if (response.Status == 401)
                    logger.LogWarning("Radar programacao {ProgramacaoId} sem credencial valida na ocorrencia {OcorrenciaUtc}; mantida ativa para a proxima.",
                        id, occurrence);
                // Sessao ativada sem token de push nao avisa ninguem: registrar o
                // resultado proprio em vez de mascarar como "ativada".
                if (result == "ativada" && !await TemTokenPushAsync(owner, ct))
                {
                    result = "ativada_sem_push";
                    logger.LogWarning("Radar programacao {ProgramacaoId} ativada sem token de push; ocorrencia {OcorrenciaUtc} nao gera notificacao.",
                        id, occurrence);
                }
            }
            catch (RadarException e) when (e.Status is 400 or 422)
            { result = e.Codigo; p.Estado = "erro"; }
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
            p.Estado = result is "credencial_invalida" or "sessao_ja_ativa" or "perdida" ? "erro" : "concluida";
        // Revisao e da configuracao, nao da execucao: incrementar aqui quebrava
        // editar/excluir com a lista aberta (revisao_desatualizada). A protecao
        // contra edicao concorrente segue no servico, sob o mesmo lock.
        await repository.SalvarAsync(ct);
        await transaction.CommitAsync(ct);
    }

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
