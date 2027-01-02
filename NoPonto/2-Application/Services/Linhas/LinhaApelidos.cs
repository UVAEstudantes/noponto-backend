namespace NoPonto.Application.Linhas;

// Codigos antigos e experimentais que apontam para a mesma linha atual.
// A lista e curta e baseada em evidencia; apelido novo entra com motivo
// registrado na ferramenta de dados, nao por semelhanca de nome.
public static class LinhaApelidos
{
    private static readonly IReadOnlyDictionary<string, string[]> PorCodigoAtual =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["454"] = ["463", "LECD153"],
            ["459"] = ["439", "LECD154"],
            ["212"] = ["222", "LECD155"],
            ["453"] = ["LECD150"],
            ["475"] = ["LECD133"],
            ["536"] = ["LECD138"],
            ["828"] = ["28"],
            ["826"] = ["LECD157"],
            ["498"] = ["LECD152"],
            ["SV391"] = ["391"],
            ["LECD158"] = ["797"],
        };

    private static readonly IReadOnlyDictionary<string, string> AtualPorApelido =
        PorCodigoAtual.SelectMany(par => par.Value.Select(apelido => (apelido, atual: par.Key)))
            .ToDictionary(x => Normalizar(x.apelido), x => x.atual, StringComparer.OrdinalIgnoreCase);

    public static string Normalizar(string codigo) =>
        new(codigo.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());

    public static string Resolver(string codigo)
    {
        var normalizado = Normalizar(codigo.Trim());
        return AtualPorApelido.TryGetValue(normalizado, out var atual) ? atual : codigo.Trim();
    }

    public static IReadOnlyList<string> ApelidosDe(string codigoAtual) =>
        PorCodigoAtual.TryGetValue(codigoAtual, out var apelidos) ? apelidos : [];

    public static IReadOnlyList<string> CodigosQueCasamComBusca(string busca)
    {
        var filtro = Normalizar(busca.Trim());
        if (filtro.Length == 0) return [];
        return PorCodigoAtual
            .Where(par => Normalizar(par.Key).Contains(filtro, StringComparison.OrdinalIgnoreCase)
                || par.Value.Any(apelido => Normalizar(apelido).Contains(filtro, StringComparison.OrdinalIgnoreCase)))
            .Select(par => par.Key)
            .ToArray();
    }
}
