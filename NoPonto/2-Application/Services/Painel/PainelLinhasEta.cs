using NoPonto.Application.GPS;

namespace NoPonto.Application.Painel;

public sealed record LinhaDisponivelDto(
    string Codigo, long Capturadas, long Fechadas,
    double? CoberturaPercentual, double? ErroAbsolutoMedioMinutos,
    bool SerieDisponivel);

public static class PainelLinhasEta
{
    // Linhas com agregado gravado, para busca no grafico do painel.
    // Serie temporal so existe para as linhas sempre amostradas.
    public static IReadOnlyList<LinhaDisponivelDto> Agregar(
        IReadOnlyList<EtaShadowCelula> celulas, string? busca,
        IReadOnlyCollection<string> linhasAmostradas)
    {
        var termo = string.IsNullOrWhiteSpace(busca) ? null : busca.Trim();
        return celulas
            .Where(c => !string.IsNullOrWhiteSpace(c.CodigoLinha))
            .GroupBy(c => c.CodigoLinha.Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(g => termo is null
                || g.Key.Contains(termo, StringComparison.OrdinalIgnoreCase))
            .Select(g =>
            {
                var totais = EtaShadowTotais.De(g);
                return new LinhaDisponivelDto(
                    g.Key, totais.Capturadas, totais.Fechadas,
                    totais.CoberturaPercentual,
                    totais.ErroAbsolutoMedioSegundos is { } segundos
                        ? Math.Round(segundos / 60.0, 2) : null,
                    linhasAmostradas.Contains(g.Key,
                        StringComparer.OrdinalIgnoreCase));
            })
            .OrderByDescending(l => l.Capturadas)
            .ThenBy(l => l.Codigo, StringComparer.OrdinalIgnoreCase)
            .Take(50)
            .ToArray();
    }
}
