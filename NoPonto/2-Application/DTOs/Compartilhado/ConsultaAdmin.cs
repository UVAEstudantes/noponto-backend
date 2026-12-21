using System.Globalization;
using System.Linq.Expressions;
using System.Text;

namespace NoPonto.Application.DTOs.Compartilhado;

// Paginação e ordenação declarativa das listas do painel admin.
// Ordenação: campos separados por vírgula, "-" antes do campo é
// decrescente e sem sinal é crescente, na ordem informada
// (ex.: "-atualizadoEmUtc,codigo"). Cada endpoint declara a allowlist
// de campos; campo fora dela é erro 400, nunca SQL com campo livre.
public sealed record CampoOrdenacaoAdmin(string Campo, bool Decrescente);

public static class ConsultaAdmin
{
    public const int TamanhoPaginaMaximo = 100;

    public static IReadOnlyList<CampoOrdenacaoAdmin> ParseOrdenacao(
        string? ordenar, IReadOnlyCollection<string> camposPermitidos, string padrao)
    {
        var texto = string.IsNullOrWhiteSpace(ordenar) ? padrao : ordenar;
        var permitidos = camposPermitidos.ToDictionary(
            x => x, x => x, StringComparer.OrdinalIgnoreCase);
        var campos = new List<CampoOrdenacaoAdmin>();
        foreach (var parte in texto.Split(','))
        {
            var token = parte.Trim();
            var decrescente = token.StartsWith('-');
            var nome = decrescente ? token[1..].Trim() : token;
            if (nome.Length == 0 || !permitidos.TryGetValue(nome, out var canonico))
                throw new ArgumentException(
                    $"Campo de ordenação inválido: '{token}'. Permitidos: {string.Join(", ", camposPermitidos)}.");
            if (campos.Any(x => x.Campo == canonico))
                throw new ArgumentException($"Campo de ordenação repetido: '{canonico}'.");
            campos.Add(new CampoOrdenacaoAdmin(canonico, decrescente));
        }
        if (campos.Count == 0)
            throw new ArgumentException(
                $"Ordenação inválida. Permitidos: {string.Join(", ", camposPermitidos)}.");
        return campos;
    }

    public static (int Pagina, int TamanhoPagina) ValidarPaginacao(
        int? page, int? pageSize, int tamanhoPadrao)
    {
        var pagina = page ?? 1;
        var tamanho = pageSize ?? tamanhoPadrao;
        if (pagina < 1)
            throw new ArgumentException("page deve ser maior ou igual a 1.");
        if (tamanho is < 1 or > TamanhoPaginaMaximo)
            throw new ArgumentException(
                $"pageSize deve ficar entre 1 e {TamanhoPaginaMaximo}.");
        if ((long)(pagina - 1) * tamanho > int.MaxValue)
            throw new ArgumentException("page fora do intervalo suportado.");
        return (pagina, tamanho);
    }

    // Aplica os campos na ordem pedida usando somente os seletores da
    // allowlist do endpoint e fecha com o desempate estável informado.
    public static IQueryable<T> AplicarOrdenacao<T>(
        IQueryable<T> query,
        IReadOnlyList<CampoOrdenacaoAdmin> campos,
        IReadOnlyDictionary<string, Expression<Func<T, object>>> seletores,
        Expression<Func<T, object>> desempate)
    {
        IOrderedQueryable<T>? ordenada = null;
        foreach (var campo in campos)
        {
            var seletor = seletores[campo.Campo];
            ordenada = ordenada is null
                ? campo.Decrescente ? query.OrderByDescending(seletor) : query.OrderBy(seletor)
                : campo.Decrescente ? ordenada.ThenByDescending(seletor) : ordenada.ThenBy(seletor);
        }
        ordenada ??= query.OrderBy(desempate);
        return ordenada.ThenBy(desempate);
    }

    // Padrao de busca por trecho sem acento, no mesmo desenho da leitura
    // estrutural publica: o termo perde os acentos aqui e a coluna perde
    // os dela na consulta com a cadeia de Replace. Curingas do ILike sao
    // escapados para a busca ser literal (usar escape "\\" no ILike).
    public static string? PadraoBusca(string? busca)
    {
        var termo = busca?.Trim();
        if (string.IsNullOrEmpty(termo)) return null;
        var semAcento = new string(termo.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c)
                != UnicodeCategory.NonSpacingMark).ToArray());
        var escapado = semAcento.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
        return $"%{escapado}%";
    }

    public static PaginacaoRespostaDTO<T> Paginar<T>(
        IReadOnlyList<T> itens, int pagina, int tamanhoPagina, int total) => new()
    {
        Pagina = pagina,
        TamanhoPagina = tamanhoPagina,
        TotalRegistros = total,
        TotalPaginas = total == 0 ? 0 : (int)Math.Ceiling((double)total / tamanhoPagina),
        Itens = itens
    };
}
