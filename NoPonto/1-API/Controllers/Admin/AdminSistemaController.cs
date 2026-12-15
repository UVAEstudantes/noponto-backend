using System.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Admin.Sistema;
using StackExchange.Redis;

namespace NoPonto.API.Controllers.Admin;

[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/sistema")]
public sealed class AdminSistemaController : ControllerBase
{
    private readonly TransporteDbContext _db;
    private readonly IConnectionMultiplexer _redis;
    private readonly ILogger<AdminSistemaController> _logger;

    public AdminSistemaController(
        TransporteDbContext db,
        IConnectionMultiplexer redis,
        ILogger<AdminSistemaController> logger)
    {
        _db = db;
        _redis = redis;
        _logger = logger;
    }

    [HttpGet("metricas")]
    [ProducesResponseType(typeof(AdminSistemaMetricasDto), StatusCodes.Status200OK)]
    public async Task<IActionResult> BuscarMetricas(CancellationToken cancellationToken)
    {
        var processo = Process.GetCurrentProcess();
        var uptime = DateTimeOffset.UtcNow - processo.StartTime.ToUniversalTime();
        var cpuPercent = uptime.TotalMilliseconds <= 0
            ? 0
            : processo.TotalProcessorTime.TotalMilliseconds / (uptime.TotalMilliseconds * Environment.ProcessorCount) * 100.0;

        var processoDto = new AdminProcessoMetricasDto
        {
            CpuTotalSegundos = processo.TotalProcessorTime.TotalSeconds,
            CpuPercentual = Math.Round(cpuPercent, 2),
            MemoriaWorkingSetBytes = processo.WorkingSet64,
            MemoriaPrivadaBytes = processo.PrivateMemorySize64
        };

        var redisInfo = LerRedisInfo();

        FormattableString sql = $@"
SELECT
    relname AS ""Tabela"",
    pg_size_pretty(pg_total_relation_size(relid)) AS ""Tamanho"",
    n_live_tup AS ""Registros""
FROM pg_stat_user_tables
ORDER BY pg_total_relation_size(relid) DESC
LIMIT 10";

        var tabelas = await _db.Database
            .SqlQuery<AdminTabelaMetricasDto>(sql)
            .ToListAsync(cancellationToken);

        return Ok(new AdminSistemaMetricasDto
        {
            ProcessoAtual = processoDto,
            RedisInfo = redisInfo,
            BancoDados = tabelas
        });
    }

    private AdminRedisMetricasDto? LerRedisInfo()
    {
        try
        {
            var server = ObterServidorRedis();
            if (server is null)
                return null;

            var info = new AdminRedisMetricasDto();

            foreach (var group in server.Info("memory"))
            {
                foreach (var pair in group)
                    info.Memory[pair.Key] = pair.Value;
            }

            foreach (var group in server.Info("stats"))
            {
                foreach (var pair in group)
                    info.Stats[pair.Key] = pair.Value;
            }

            return info;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falha ao consultar INFO do Redis.");
            return null;
        }
    }

    private IServer? ObterServidorRedis()
    {
        var endpoint = _redis.GetEndPoints().FirstOrDefault();
        return endpoint is null ? null : _redis.GetServer(endpoint);
    }

}
