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
// AdminUrl: base https do painel (REPORTES__ADMINURL) para o link do
// detalhe no aviso do Discord; vazio nao linka.
public sealed class ReportesOptions
{
    public const string Section = "Reportes";
    public string? InstalacoesDev { get; set; }
    public string? DiscordWebhookUrl { get; set; }
    public string? AdminUrl { get; set; }

    // Limites antiabuso com padrao seguro: nenhuma variavel nova e
    // necessaria no servidor; REPORTES__MAXPORINSTALACAOPORHORA etc. so
    // ajustam se um dia precisar. Uso legitimo manda poucos reportes;
    // a fila do app retenta com atraso, entao 429 nao perde reporte.
    public int MaxPorInstalacaoPorHora { get; set; } = 5;
    public int MaxPorInstalacaoPorDia { get; set; } = 15;
    // Teto global de disparos de notificacao (Discord e push dev) por
    // hora, protecao final contra inundacao do canal: acima dele o
    // reporte continua salvo e visivel no admin, so nao dispara aviso.
    public int MaxNotificacoesPorHora { get; set; } = 30;
    // Janela do dedupe por conteudo para app antigo sem chave de
    // idempotencia: mesmo tipo/titulo/texto/contexto da mesma instalacao.
    public int JanelaDedupeConteudoMinutos { get; set; } = 60;
    // Retencao do pacote de diagnostico, do contexto estruturado e do log
    // detalhado: passado o prazo, o expurgo diario apaga so esses campos
    // e mantem tipo/categoria/estado para estatistica. Zero desliga.
    public int RetencaoDiagnosticoDias { get; set; } = 180;

    internal int LimiteHora() => MaxPorInstalacaoPorHora > 0 ? MaxPorInstalacaoPorHora : 5;
    internal int LimiteDia() => MaxPorInstalacaoPorDia > 0 ? MaxPorInstalacaoPorDia : 15;
    internal int LimiteNotificacoes() => MaxNotificacoesPorHora > 0 ? MaxNotificacoesPorHora : 30;
    internal int JanelaDedupeMinutos() =>
        JanelaDedupeConteudoMinutos > 0 ? JanelaDedupeConteudoMinutos : 60;
    internal int RetencaoDias() => Math.Clamp(RetencaoDiagnosticoDias, 0, 3650);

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
