using NoPonto.Application.Avisos;

namespace NoPonto.Application.Painel;

// Agregacoes de leitura do painel admin. So contagens: token, fingerprint
// e id de instalacao nunca saem daqui.
public sealed record ChaveTotalDto(string Chave, int Total);

public sealed record PainelInstalacoesDto(
    DateTimeOffset GeradoEm, int Total, int Confirmados, int Proprios, int Radar,
    int Atualizados24h, int Atualizados7d,
    IReadOnlyList<ChaveTotalDto> PorPlataforma,
    IReadOnlyList<ChaveTotalDto> PorVersao);

public static class PainelInstalacoes
{
    public const string NaoInformado = "não informado";

    public static PainelInstalacoesDto Agregar(
        IReadOnlyList<AvisosPushToken> tokens, DateTimeOffset agora) => new(
        agora,
        tokens.Count,
        tokens.Count(t => t.Confirmado),
        tokens.Count(t => t.Proprio),
        tokens.Count(t => !t.Proprio),
        tokens.Count(t => t.AtualizadoEm >= agora.AddHours(-24)),
        tokens.Count(t => t.AtualizadoEm >= agora.AddDays(-7)),
        PorChave(tokens.Select(t => t.Plataforma)),
        PorChave(tokens.Select(t => t.VersaoApp)));

    // Agrupa por valor informado; vazio ou ausente vira "não informado".
    public static IReadOnlyList<ChaveTotalDto> PorChave(IEnumerable<string?> valores) =>
        valores
            .GroupBy(v => string.IsNullOrWhiteSpace(v) ? NaoInformado : v.Trim(),
                StringComparer.OrdinalIgnoreCase)
            .Select(g => new ChaveTotalDto(g.Key, g.Count()))
            .OrderByDescending(c => c.Total)
            .ThenBy(c => c.Chave, StringComparer.OrdinalIgnoreCase)
            .ToArray();
}
