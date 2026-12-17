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
                // Token escopado so para pular esta ocorrencia: o receiver
                // nativo executa o Silenciar com o processo morto, sem a
                // credencial da instalacao. App antigo ignora o campo.
                silenciarToken = RadarAvisoPrevioToken.Criar(protector, owner, id, occurrence)
            },
            occurrence, rotulo, ct, somenteDados: true, prioridadeAlta: true);
        logger.LogInformation(
            "Radar aviso previo programacao {ProgramacaoId} ocorrencia {OcorrenciaUtc}: {Status}.",
            id, occurrence, resultado.Status);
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
                await radar.ValidarAsync(config, ct);
                var response = await store.ExecutarAsync(new("scheduled-activate", owner, "",
                    p.Configuracao, SessaoId: session, MaxSessoes: options.Value.MaxSessoesAtivas,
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
