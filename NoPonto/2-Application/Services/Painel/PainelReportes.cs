using System.Globalization;
using System.Text;
using NoPonto.Application.Reportes;

namespace NoPonto.Application.Painel;

// Projecao minima do reporte para estatistica, sem texto nem identificacao.
// Diagnostico entra so para extrair canal/update do OTA.
public sealed record ReporteResumo(
    string Tipo, string Estado, string? Plataforma, string? VersaoApp,
    DateTimeOffset CriadoEm, DateTimeOffset? RespondidoEm,
    string? Categoria = null, string? Diagnostico = null);

public sealed record ReportesDiaDto(
    string Dia, int Total, int Problema, int Sugestao, int Outro,
    int Pergunta = 0, int LinhaFaltando = 0);

public sealed record ReportesEstatisticasDto(
    DateTimeOffset GeradoEm, int Dias, int Total, int Novos, int Lidos,
    int Resolvidos, int Respondidos, double? TempoRespostaMedioHoras,
    IReadOnlyList<ChaveTotalDto> PorTipo,
    IReadOnlyList<ChaveTotalDto> PorEstado,
    IReadOnlyList<ChaveTotalDto> PorPlataforma,
    IReadOnlyList<ChaveTotalDto> PorVersao,
    IReadOnlyList<ReportesDiaDto> PorDia,
    IReadOnlyList<ChaveTotalDto>? PorCategoria = null,
    IReadOnlyList<ChaveTotalDto>? PorCanalOta = null,
    IReadOnlyList<ChaveTotalDto>? PorUpdateOta = null);

public static class PainelReportes
{
    private static readonly TimeZoneInfo FusoRio =
        TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");

    private static readonly string[] Tipos =
        ["problema", "sugestao", "pergunta", "linha_faltando", "outro"];
    private static readonly string[] Estados = ["novo", "lido", "resolvido"];

    // Janela dos ultimos dias corridos no horario do Rio, incluindo hoje.
    // O chamador filtra CriadoEm a partir de DesdeUtc(dias, agora).
    public static DateTimeOffset DesdeUtc(int dias, DateTimeOffset agora)
    {
        dias = Math.Clamp(dias, 7, 90);
        var hojeRio = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(agora, FusoRio).DateTime);
        var primeiroDia = hojeRio.AddDays(-(dias - 1));
        var meiaNoiteRio = primeiroDia.ToDateTime(TimeOnly.MinValue,
            DateTimeKind.Unspecified);
        return new DateTimeOffset(
            TimeZoneInfo.ConvertTimeToUtc(meiaNoiteRio, FusoRio), TimeSpan.Zero);
    }

    public static ReportesEstatisticasDto Agregar(
        IReadOnlyList<ReporteResumo> reportes, int dias, DateTimeOffset agora)
    {
        dias = Math.Clamp(dias, 7, 90);
        var desde = DesdeUtc(dias, agora);
        var janela = reportes.Where(r => r.CriadoEm >= desde).ToArray();
        var respondidos = janela.Where(r => r.RespondidoEm is not null).ToArray();
        var diagnosticos = janela
            .Select(r => ReportesFormulario.ResumoDiagnostico(r.Diagnostico))
            .ToArray();

        return new ReportesEstatisticasDto(
            agora, dias, janela.Length,
            janela.Count(r => Estado(r) == "novo"),
            janela.Count(r => Estado(r) == "lido"),
            janela.Count(r => Estado(r) == "resolvido"),
            respondidos.Length,
            respondidos.Length == 0 ? null : Math.Round(respondidos.Average(r =>
                Math.Max(0, (r.RespondidoEm!.Value - r.CriadoEm).TotalHours)), 2),
            Canonico(janela.Select(r => Tipo(r)), Tipos),
            Canonico(janela.Select(Estado), Estados),
            PainelInstalacoes.PorChave(janela.Select(r => r.Plataforma)),
            PainelInstalacoes.PorChave(janela.Select(r => r.VersaoApp)),
            PorDia(janela, dias, agora),
            // Categoria canonica completa, mesmo zerada; reporte antigo sem
            // categoria conta como nao informado.
            Canonico(
                janela.Select(r => ReportesFormulario.Normalizar(r.Categoria)
                    ?? PainelInstalacoes.NaoInformado),
                ReportesFormulario.CategoriasValidas),
            PainelInstalacoes.PorChave(diagnosticos.Select(d => d.CanalOta)),
            PainelInstalacoes.PorChave(diagnosticos.Select(d => d.UpdateIdOta)));
    }

    // Tipos reais do app: problema, sugestao, pergunta, linha_faltando e
    // outro. Variantes com acento, caixa ou texto livre caem no tipo mais
    // proximo.
    internal static string Tipo(ReporteResumo reporte)
    {
        var tipo = SemAcento(reporte.Tipo.Trim().ToLowerInvariant());
        if (tipo.Contains("linha_faltando") || tipo.Contains("linha faltando"))
            return "linha_faltando";
        if (tipo.Contains("pergunt") || tipo.Contains("duvida")) return "pergunta";
        if (tipo.Contains("sugest")) return "sugestao";
        if (tipo.Contains("problem") || tipo.Contains("bug")
            || tipo.Contains("erro")) return "problema";
        return "outro";
    }

    private static string Estado(ReporteResumo reporte)
    {
        var estado = SemAcento(reporte.Estado.Trim().ToLowerInvariant());
        return estado.Length == 0 ? PainelInstalacoes.NaoInformado : estado;
    }

    // Lista canonica sempre presente, mesmo zerada; valores fora dela
    // entram depois, do maior para o menor.
    private static IReadOnlyList<ChaveTotalDto> Canonico(
        IEnumerable<string> valores, string[] canonicos)
    {
        var contagens = valores
            .GroupBy(v => v, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(),
                StringComparer.OrdinalIgnoreCase);
        var resultado = canonicos
            .Select(c => new ChaveTotalDto(c, contagens.GetValueOrDefault(c)))
            .ToList();
        resultado.AddRange(contagens
            .Where(par => !canonicos.Contains(par.Key, StringComparer.OrdinalIgnoreCase))
            .Select(par => new ChaveTotalDto(par.Key, par.Value))
            .OrderByDescending(c => c.Total)
            .ThenBy(c => c.Chave, StringComparer.OrdinalIgnoreCase));
        return resultado;
    }

    private static IReadOnlyList<ReportesDiaDto> PorDia(
        IReadOnlyList<ReporteResumo> janela, int dias, DateTimeOffset agora)
    {
        var hojeRio = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(agora, FusoRio).DateTime);
        var porDia = janela
            .GroupBy(r => DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(r.CriadoEm, FusoRio).DateTime))
            .ToDictionary(g => g.Key, g => g.ToArray());
        return Enumerable.Range(0, dias)
            .Select(i => hojeRio.AddDays(-(dias - 1) + i))
            .Select(dia =>
            {
                var doDia = porDia.GetValueOrDefault(dia) ?? [];
                return new ReportesDiaDto(
                    dia.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    doDia.Length,
                    doDia.Count(r => Tipo(r) == "problema"),
                    doDia.Count(r => Tipo(r) == "sugestao"),
                    doDia.Count(r => Tipo(r) == "outro"),
                    doDia.Count(r => Tipo(r) == "pergunta"),
                    doDia.Count(r => Tipo(r) == "linha_faltando"));
            })
            .ToArray();
    }

    private static string SemAcento(string valor) => new(valor
        .Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c)
            != UnicodeCategory.NonSpacingMark)
        .ToArray());
}
