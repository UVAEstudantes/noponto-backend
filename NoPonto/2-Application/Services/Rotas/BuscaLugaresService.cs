using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.Rotas;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Rotas;

// Autocomplete de origem/destino da tela de rotas do adm. Reaproveita
// a base existente: POIs ativos (shopping, hospital, estacao...) e
// paradas (o nome costuma ser a rua/esquina). Ruas e locais
// conhecidos que nao estao na base vem do Nominatim (OpenStreetMap),
// limitado a regiao metropolitana do Rio, com cache em memoria e
// timeout curto: se a fonte externa falhar, devolve so a base com
// aviso, sem quebrar a tela. Servidor fraco: consultas com limite
// duro e no maximo uma chamada externa por termo (cache de 1 dia).
public sealed class BuscaLugaresService(
    TransporteDbContext db, IHttpClientFactory httpFactory)
{
    internal const int LimiteResultados = 10;
    internal const int LimitePorFonteBase = 12;
    private static readonly TimeSpan CacheValidade = TimeSpan.FromHours(24);
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Expira, LugarBuscaResposta[] Lugares)> CacheOsm = new();
    // Nominatim pede no maximo 1 requisicao por segundo.
    private static readonly SemaphoreSlim PortaOsm = new(1, 1);
    private static DateTimeOffset _ultimaChamadaOsm = DateTimeOffset.MinValue;

    public async Task<LugaresBuscaResposta> BuscarAsync(
        string? consulta, CancellationToken ct)
    {
        var termo = consulta?.Trim() ?? "";
        if (termo.Length < 3)
            return new([], "Digite pelo menos 3 letras para buscar o lugar.");
        if (termo.Length > 120) termo = termo[..120];

        var padrao = ConsultaAdmin.PadraoBusca(termo)!;
        var pois = await db.Pois.AsNoTracking()
            .Where(x => x.StatusCuradoria == StatusCuradoriaPoi.Ativo
                && EF.Functions.ILike(x.Nome.ToLower()
                    .Replace("á", "a").Replace("à", "a").Replace("ã", "a").Replace("â", "a")
                    .Replace("é", "e").Replace("ê", "e").Replace("í", "i")
                    .Replace("ó", "o").Replace("ô", "o").Replace("õ", "o")
                    .Replace("ú", "u").Replace("ü", "u").Replace("ç", "c"), padrao, "\\"))
            .OrderByDescending(x => x.Destaque)
            .ThenBy(x => x.Prioridade).ThenBy(x => x.Nome)
            .Take(LimitePorFonteBase)
            .Select(x => new LugarBuscaResposta(
                x.Nome, RotuloCategoria(x.Categoria), "poi", "base",
                x.Localizacao.Y, x.Localizacao.X))
            .ToListAsync(ct);
        var paradas = await db.Paradas.AsNoTracking()
            .Where(x => EF.Functions.ILike(x.Nome.ToLower()
                    .Replace("á", "a").Replace("à", "a").Replace("ã", "a").Replace("â", "a")
                    .Replace("é", "e").Replace("ê", "e").Replace("í", "i")
                    .Replace("ó", "o").Replace("ô", "o").Replace("õ", "o")
                    .Replace("ú", "u").Replace("ü", "u").Replace("ç", "c"), padrao, "\\"))
            .OrderBy(x => x.Nome)
            .Take(LimitePorFonteBase)
            .Select(x => new LugarBuscaResposta(
                x.Nome,
                x.TipoLocal == TiposLocalParada.Estacao ? "Estação" : "Parada",
                "parada", "base", x.Localizacao.Y, x.Localizacao.X))
            .ToListAsync(ct);

        var (osm, aviso) = await BuscarOsmAsync(termo, ct);
        return new(Combinar(termo, pois, paradas, osm), aviso);
    }

    // Cadeia de Replace igual a da busca de POIs do adm: coluna perde
    // os acentos na consulta, termo em ConsultaAdmin.PadraoBusca.

    internal static string RotuloCategoria(string categoria) => categoria switch
    {
        "hospital" => "Hospital", "terminal" => "Terminal",
        "estacao" => "Estação", "shopping" => "Shopping",
        "universidade" => "Universidade", "estadio" => "Estádio",
        "clinica_upa" => "Clínica/UPA", "supermercado" => "Supermercado",
        "farmacia" => "Farmácia", "banco" => "Banco",
        "correios" => "Correios", "faculdade" => "Faculdade",
        "mercado_feira" => "Mercado/feira", "escola" => "Escola",
        "parque" => "Parque", "atracao" => "Atração", "marco" => "Marco",
        _ => "Ponto de interesse"
    };

    internal static string Normalizar(string texto)
    {
        var semAcento = new string(texto.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c)
                != UnicodeCategory.NonSpacingMark).ToArray());
        return semAcento.Trim().ToLowerInvariant();
    }

    // Base primeiro (POI, depois parada), OSM completando. Nome que
    // comeca com o termo sobe. Mesmo nome a menos de ~200 m e o mesmo
    // lugar vindo de duas fontes: fica a primeira ocorrencia.
    internal static IReadOnlyList<LugarBuscaResposta> Combinar(
        string termo,
        IReadOnlyList<LugarBuscaResposta> pois,
        IReadOnlyList<LugarBuscaResposta> paradas,
        IReadOnlyList<LugarBuscaResposta> osm)
    {
        var termoNorm = Normalizar(termo);
        int Pontos(LugarBuscaResposta lugar, int fonte) =>
            fonte * 10 + (Normalizar(lugar.Nome).StartsWith(termoNorm) ? 0 : 5);
        var ordenados = pois.Select((l, i) => (l, Pontos(l, 0), i))
            .Concat(paradas.Select((l, i) => (l, Pontos(l, 1), i)))
            .Concat(osm.Select((l, i) => (l, Pontos(l, 2), i)))
            .OrderBy(x => x.Item2).ThenBy(x => x.i).Select(x => x.l);
        var resultado = new List<LugarBuscaResposta>();
        foreach (var lugar in ordenados)
        {
            var duplicado = resultado.Any(x =>
                Normalizar(x.Nome) == Normalizar(lugar.Nome)
                && Math.Abs(x.Latitude - lugar.Latitude) < 0.002
                && Math.Abs(x.Longitude - lugar.Longitude) < 0.002);
            if (!duplicado) resultado.Add(lugar);
            if (resultado.Count >= LimiteResultados) break;
        }
        return resultado;
    }

    private async Task<(LugarBuscaResposta[] Lugares, string? Aviso)> BuscarOsmAsync(
        string termo, CancellationToken ct)
    {
        var chave = Normalizar(termo);
        if (CacheOsm.TryGetValue(chave, out var cache)
            && cache.Expira > DateTimeOffset.UtcNow)
            return (cache.Lugares, null);
        try
        {
            await PortaOsm.WaitAsync(ct);
            try
            {
                var espera = _ultimaChamadaOsm.AddSeconds(1) - DateTimeOffset.UtcNow;
                if (espera > TimeSpan.Zero) await Task.Delay(espera, ct);
                _ultimaChamadaOsm = DateTimeOffset.UtcNow;
                // viewbox da regiao metropolitana do Rio, bounded: rua
                // homonima de outro estado nao entra na sugestao.
                var url = "https://nominatim.openstreetmap.org/search?format=jsonv2"
                    + "&limit=8&addressdetails=1&bounded=1"
                    + "&viewbox=-43.85,-22.70,-43.05,-23.15"
                    + "&accept-language=pt-BR&q="
                    + Uri.EscapeDataString(termo + ", Rio de Janeiro");
                var cliente = httpFactory.CreateClient("nominatim-lugares");
                var itens = await cliente.GetFromJsonAsync<List<ItemNominatim>>(url, ct)
                    ?? [];
                var lugares = itens
                    .Where(x => double.TryParse(x.Lat, CultureInfo.InvariantCulture, out _)
                        && double.TryParse(x.Lon, CultureInfo.InvariantCulture, out _))
                    .Select(x => new LugarBuscaResposta(
                        NomeCurto(x), Detalhe(x),
                        x.Class == "highway" ? "rua" : "lugar", "osm",
                        double.Parse(x.Lat!, CultureInfo.InvariantCulture),
                        double.Parse(x.Lon!, CultureInfo.InvariantCulture)))
                    .ToArray();
                CacheOsm[chave] = (DateTimeOffset.UtcNow.Add(CacheValidade), lugares);
                return (lugares, null);
            }
            finally { PortaOsm.Release(); }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return ([], "Busca de ruas indisponível agora; mostrando só lugares e paradas da base.");
        }
    }

    private static string NomeCurto(ItemNominatim item)
    {
        if (!string.IsNullOrWhiteSpace(item.Name)) return item.Name.Trim();
        var primeiro = item.DisplayName?.Split(',')[0].Trim();
        return string.IsNullOrWhiteSpace(primeiro) ? "Lugar sem nome" : primeiro;
    }

    private static string? Detalhe(ItemNominatim item)
    {
        var endereco = item.Address;
        var partes = new[]
        {
            endereco?.Road, endereco?.Suburb ?? endereco?.Neighbourhood,
            endereco?.City ?? endereco?.Town ?? endereco?.Municipality
        }.Where(x => !string.IsNullOrWhiteSpace(x)
            && Normalizar(x!) != Normalizar(NomeCurto(item)));
        var detalhe = string.Join(" · ", partes);
        return detalhe.Length == 0 ? "OpenStreetMap" : detalhe;
    }

    private sealed class ItemNominatim
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("display_name")]
        public string? DisplayName { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("lat")]
        public string? Lat { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("lon")]
        public string? Lon { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("class")]
        public string? Class { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("address")]
        public EnderecoNominatim? Address { get; set; }
    }

    private sealed class EnderecoNominatim
    {
        [System.Text.Json.Serialization.JsonPropertyName("road")]
        public string? Road { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("suburb")]
        public string? Suburb { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("neighbourhood")]
        public string? Neighbourhood { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("city")]
        public string? City { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("town")]
        public string? Town { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("municipality")]
        public string? Municipality { get; set; }
    }
}
