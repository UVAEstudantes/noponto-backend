using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NoPonto.Application.DTOs.EstruturaV2;

namespace NoPonto.Application.Radar;

public interface IRadarPushContexts { Task<bool> ValidarAsync(RadarSessaoResponse session, CancellationToken ct); }

/// <summary>Cache limitado por escopo/batch. Serializa o DbContext e revalida vínculos após no máximo 1s.</summary>
public sealed class RadarPushContexts(IEstruturaLeituraV2Repository catalog, TimeProvider clock) : IRadarPushContexts
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private readonly Dictionary<(Guid Stop, RadarContexto Context), (DateTimeOffset Until, bool Valid)> cache = [];
    public async Task<bool> ValidarAsync(RadarSessaoResponse session, CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            foreach (var context in session.Contextos)
            {
                var key = (session.ParadaId, context);
                var now = clock.GetUtcNow();
                if (!cache.TryGetValue(key, out var entry) || entry.Until <= now)
                {
                    var route = await catalog.BuscarItinerarioAsync(context.PadraoVersaoId, ct);
                    var valid = route is { EhVersaoAtual: true } && route.LinhaId == context.LinhaId
                        && route.SentidoId == context.SentidoId && route.PadraoOperacionalId == context.PadraoOperacionalId
                        && route.PadraoVersaoId == context.PadraoVersaoId && route.Ocorrencias.Any(o => o.ParadaId == session.ParadaId);
                    if (cache.Count >= 200) cache.Clear();
                    entry = (now.AddSeconds(1), valid);
                    cache[key] = entry;
                }
                if (!entry.Valid) return false;
            }
            return session.Contextos.Length > 0;
        }
        finally { gate.Release(); }
    }
}

public static class RadarPushContent
{
    public static bool Relevante(RadarConteudoCandidato current, RadarConteudoCandidato? previous, DateTimeOffset now)
    {
        if (previous is null) return current.Itens.Length > 0;
        if (current.SessaoId != previous.SessaoId || current.Revisao != previous.Revisao || current.ParadaId != previous.ParadaId) return true;
        if (current.Itens.Length != previous.Itens.Length) return true;
        foreach (var item in current.Itens)
        {
            var old = previous.Itens.FirstOrDefault(i => i.EventoId == item.EventoId);
            if (old is null || old.VeiculoId != item.VeiculoId || old.TipoEvento != item.TipoEvento || old.Prioritaria != item.Prioritaria
                || old.Source != item.Source || old.Quality != item.Quality || old.OperationalStatus != item.OperationalStatus
                || old.Modal != item.Modal || old.TipoRota != item.TipoRota || old.TrainCode != item.TrainCode
                || old.RailVehicleId != item.RailVehicleId || old.ExpectedRunId != item.ExpectedRunId
                || old.ScheduledStopId != item.ScheduledStopId || old.DestinationName != item.DestinationName
                || old.LineName != item.LineName
                || Math.Abs((old.PrevistoEm - item.PrevistoEm).TotalSeconds) >= 60) return true;
            foreach (var threshold in new[] { 300, 120, 60 })
                if ((old.PrevistoEm - previous.GeradoEm).TotalSeconds > threshold && (item.PrevistoEm - now).TotalSeconds <= threshold) return true;
        }
        return false;
    }

    public static ExpoRadarMessage? Criar(RadarPushSnapshot snapshot, string token, DateTimeOffset now,
        string? pararToken = null)
    {
        var c = snapshot.Candidate;
        if (c.GeradoEm > now || c.ValidoAte <= now || c.Itens.Length > 3 || c.Itens.Any(i => i.PrevistoEm <= now)) return null;
        var until = new[] { c.ValidoAte, snapshot.Session.ExpiraEm, now.AddSeconds(30) }
            .Concat(c.Itens.Select(i => i.PrevistoEm)).Min();
        var ttl = (int)Math.Floor((until - now).TotalSeconds);
        if (ttl < 1) return null;
        var context = string.Join("|", snapshot.Session.Contextos.OrderBy(x => x.PadraoVersaoId)
            .Select(x => $"{x.LinhaId:N}:{x.SentidoId:N}:{x.PadraoOperacionalId:N}:{x.PadraoVersaoId:N}"));
        var contextKey = RadarTokenProtector.Fingerprint(context);
        string? title = null, body = null;
        object data;
        if (snapshot.NativeV1)
            data = new { mode = "remote-radar-native-v1", sessionId = c.SessaoId, revision = c.Revisao,
                predictionVersion = snapshot.PredictionVersion, paradaId = c.ParadaId, paradaNome = c.ParadaNome,
                contextKey, validUntil = until, items = c.Itens.Select(NativeItem),
                additionalVehicles = c.Adicionais, additionalLines = c.LinhasAdicionais,
                // Botao Parar radar com o processo morto: token de escopo
                // unico da sessao; app antigo ignora o campo novo.
                pararToken };
        else
        {
            (title, body) = RadarPushText.Format(c, snapshot.Session, now);
            data = new { mode = "remote-radar", sessionId = c.SessaoId, revision = c.Revisao,
                paradaId = c.ParadaId, contextKey, validUntil = until };
        }
        var result = new ExpoRadarMessage(token, title, body, ttl, until.ToUnixTimeSeconds(), data, snapshot.NativeV1);
        return JsonSerializer.SerializeToUtf8Bytes(result).Length <= 3500 ? result : null;
    }

