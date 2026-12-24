using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Reportes;

// Avisa um canal do Discord de reporte novo via webhook. A URL e segredo
// (REPORTES__DISCORDWEBHOOKURL): nunca vai para log nem para o repositorio.
// Sem URL configurada, nao faz nada. Falha aqui nunca desfaz o reporte.
public sealed class NotificadorReportesDiscord(
    IHttpClientFactory httpClients,
    IOptions<ReportesOptions> options,
    ILogger<NotificadorReportesDiscord>? logger = null) : INotificadorReportes
{
    public const string ClientName = "reportes-discord";

    // Limites do embed do Discord, com folga para o corte com reticencias.
    private const int LimiteTitulo = 256;
    private const int LimiteCampo = 1024;
    private const int LimiteDescricao = 4096;

    public async Task NotificarNovoAsync(Reporte reporte, CancellationToken ct = default)
    {
        var url = options.Value.DiscordWebhookUrl?.Trim();
        if (string.IsNullOrWhiteSpace(url))
            return;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var destino)
            || destino.Scheme != Uri.UriSchemeHttps)
        {
            logger?.LogWarning(
                "Webhook do Discord mal configurado; reporte {ReporteId} nao avisado no Discord.",
                reporte.Id);
            return;
        }

        try
        {
            var http = httpClients.CreateClient(ClientName);
            using var resposta = await http.PostAsJsonAsync(
                destino, MontarPayload(reporte, options.Value.AdminUrl), ct);
            if (!resposta.IsSuccessStatusCode)
                logger?.LogWarning(
                    "Discord recusou o aviso do reporte {ReporteId}: HTTP {Status}.",
                    reporte.Id, (int)resposta.StatusCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Sem a excecao no log: a mensagem pode carregar a URL do webhook.
            logger?.LogWarning(
                "Falha ao avisar o Discord do reporte {ReporteId}: {TipoErro}.",
                reporte.Id, ex.GetType().Name);
        }
    }

    // Payload do webhook: titulo do reporte em destaque com prefixo por
    // tipo, descricao no corpo do embed e o resumo para triar pelo
    // celular: categoria, contexto, ultima tela e versao/OTA. O
    // diagnostico completo fica no admin; com REPORTES__ADMINURL
    // configurada, o titulo linka para o detalhe no painel.
    public static object MontarPayload(Reporte reporte, string? adminUrl = null)
    {
        var (prefixo, cor) = reporte.Tipo switch
        {
            "sugestao" => ("Nova sugestão", 0xFFC107),
            "pergunta" => ("Nova pergunta", 0x38BDF8),
            "linha_faltando" => ("Linha faltando", 0xA78BFA),
            "outro" => ("Novo reporte", 0x8E8E93),
            _ => ("Novo problema", 0xEF4444),
        };

        var campos = new List<object>();
        if (ReportesFormulario.RotuloCategoria(reporte.Categoria) is { } categoria)
            campos.Add(Campo("Categoria", categoria, inline: true));
        if (!string.IsNullOrWhiteSpace(reporte.Contexto))
            campos.Add(Campo("Contexto", Cortar(reporte.Contexto, LimiteCampo), inline: true));
        if (!string.IsNullOrWhiteSpace(reporte.UltimaFuncionalidade))
            campos.Add(Campo("Última tela",
                Cortar(reporte.UltimaFuncionalidade, LimiteCampo), inline: true));
        campos.Add(Campo("Versão do app", Valor(reporte.VersaoApp), inline: true));
        var (runtime, canalOta, updateOta) =
            ReportesFormulario.ResumoDiagnostico(reporte.Diagnostico);
        var ota = string.Join(" · ",
            new[] { canalOta, updateOta, runtime }
                .Where(parte => !string.IsNullOrWhiteSpace(parte)));
        if (ota.Length > 0)
            campos.Add(Campo("OTA", Cortar(ota, LimiteCampo), inline: true));
        if (reporte.Nota is { } nota)
            campos.Add(Campo("Nota", $"{nota}/5", inline: true));
        if (!string.IsNullOrWhiteSpace(reporte.ModeloAparelho))
            campos.Add(Campo("Aparelho", Cortar(reporte.ModeloAparelho, LimiteCampo), inline: true));
        if (!string.IsNullOrWhiteSpace(reporte.VersaoSistema))
            campos.Add(Campo("Sistema", Cortar(reporte.VersaoSistema, LimiteCampo), inline: true));
        if (!string.IsNullOrWhiteSpace(reporte.TipoRede))
            campos.Add(Campo("Rede", NomeRede(reporte.TipoRede), inline: true));

        var embed = new Dictionary<string, object?>
        {
            ["author"] = new { name = prefixo },
            ["title"] = Cortar(reporte.Titulo, LimiteTitulo),
            ["description"] = Cortar(reporte.Texto, LimiteDescricao),
            ["color"] = cor,
            ["fields"] = campos,
            ["footer"] = new { text = $"Reporte {reporte.Id.ToString()[..8]}" },
            ["timestamp"] = reporte.CriadoEm.ToString("o"),
        };
        if (LinkAdmin(adminUrl, reporte.Id) is { } link)
            embed["url"] = link;
        return new
        {
            username = "NoPonto Reportes",
            // Texto do usuario nunca dispara mencao no canal.
            allowed_mentions = new { parse = Array.Empty<string>() },
            embeds = new[] { embed },
        };
    }

    // Link do detalhe no painel, so com a base configurada em
    // REPORTES__ADMINURL e sendo https. Sem config, sem link.
    internal static string? LinkAdmin(string? adminUrl, Guid reporteId)
    {
        var baseUrl = adminUrl?.Trim().TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl)
            || !Uri.TryCreate(baseUrl, UriKind.Absolute, out var destino)
            || destino.Scheme != Uri.UriSchemeHttps)
            return null;
        return $"{baseUrl}/reportes/{reporteId}";
    }

    private static object Campo(string nome, string valor, bool inline = false) =>
        new { name = nome, value = valor, inline };

    private static string NomeRede(string tipoRede) => tipoRede.Trim().ToLowerInvariant() switch
    {
        "wifi" => "Wi-Fi",
        "dados" => "Dados móveis",
        "sem_conexao" => "Sem conexão",
        _ => "Outro",
    };

    private static string Valor(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? "não informado" : Cortar(valor.Trim(), LimiteCampo);

    // Corta respeitando o limite, sem partir par de surrogates.
    private static string Cortar(string texto, int limite)
    {
        texto = texto.Trim();
        if (texto.Length <= limite)
            return texto;
        var corte = limite - 1;
        if (char.IsHighSurrogate(texto[corte - 1]))
            corte--;
        return texto[..corte] + "…";
    }
}
