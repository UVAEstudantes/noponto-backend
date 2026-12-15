using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;
using NoPonto.Application.Radar;
using StackExchange.Redis;

namespace NoPonto.Data.Repositories;

// Le os tokens que o enrollment do Radar guardou no Redis e usa as mesmas
// travas dele (pausa por credenciais e limite global por minuto).
// Nao cria nem altera chaves do fluxo do Radar alem dessas travas.
public sealed class AvisosPushRedisStore(
    IConnectionMultiplexer redis, IOptions<RadarPushOptions> options) : IAvisosPushTokenStore
{
    private const string Prefix = RadarRedisStore.Prefix;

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
                    ["encrypted", "fingerprint", "confirmed"]);
                if (campos[0].IsNullOrEmpty || campos[1].IsNullOrEmpty)
                    continue;
                resultado.Add(new AvisosPushToken(
                    instalacaoId, campos[0]!, campos[1]!, campos[2] == "1"));
            }
        }
        return resultado;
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

    public async Task RemoverTokenAsync(Guid instalacaoId, string fingerprint, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var dono = instalacaoId.ToString("N");
        await redis.GetDatabase().ScriptEvaluateAsync(RemoverScript,
            [Prefix + "push:token:" + dono, Prefix + "push:owner:" + fingerprint],
            [instalacaoId.ToString("D"), fingerprint]);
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

    // So remove se o token ainda for o mesmo que o provedor recusou.
    private const string RemoverScript = """
        if redis.call('HGET',KEYS[1],'fingerprint') ~= ARGV[2] then return 0 end
        redis.call('DEL',KEYS[1])
        if redis.call('GET',KEYS[2]) == ARGV[1] then redis.call('DEL',KEYS[2]) end
        return 1
        """;
}
