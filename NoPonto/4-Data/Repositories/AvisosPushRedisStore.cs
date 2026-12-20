using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;
using NoPonto.Application.Radar;
using StackExchange.Redis;

namespace NoPonto.Data.Repositories;

// Tokens de push de avisos: os do enrollment proprio (chaves noponto:avisos)
// e os que o enrollment do Radar guardou, usando as mesmas travas dele
// (pausa por credenciais e limite global por minuto).
public sealed class AvisosPushRedisStore(
    IConnectionMultiplexer redis, IOptions<RadarPushOptions> options) : IAvisosPushTokenStore
{
    private const string Prefix = RadarRedisStore.Prefix;
    private const string PrefixoAvisos = "noponto:avisos:v1:token:";
    private const string PrefixoInstalacao = "noponto:avisos:v1:instalacao:";
    private static readonly TimeSpan TtlProprio = TimeSpan.FromDays(90);

    public async Task<IReadOnlyList<AvisosPushToken>> ListarAsync(CancellationToken ct)
    {
        var resultado = new List<AvisosPushToken>();
        var db = redis.GetDatabase();
        foreach (var endpoint in redis.GetEndPoints())
        {
            var server = redis.GetServer(endpoint);
            if (!server.IsConnected)
                continue;
            await foreach (var chave in server.KeysAsync(
                db.Database, Prefix + "push:token:*", pageSize: 500).WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                var nome = chave.ToString();
                var dono = nome[(Prefix + "push:token:").Length..];
                if (!Guid.TryParseExact(dono, "N", out var instalacaoId))
                    continue;
                var campos = await db.HashGetAsync(chave,
                    ["encrypted", "fingerprint", "confirmed", "revision"]);
                if (campos[0].IsNullOrEmpty || campos[1].IsNullOrEmpty)
                    continue;
                resultado.Add(new AvisosPushToken(
                    instalacaoId, campos[0]!, campos[1]!, campos[2] == "1",
                    Revisao: (long?)campos[3] ?? 0));
            }
            // Tokens do enrollment proprio de avisos, chaveados por fingerprint.
            await foreach (var chave in server.KeysAsync(
                db.Database, PrefixoAvisos + "*", pageSize: 500).WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                var fingerprint = chave.ToString()[PrefixoAvisos.Length..];
                var campos = await db.HashGetAsync(chave,
                    ["encrypted", "plataforma", "versaoApp", "atualizadoEm"]);
                if (campos[0].IsNullOrEmpty)
                    continue;
                resultado.Add(new AvisosPushToken(
                    Guid.Empty, campos[0]!, fingerprint, Confirmado: true, Proprio: true,
                    Plataforma: campos[1].IsNullOrEmpty ? null : campos[1].ToString(),
                    VersaoApp: campos[2].IsNullOrEmpty ? null : campos[2].ToString(),
                    AtualizadoEm: DateTimeOffset.TryParse(
                        campos[3].ToString(), out var atualizadoEm)
                        ? atualizadoEm : null));
            }
        }
        return resultado;
    }

    public async Task RegistrarProprioAsync(
        string criptografado, string fingerprint, string plataforma, string versaoApp,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var db = redis.GetDatabase();
        var chave = PrefixoAvisos + fingerprint;
        await db.HashSetAsync(chave, [
            new HashEntry("encrypted", criptografado),
            new HashEntry("plataforma", plataforma),
            new HashEntry("versaoApp", versaoApp),
            new HashEntry("atualizadoEm", DateTimeOffset.UtcNow.ToString("O")),
        ]);
        await db.KeyExpireAsync(chave, TtlProprio);
    }

    public async Task RemoverProprioAsync(string fingerprint, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await redis.GetDatabase().KeyDeleteAsync(PrefixoAvisos + fingerprint);
    }

    // Vinculo instalacao -> fingerprint do token, com o mesmo TTL do token.
    public async Task VincularInstalacaoAsync(
        Guid instalacaoId, string fingerprint, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await redis.GetDatabase().StringSetAsync(
            PrefixoInstalacao + instalacaoId.ToString("N"), fingerprint, TtlProprio);
    }

    public async Task<AvisosPushToken?> ObterPorInstalacaoAsync(
        Guid instalacaoId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var db = redis.GetDatabase();
        var fingerprint = await db.StringGetAsync(
            PrefixoInstalacao + instalacaoId.ToString("N"));
        if (fingerprint.IsNullOrEmpty)
            return null;
        var criptografado = await db.HashGetAsync(PrefixoAvisos + fingerprint, "encrypted");
        if (criptografado.IsNullOrEmpty)
            return null;
        return new AvisosPushToken(
            instalacaoId, criptografado!, fingerprint!, Confirmado: true, Proprio: true);
    }

    public async Task<AvisosPushToken?> ObterTokenRadarAsync(
        Guid instalacaoId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var campos = await redis.GetDatabase().HashGetAsync(
            Prefix + "push:token:" + instalacaoId.ToString("N"),
            ["encrypted", "fingerprint", "confirmed", "revision"]);
        if (campos[0].IsNullOrEmpty || campos[1].IsNullOrEmpty)
            return null;
        return new AvisosPushToken(
            instalacaoId, campos[0]!, campos[1]!, campos[2] == "1",
            Revisao: (long?)campos[3] ?? 0);
    }

    // Mesmas chaves e prazos do receipt do Radar ativo
    // (RadarPushRedisStore): hash push:receipt:r:{ticket} com
    // dono/fingerprint/revisao, vencimento em push:pending apos 15 min
    // e conjunto do dono. O worker de receipts existente consulta e
    // resolve; DeviceNotRegistered remove o token se ele nao mudou.
    // So registra se o token atual ainda e o que recebeu o ticket e se
    // a fila nao esta no teto, para o aviso nao furar o limite do Radar.
    public async Task RegistrarReceiptAsync(
        AvisosPushToken token, string ticketId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dono = token.InstalacaoId.ToString("N");
        await redis.GetDatabase().ScriptEvaluateAsync(RegistrarReceiptScript,
            [Prefix + "push:token:" + dono, Prefix + "push:pending",
             Prefix + "push:pending-owner:" + dono,
             Prefix + "push:receipt:r:" + ticketId],
            [token.InstalacaoId.ToString("D"), token.Fingerprint, token.Revisao,
             "r:" + ticketId, options.Value.MaxPendingReceipts]);
    }

    public async Task<bool> AutorizarEnvioAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var resultado = await redis.GetDatabase().ScriptEvaluateAsync(AutorizarScript,
            [Prefix + "push:halt", Prefix + "push:rate"],
            [options.Value.MaxRequestsPerMinute]);
        return (int)resultado == 1;
    }

    public async Task PausarPorCredenciaisAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        await redis.GetDatabase().StringSetAsync(
            Prefix + "push:halt", "credentials", TimeSpan.FromHours(1));
    }

    public async Task RemoverTokenAsync(AvisosPushToken token, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (token.Proprio)
        {
            await RemoverProprioAsync(token.Fingerprint, ct);
            return;
        }
        var dono = token.InstalacaoId.ToString("N");
        await redis.GetDatabase().ScriptEvaluateAsync(RemoverScript,
            [Prefix + "push:token:" + dono, Prefix + "push:owner:" + token.Fingerprint],
            [token.InstalacaoId.ToString("D"), token.Fingerprint]);
    }

    // Mesma contagem global do Radar: janela de um minuto em push:rate.
    private const string AutorizarScript = """
        if redis.call('EXISTS',KEYS[1]) == 1 then return 0 end
        local time = redis.call('TIME')
        local minute = math.floor(tonumber(time[1])/60)
        if redis.call('HGET',KEYS[2],'minute') ~= tostring(minute) then
            redis.call('HSET',KEYS[2],'minute',minute,'count',0)
        end
        if tonumber(redis.call('HGET',KEYS[2],'count') or '0') >= tonumber(ARGV[1]) then return 0 end
        redis.call('HINCRBY',KEYS[2],'count',1)
        redis.call('EXPIRE',KEYS[2],120)
        return 1
        """;

    private const string RegistrarReceiptScript = """
        if redis.call('HGET',KEYS[1],'fingerprint') ~= ARGV[2]
            or redis.call('HGET',KEYS[1],'revision') ~= ARGV[3] then return 0 end
        if redis.call('ZCARD',KEYS[2]) >= tonumber(ARGV[5])
            or redis.call('SCARD',KEYS[3]) >= 32 then return 0 end
        local time = redis.call('TIME')
        local now = tonumber(time[1])*1000+math.floor(tonumber(time[2])/1000)
        redis.call('HSET',KEYS[4],'owner',ARGV[1],'fingerprint',ARGV[2],'revision',ARGV[3])
        redis.call('EXPIRE',KEYS[4],86400)
        redis.call('ZADD',KEYS[2],now+900000,ARGV[4])
        redis.call('SADD',KEYS[3],ARGV[4])
        redis.call('EXPIRE',KEYS[3],86400)
        return 1
        """;

    // So remove se o token ainda for o mesmo que o provedor recusou.
    private const string RemoverScript = """
        if redis.call('HGET',KEYS[1],'fingerprint') ~= ARGV[2] then return 0 end
        redis.call('DEL',KEYS[1])
        if redis.call('GET',KEYS[2]) == ARGV[1] then redis.call('DEL',KEYS[2]) end
        return 1
        """;
}
