using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Services.BackgroundServices;

namespace NoPonto.API.Controllers;

// Saude do servidor para o painel admin, leitura estreita: processo da API,
// maquina e discos visiveis de dentro do container, tamanho do banco.
// Sem socket do Docker e sem comando externo. Fica fora da pasta
// Controllers/Admin, que esta excluida da compilacao no csproj.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/servidor")]
[Produces("application/json")]
public sealed class AdminServidorController(TransporteDbContext db,
    MonitoramentoDiscoState? monitoramentoDisco = null) : ControllerBase
{
    /// <summary>Processo, maquina, discos e tamanho do banco, so leitura.</summary>
    [HttpGet]
    [ProducesResponseType<ServidorDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(503)]
    public async Task<ActionResult<ServidorDto>> Servidor(CancellationToken ct)
    {
        using var processo = Process.GetCurrentProcess();
        var inicio = new DateTimeOffset(processo.StartTime.ToUniversalTime());
        var agora = DateTimeOffset.UtcNow;

        return Ok(new ServidorDto(
            agora,
            new ProcessoDto(
                inicio,
                Math.Max(0, (agora - inicio).TotalSeconds),
                processo.WorkingSet64 / 1048576.0,
                GC.GetTotalMemory(false) / 1048576.0,
                processo.Threads.Count,
                processo.TotalProcessorTime.TotalSeconds),
            new MaquinaDto(
                Environment.ProcessorCount,
                RuntimeInformation.OSDescription.Trim()),
            Discos(),
            await BancoMbAsync(ct),
            monitoramentoDisco?.Latest));
    }

    // Discos prontos com tamanho conhecido. Dentro do container, a raiz
    // reflete o sistema de arquivos do servidor onde a stack roda.
    private static IReadOnlyList<DiscoDto> Discos()
    {
        var discos = new List<DiscoDto>();
        foreach (var disco in DriveInfo.GetDrives())
        {
            try
            {
                if (!disco.IsReady || disco.TotalSize <= 0) continue;
                var totalGb = disco.TotalSize / 1073741824.0;
                var livreGb = disco.AvailableFreeSpace / 1073741824.0;
                discos.Add(new DiscoDto(
                    disco.Name,
                    totalGb,
                    livreGb,
                    totalGb <= 0 ? 0 : (totalGb - livreGb) / totalGb * 100));
            }
            catch (IOException)
            {
                // Disco que some durante a leitura fica fora da foto.
            }
        }
        return discos;
    }

    // Tamanho total do banco em MB. Falha de leitura vira nulo, nao erro:
    // o resto da foto continua util sem esse numero.
    private async Task<double?> BancoMbAsync(CancellationToken ct)
    {
        try
        {
            var bytes = await db.Database
                .SqlQueryRaw<long>("SELECT pg_database_size(current_database()) AS \"Value\"")
                .SingleAsync(ct);
            return bytes / 1048576.0;
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }
}

public sealed record ServidorDto(
    DateTimeOffset GeradoEm,
    ProcessoDto Processo,
    MaquinaDto Maquina,
    IReadOnlyList<DiscoDto> Discos,
    double? BancoMb,
    MonitoramentoDiscoSnapshot? MonitoramentoDisco = null);

public sealed record ProcessoDto(
    DateTimeOffset InicioEm,
    double TempoAtivoSegundos,
    double MemoriaTrabalhoMb,
    double MemoriaGerenciadaMb,
    int Threads,
    double CpuSegundos);

public sealed record MaquinaDto(int Processadores, string SistemaOperacional);

public sealed record DiscoDto(
    string Nome, double TotalGb, double LivreGb, double UsadoPercentual);
