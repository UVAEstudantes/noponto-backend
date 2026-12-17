using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using StackExchange.Redis;

namespace NoPonto.Application.Reportes;

// Dedupe de retry da fila do app sem migration: a chave de idempotencia do
// cliente reserva uma entrada no Redis antes da criacao e depois aponta
// para o id criado por 7 dias. Repeticao com a mesma chave devolve o id
// original sem criar outro reporte nem disparar Discord de novo. Redis
// indisponivel nao bloqueia o reporte: o dedupe por conteudo no banco
// ainda cobre a janela curta e, no pior caso, um retry duplica.
public interface IReportesIdempotencia
{
    // Id ja criado para a chave, null se nao houver ou se estiver reservada
    // por uma tentativa em andamento.
    Task<Guid?> BuscarAsync(string chaveHash, CancellationToken ct = default);
    // True se esta tentativa reservou a chave; false se outra tentativa do
    // mesmo reporte esta em andamento ou ja concluiu.
    Task<bool> ReservarAsync(string chaveHash, CancellationToken ct = default);
    Task ConfirmarAsync(string chaveHash, Guid reporteId, CancellationToken ct = default);
    Task LiberarAsync(string chaveHash, CancellationToken ct = default);
}

public sealed class ReportesIdempotenciaRedis(
    IServiceProvider services,
    ILogger<ReportesIdempotenciaRedis>? logger = null) : IReportesIdempotencia
{
    // Resolvido na hora do uso, dentro de try: sem Redis o reporte segue
    // pelo dedupe de conteudo, em vez de a injecao derrubar o endpoint
    // que antes dependia so do banco.
    private IDatabase? Banco()
    {
        try { return services.GetService(typeof(IConnectionMultiplexer)) is IConnectionMultiplexer redis
            ? redis.GetDatabase() : null; }
        catch (Exception ex)
        {
            logger?.LogWarning("Dedupe de reporte sem Redis: {TipoErro}.", ex.GetType().Name);
            return null;
        }
    }

    private const string Prefixo = "noponto:reportes:v1:idempotencia:";
    private const string Reservado = "reservado";
    private static readonly TimeSpan TtlReserva = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan TtlConfirmado = TimeSpan.FromDays(7);

    // A chave nunca vai crua para o Redis nem para log: so o hash dela com
    // a instalacao, para a mesma chave de outra instalacao nao colidir.
    public static string Hash(Guid? instalacaoId, Guid chaveIdempotencia) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            $"{instalacaoId?.ToString("N") ?? "sem-instalacao"}|{chaveIdempotencia:N}")));

    public async Task<Guid?> BuscarAsync(string chaveHash, CancellationToken ct = default)
    {
        try
        {
            if (Banco() is not { } banco) return null;
            var valor = await banco.StringGetAsync(Prefixo + chaveHash);
            return Guid.TryParse(valor.ToString(), out var id) ? id : null;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning("Dedupe de reporte indisponivel ao buscar: {TipoErro}.",
                ex.GetType().Name);
            return null;
        }
    }

    public async Task<bool> ReservarAsync(string chaveHash, CancellationToken ct = default)
    {
        try
        {
            if (Banco() is not { } banco) return true;
            return await banco.StringSetAsync(
                Prefixo + chaveHash, Reservado, TtlReserva, When.NotExists);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Sem Redis segue sem reserva: nao perder o reporte vale mais
            // que a garantia de nao duplicar num retry simultaneo.
            logger?.LogWarning("Dedupe de reporte indisponivel ao reservar: {TipoErro}.",
                ex.GetType().Name);
            return true;
        }
    }

    public async Task ConfirmarAsync(string chaveHash, Guid reporteId, CancellationToken ct = default)
    {
        try
        {
            if (Banco() is not { } banco) return;
            await banco.StringSetAsync(
                Prefixo + chaveHash, reporteId.ToString("D"), TtlConfirmado);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning("Dedupe de reporte indisponivel ao confirmar: {TipoErro}.",
                ex.GetType().Name);
        }
    }

    public async Task LiberarAsync(string chaveHash, CancellationToken ct = default)
    {
        try
        {
            // So apaga a propria reserva, nunca um id ja confirmado.
            if (Banco() is not { } banco) return;
            await banco.ScriptEvaluateAsync(
                "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) end return 0",
                [Prefixo + chaveHash], [Reservado]);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning("Dedupe de reporte indisponivel ao liberar: {TipoErro}.",
                ex.GetType().Name);
        }
    }
}