    private static Dictionary<string, object?> NativeItem(RadarItemCandidato item)
    {
        var value = new Dictionary<string, object?>
        {
            ["eventId"] = item.EventoId, ["codigoLinha"] = item.CodigoLinha, ["type"] = item.TipoEvento,
            ["etaSeconds"] = item.EtaSegundos, ["predictedAt"] = item.PrevistoEm,
            ["priority"] = item.Prioritaria, ["vehicleId"] = item.VeiculoId
        };
        Add("modal", item.Modal); Add("tipoRota", item.TipoRota); Add("operationalStatus", item.OperationalStatus);
        Add("trainCode", item.TrainCode); Add("railVehicleId", item.RailVehicleId);
        Add("expectedRunId", item.ExpectedRunId); Add("scheduledStopId", item.ScheduledStopId);
        Add("destinationName", item.DestinationName); Add("lineName", item.LineName);
        return value;

        void Add(string key, object? field)
        {
            if (field is string text && !string.IsNullOrWhiteSpace(text)) value[key] = text;
            else if (field is Guid id) value[key] = id;
        }
    }
}

/// <summary>Sem worker/autodispatch: somente chamado explicitamente em testes controlados nesta etapa.</summary>
public sealed class RadarPushCoordinator(IRadarPushStore store, IExpoPushGateway gateway, RadarTokenProtector protector,
    IRadarPushContexts contexts, IOptions<RadarOptions> options, RadarPushPolicy policy, TimeProvider clock,
    ILogger<RadarPushCoordinator> logger)
{
    public async Task<string> ProcessarAsync(RadarConteudoCandidato expected, CancellationToken ct)
    {
        if (!options.Value.PushEnabled || !options.Value.Enabled || !policy.Enabled || !policy.Allows(expected.InstalacaoId)) return "disabled";
        var snapshot = await store.CarregarAsync(expected.InstalacaoId, ct);
        if (snapshot is null)
        {
            // Sem snapshot nao ha envio: token ausente/expirado, sessao encerrada
            // ou credencial vencida. Debug para nao inundar o log a cada ciclo;
            // o rastro por ocorrencia fica no resultado da programacao.
            logger.LogDebug("Radar push descartado sem snapshot: instalacao {InstalacaoId} sessao {SessaoId}.",
                expected.InstalacaoId, expected.SessaoId);
            return "stale";
        }
        if (snapshot.Candidate.SessaoId != expected.SessaoId || snapshot.Candidate.Revisao != expected.Revisao
            || snapshot.Candidate.ParadaId != expected.ParadaId || snapshot.Candidate.ConsultadoEm != expected.ConsultadoEm) return "stale";
        if (!RadarPushContent.Relevante(snapshot.Candidate, snapshot.PreviousTokenRevision == snapshot.TokenRevision ? snapshot.Previous : null, clock.GetUtcNow())) return "unchanged";
        if (!await contexts.ValidarAsync(snapshot.Session, ct)) return "context_invalid";
        var message = RadarPushContent.Criar(snapshot, protector.Unprotect(snapshot.EncryptedToken), clock.GetUtcNow(),
            snapshot.NativeV1
                ? RadarPararToken.Criar(protector, snapshot.Session.InstalacaoId,
                    snapshot.Session.SessaoId, snapshot.Session.ExpiraEm)
                : null);
        if (message is null) return "expired";
        var claim = Guid.NewGuid().ToString("N");
        if (!await store.ClaimAsync(snapshot, claim, ct)) return "claimed_or_limited";
        ExpoResult outcome = new("unknown");
        try
        {
            outcome = await gateway.EnviarAsync(message, async token =>
                options.Value.PushEnabled && await contexts.ValidarAsync(snapshot.Session, token)
                    && await store.AutorizarAsync(snapshot, claim, token), ct);
            return outcome.Status;
        }
        finally
        {
            // Uma falha/cancelamento após claim é ambígua: marcar antes de permitir futuras decisões.
            using var cleanup = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            await store.FinalizarAsync(snapshot, claim, outcome, cleanup.Token);
        }
    }

    public async Task<int> ConsultarReceiptsAsync(CancellationToken ct)
    {
        if (!options.Value.PushEnabled || !options.Value.Enabled || !policy.Enabled) return 0;
        var pending = await store.ReceiptsAsync(Guid.NewGuid().ToString("N"), ct);
        if (pending.Count == 0) return 0;
        var responses = await gateway.ReceiptsAsync(pending.Select(p => p.Id).ToArray(), ct);
        foreach (var receipt in responses)
        {
            var known = pending.FirstOrDefault(p => p.Id == receipt.Id);
            if (known is not null) await store.ResolverReceiptAsync(known, receipt.Status, ct);
        }
        return responses.Count;
    }
}
