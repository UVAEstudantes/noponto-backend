using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Reportes;

// Configuracao de reportes. InstalacoesDev: UUIDs de instalacao dos
// desenvolvedores, separados por virgula (REPORTES__INSTALACOESDEV);
// recebem push quando um reporte novo chega. Vazio desliga o aviso.
// DiscordWebhookUrl: webhook do canal de reportes no Discord
// (REPORTES__DISCORDWEBHOOKURL); e segredo e vazio desliga o aviso.
public sealed class ReportesOptions
{
    public const string Section = "Reportes";
    public string? InstalacoesDev { get; set; }
    public string? DiscordWebhookUrl { get; set; }

    public IReadOnlyList<Guid> InstalacoesDevValidas() =>
        (InstalacoesDev ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(v => Guid.TryParse(v, out var id) ? id : Guid.Empty)
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToList();
}

// Avisa os desenvolvedores de reporte novo: log estruturado sempre, push
// direcionado as instalacoes dev e webhook do Discord, quando configurados,
// sem bloquear a criacao.
public sealed class NotificadorReportesPush(
    NotificadorReportesLog log,
    IAvisosPushDispatcher push,
    IOptions<ReportesOptions> options,
    NotificadorReportesDiscord? discord = null,
    ILogger<NotificadorReportesPush>? logger = null) : INotificadorReportes
{
    public async Task NotificarNovoAsync(Reporte reporte, CancellationToken ct = default)
    {
        await log.NotificarNovoAsync(reporte, ct);
        if (discord is not null)
            await discord.NotificarNovoAsync(reporte, ct);
        var devs = options.Value.InstalacoesDevValidas();
        if (devs.Count == 0)
            return;
        try
        {
            await push.EnviarParaInstalacoesAsync(
                devs,
                "Novo reporte no NoPonto",
                $"{reporte.Tipo}: {reporte.Titulo}",
                new { mode = "reporte-novo", reporteId = reporte.Id.ToString() },
                ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger?.LogWarning(ex, "Falha ao avisar devs do reporte {ReporteId}.", reporte.Id);
        }
    }
}
