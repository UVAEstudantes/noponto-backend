using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Json;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.Rotas;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Rotas;

// Autocomplete de origem/destino da tela de rotas do adm. Reaproveita
// a base existente: POIs ativos (shopping, hospital, estacao...) e
// paradas (o nome costuma ser a rua/esquina). Ruas, enderecos e
// locais conhecidos que nao estao na base vem do Nominatim
// (OpenStreetMap), limitado a regiao metropolitana do Rio, com cache
// em memoria e timeout curto: se a fonte externa falhar, devolve so
// a base com aviso, sem quebrar a tela. Servidor fraco: consultas
// com limite duro, no maximo duas chamadas externas por termo e
// cache de 1 dia por termo.
//
// A busca e por tokens, nao pela frase inteira: "UVA Tijuca" nao
// casa com o nome de nenhum POI, entao sigla conhecida expande para
// o nome inteiro (UVA vira Universidade Veiga de Almeida) na base e
// no Nominatim, e endereco com numero ("Rua Ibituruna, 108") vai
// como consulta estruturada de endereco, porque a consulta livre com
// numero nao acha nada no OSM do Rio. A ordenacao final e por
// relevancia para o termo, para POI e parada da base nao esconderem
// o endereco ou o local externo que a pessoa procurou.
public sealed class BuscaLugaresService(
    TransporteDbContext db, IHttpClientFactory httpFactory)
{
    internal const int LimiteResultados = 15;
    internal const int LimitePorFonteBase = 12;
    internal const int LimiteOsm = 15;
    private static readonly TimeSpan CacheValidade = TimeSpan.FromHours(24);
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Expira, LugarBuscaResposta[] Lugares)> CacheOsm = new();
    private static readonly ConcurrentDictionary<string, (DateTimeOffset Expira, LugaresBuscaResposta Resposta)> CacheBusca = new();
    // Nominatim pede no maximo 1 requisicao por segundo.
    private static readonly SemaphoreSlim PortaOsm = new(1, 1);
    private static DateTimeOffset _ultimaChamadaOsm = DateTimeOffset.MinValue;

    // Siglas que as pessoas digitam e o OSM e a base guardam pelo
    // nome inteiro. So entra sigla sem ambiguidade com bairro ou rua.
    private static readonly Dictionary<string, string> Siglas = new()
    {
        ["uva"] = "Universidade Veiga de Almeida",
        ["ufrj"] = "Universidade Federal do Rio de Janeiro",
        ["uerj"] = "Universidade do Estado do Rio de Janeiro",
        ["uff"] = "Universidade Federal Fluminense",
        ["unirio"] = "Universidade Federal do Estado do Rio de Janeiro",
        ["puc"] = "Pontifícia Universidade Católica do Rio de Janeiro",
        ["fgv"] = "Fundação Getulio Vargas",
        ["unisuam"] = "Centro Universitário Augusto Motta",
        ["unicarioca"] = "Centro Universitário Carioca",
        ["unigranrio"] = "Universidade do Grande Rio"
    };

    private static readonly Dictionary<string, string> AbreviaturasVia = new()
    {
        ["av"] = "avenida", ["r"] = "rua", ["estr"] = "estrada",
        ["rod"] = "rodovia", ["trav"] = "travessa", ["pca"] = "praça",
        ["al"] = "alameda", ["lgo"] = "largo"
    };

    private static readonly HashSet<string> TiposVia = new()
    {
        "rua", "avenida", "estrada", "rodovia", "travessa", "praca",
        "alameda", "largo", "beco", "caminho", "via", "ladeira",
        "av", "estr", "rod", "trav", "pca", "al", "lgo", "r"
    };

    private static readonly HashSet<string> PalavrasVazias = new()
    {
        "de", "da", "do", "das", "dos", "e", "em", "no", "na", "nos",
        "nas", "ao", "a", "o", "rio", "janeiro", "rj", "brasil"
    };

    // Palavra generica nao discrimina sozinha: vai por ultimo na
    // busca da base e nao conta como acerto forte na ordenacao.
    private static readonly HashSet<string> PalavrasGenericas = new()
    {
        "universidade", "faculdade", "instituto", "centro", "escola",
        "colegio", "hospital", "shopping", "mercado", "igreja",
        "parque", "praca", "estacao", "terminal", "federal", "estadual"
    };

    public async Task<LugaresBuscaResposta> BuscarAsync(
        string? consulta, CancellationToken ct)
    {
        var termo = consulta?.Trim() ?? "";
        if (termo.Length < 3)
            return new([], "Digite pelo menos 3 letras para buscar o lugar.");
        if (termo.Length > 120) termo = termo[..120];
        var chaveBusca = Normalizar(termo);
        if (CacheBusca.TryGetValue(chaveBusca, out var emCache)
            && emCache.Expira > DateTimeOffset.UtcNow)
            return emCache.Resposta;

        // Cadeia de Replace igual a da busca de POIs do adm: a coluna
        // perde os acentos na consulta, o token no PadraoBusca.
        var pois = new List<LugarBuscaResposta>();
        var paradas = new List<LugarBuscaResposta>();
        foreach (var token in TokensBase(termo))
        {
            var padrao = ConsultaAdmin.PadraoBusca(token)!;
            pois.AddRange(await db.Pois.AsNoTracking()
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
                .ToListAsync(ct));
            paradas.AddRange(await db.Paradas.AsNoTracking()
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
                .ToListAsync(ct));
        }

        // Entrada conhecida difere do ponto do POI (meio do campus):
        // rota a pe tem que terminar na porta, nao atravessar a
        // quadra pelo lado oposto. UVA: entrada Rua Ibituruna, 108.
        var (osmBruto, aviso) = await BuscarOsmAsync(termo, ct);
        LugarBuscaResposta Entrada(LugarBuscaResposta lugar) =>
            Normalizar(lugar.Nome).Contains("veiga de almeida")
                ? lugar with
                { Latitude = -22.911929, Longitude = -43.221592 }
                : lugar;
        for (var i = 0; i < pois.Count; i++) pois[i] = Entrada(pois[i]);
        var osm = osmBruto.Select(Entrada).ToArray();
        LugaresBuscaResposta resposta = new(
            Combinar(termo, Deduplicar(pois), Deduplicar(paradas), osm), aviso);
        if (aviso is null)
        {
            if (CacheBusca.Count > 512) CacheBusca.Clear();
            CacheBusca[chaveBusca] =
                (DateTimeOffset.UtcNow.AddMinutes(10), resposta);
        }
        return resposta;
    }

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

    internal static string[] Tokens(string texto) => Normalizar(texto)
        .Split([' ', ',', '-', '/', '.', '(', ')'], StringSplitOptions.RemoveEmptyEntries);

    // Tokens que valem consulta na base, do mais especifico para o
    // mais generico, no maximo quatro: sigla expandida entra pelos
    // nomes proprios dela (veiga, almeida), nao pelo "universidade".
    internal static IReadOnlyList<string> TokensBase(string termo)
    {
        var originais = Tokens(termo)
            .Where(x => x.Length >= 3 && !PalavrasVazias.Contains(x)
                && !TiposVia.Contains(x) && !x.All(char.IsDigit))
            .Distinct().ToArray();
        var expandidos = originais
            .Where(x => Siglas.ContainsKey(x))
            .SelectMany(x => Tokens(Siglas[x]))
            .Where(x => x.Length >= 3 && !PalavrasVazias.Contains(x))
            .Distinct().ToArray();
        int Prioridade(string token) =>
            PalavrasGenericas.Contains(token) ? 2
            : expandidos.Contains(token) ? 0 : 1;
        return expandidos.Concat(originais)
            .Where(x => !Siglas.ContainsKey(x))
            .Distinct()
            .OrderBy(Prioridade)
            .Take(4).ToArray();
    }

    // Sigla conhecida no termo: devolve o nome expandido e o resto
    // do termo (bairro, campus), ou null se nao houver sigla.
    internal static (string Expandido, string Resto)? ExpandirSigla(string termo)
    {
        var tokens = Tokens(termo);
        var indice = Array.FindIndex(tokens, x => Siglas.ContainsKey(x));
        if (indice < 0) return null;
        var resto = string.Join(' ', tokens
            .Where((_, i) => i != indice && !PalavrasVazias.Contains(tokens[i])));
        return (Siglas[tokens[indice]], resto);
    }

    internal sealed record EnderecoBuscado(string Rua, string Numero, string? Bairro);

    // Endereco com numero: "Rua Conde de Bonfim, 1000, Tijuca",
    // "Rua Ibituruna 108 Tijuca" e "108 Rua Ibituruna, Maracanã".
    // Sem tipo de via e sem virgula nao e endereco, e nome de lugar
    // com numero (Shopping 45, Linha 1), que segue busca livre.
    internal static EnderecoBuscado? DetectarEndereco(string termo)
    {
        var limpo = Regex.Replace(termo, @"(?i)\bn[ºo°]\.?\s*", " ");
        var segmentos = limpo.Split([',', ';'], StringSplitOptions.TrimEntries
            | StringSplitOptions.RemoveEmptyEntries);
        if (segmentos.Length == 0) return null;
        var palavras = segmentos[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var normalizadas = palavras.Select(Normalizar).ToArray();
        var indiceNumero = Array.FindIndex(normalizadas,
            x => Regex.IsMatch(x, @"^\d{1,6}[a-z]?$"));
        var indiceVia = Array.FindIndex(normalizadas, x => TiposVia.Contains(x));
        if (indiceNumero < 0)
        {
            // "Rua Conde de Bonfim, 1000, Tijuca" e "Av. Presidente
            // Vargas, 1000 - Centro": o numero abre um segmento
            // depois da rua, e o resto desse segmento e o bairro.
            for (var i = 1; i < segmentos.Length; i++)
            {
                var casamento = Regex.Match(segmentos[i],
                    @"^(\d{1,6}[a-zA-Z]?)\b\s*-?\s*(.*)$");
                if (!casamento.Success) continue;
                var partesBairro = new[] { casamento.Groups[2].Value }
                    .Concat(segmentos.Skip(i + 1))
                    .Where(x => !string.IsNullOrWhiteSpace(x));
                return MontarEndereco(segmentos[0],
                    casamento.Groups[1].Value,
                    string.Join(", ", partesBairro));
            }
            return null;
        }
        if (indiceVia < 0 && segmentos.Length < 2) return null;

        string rua;
        string? bairro = segmentos.Length > 1
            ? string.Join(", ", segmentos.Skip(1)
                .Where(x => !Regex.IsMatch(Normalizar(x), @"^\d{1,6}[a-z]?$")))
            : null;
        if (indiceVia >= 0 && indiceNumero > indiceVia)
        {
            rua = string.Join(' ', palavras[indiceVia..indiceNumero]);
            var depois = string.Join(' ', palavras[(indiceNumero + 1)..]
                .Where(x => !PalavrasVazias.Contains(Normalizar(x))));
            if (depois.Length > 0)
                bairro = bairro is null ? depois : $"{depois}, {bairro}";
        }
        else if (indiceVia > indiceNumero)
        {
            rua = string.Join(' ', palavras[indiceVia..]);
        }
        else
        {
            // "Conde de Bonfim 1000, Tijuca": sem tipo de via, a rua
            // e o que vem antes do numero no primeiro segmento.
            if (indiceNumero == 0) return null;
            rua = string.Join(' ', palavras[..indiceNumero]);
        }
        return MontarEndereco(rua, normalizadas[indiceNumero], bairro);
    }

    private static EnderecoBuscado? MontarEndereco(
        string rua, string numero, string? bairro)
    {
        var palavras = rua.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (palavras.Length == 0) return null;
        if (AbreviaturasVia.TryGetValue(
                Normalizar(palavras[0]).TrimEnd('.'), out var via))
            palavras[0] = char.ToUpperInvariant(via[0]) + via[1..];
        rua = string.Join(' ', palavras).Trim(' ', '-', '.');
        if (rua.Length < 4) return null;
        bairro = string.IsNullOrWhiteSpace(bairro) ? null : bairro.Trim(' ', '-');
        if (bairro is not null && PalavrasVazias.Contains(Normalizar(bairro)))
            bairro = null;
        return new(rua, numero.ToUpperInvariant(), bairro);
    }

    internal sealed record PlanoOsm(
        IReadOnlyList<string> Urls, bool ExecutarTodas, string? NumeroBuscado);

    // Consultas ao Nominatim para o termo. Endereco vai estruturado
    // (street com numero, city, state), com a livre de reserva se a
    // estruturada nao achar nada. Sigla expandida vai sozinha e com
    // o resto do termo, porque "Universidade Veiga de Almeida
    // Tijuca" so acha o campus da Barra: as duas respostas juntas,
    // ordenadas pela relevancia, mostram o campus certo primeiro.
    // Termo comum vai livre com o contexto da cidade, e sem o
    // contexto de reserva se nao achar nada.
    internal static PlanoOsm PlanejarOsm(string termo)
    {
        const string baseUrl = "https://nominatim.openstreetmap.org/search?format=jsonv2"
            + "&addressdetails=1&bounded=1&viewbox=-43.85,-22.70,-43.05,-23.15"
            + "&accept-language=pt-BR";
        string Livre(string consulta) =>
            $"{baseUrl}&limit={LimiteOsm}&q={Uri.EscapeDataString(consulta)}";

        var endereco = DetectarEndereco(termo);
        if (endereco is not null)
        {
            var estruturada = baseUrl + $"&limit={LimiteOsm}"
                + "&street=" + Uri.EscapeDataString($"{endereco.Numero} {endereco.Rua}")
                + "&city=" + Uri.EscapeDataString("Rio de Janeiro")
                + "&state=" + Uri.EscapeDataString("Rio de Janeiro")
                + "&country=" + Uri.EscapeDataString("Brasil");
            return new([estruturada, Livre(termo + ", Rio de Janeiro")],
                false, endereco.Numero);
        }
        var sigla = ExpandirSigla(termo);
        if (sigla is not null)
        {
            var urls = new List<string> { Livre(sigla.Value.Expandido + ", Rio de Janeiro") };
            if (sigla.Value.Resto.Length > 0)
                urls.Add(Livre($"{sigla.Value.Expandido} {sigla.Value.Resto}, Rio de Janeiro"));
            return new(urls, true, null);
        }
        return new([Livre(termo + ", Rio de Janeiro"), Livre(termo)], false, null);
    }

    // Grupos de tokens do termo para pontuar relevancia: cada token
    // vale por ele ou pela expansao dele (sigla e abreviatura de via
    // contam pelo nome inteiro). Numero e tipo de via nao pontuam.
    private static IReadOnlyList<string[]> GruposDoTermo(string termo)
    {
        var grupos = new List<string[]>();
        foreach (var token in Tokens(termo).Distinct())
        {
            if (PalavrasVazias.Contains(token) || TiposVia.Contains(token)
                || token.All(char.IsDigit) || token.Length < 3) continue;
            if (Siglas.TryGetValue(token, out var expandido))
                grupos.Add(Tokens(expandido)
                    .Where(x => !PalavrasVazias.Contains(x)
                        && !PalavrasGenericas.Contains(x)).ToArray());
            else
                grupos.Add([token]);
        }
        return grupos.Where(x => x.Length > 0).ToArray();
    }

    // Quanto um token aparece no lugar: no nome vale inteiro, no
    // detalhe vale pelo trecho (bairro) em que aparece. "Tijuca"
    // dentro de "Barra da Tijuca" e outro bairro, vale pouco;
    // "Barra" no comeco do mesmo trecho vale quase inteiro.
    private static double AcertoToken(string token, string nomeNorm, string? detalheNorm)
    {
        if (Tokens(nomeNorm).Contains(token)) return 1;
        if (detalheNorm is null) return 0;
        var melhor = 0.0;
        foreach (var trecho in detalheNorm.Split('·', StringSplitOptions.TrimEntries))
        {
            if (trecho == token) melhor = Math.Max(melhor, 0.9);
            else if (trecho.StartsWith(token + " ")) melhor = Math.Max(melhor, 0.8);
            else if (Tokens(trecho).Contains(token)) melhor = Math.Max(melhor, 0.25);
        }
        return melhor;
    }

    // Ordena base e OSM juntos pela relevancia para o termo, com
    // teto de paradas e da base na primeira passada para resultado
    // externo relevante nao ficar escondido atras de parada com o
    // mesmo nome de rua. Mesmo nome perto e o mesmo lugar vindo de
    // duas fontes; trecho de rua repetido com o mesmo bairro tambem
    // e um lugar so. Fica a primeira ocorrencia, a de maior nota.
    internal static IReadOnlyList<LugarBuscaResposta> Combinar(
        string termo,
        IReadOnlyList<LugarBuscaResposta> pois,
        IReadOnlyList<LugarBuscaResposta> paradas,
        IReadOnlyList<LugarBuscaResposta> osm)
    {
        var grupos = GruposDoTermo(termo);
        var termoNorm = Normalizar(termo);
        var expandidoNorm = ExpandirSigla(termo) is { } sigla
            ? Normalizar(sigla.Expandido) : null;
        var temNumero = DetectarEndereco(termo) is not null;
        double Cobertura(LugarBuscaResposta lugar)
        {
            var nomeNorm = Normalizar(lugar.Nome);
            var detalheNorm = lugar.Detalhe is null ? null : Normalizar(lugar.Detalhe);
            return grupos.Count == 0 ? 1
                : grupos.Average(grupo => grupo.Max(token =>
                    AcertoToken(token, nomeNorm, detalheNorm)));
        }
        double Nota(LugarBuscaResposta lugar, int ordem)
        {
            var nomeNorm = Normalizar(lugar.Nome);
            var cobertura = Cobertura(lugar);
            var nota = cobertura * 100 - Math.Min(ordem, 20) * 0.1;
            if (nomeNorm == termoNorm || nomeNorm == expandidoNorm) nota += 15;
            if (nomeNorm.StartsWith(termoNorm)
                || (expandidoNorm is not null && nomeNorm.StartsWith(expandidoNorm)))
                nota += 10;
            if (temNumero && lugar.Tipo == "endereco") nota += 30;
            else if (temNumero && lugar.Tipo == "rua") nota += 10;
            nota += lugar.Tipo == "poi" ? 6 : lugar.Tipo == "parada" ? 3 : 0;
            return nota;
        }
        var ordenados = pois.Select((l, i) => (Lugar: l, Nota: Nota(l, i)))
            .Concat(paradas.Select((l, i) => (Lugar: l, Nota: Nota(l, i))))
            .Concat(osm.Select((l, i) => (Lugar: l, Nota: Nota(l, i))))
            .Where(x => Cobertura(x.Lugar) > 0)
            .OrderByDescending(x => x.Nota)
            .Select(x => x.Lugar)
            .ToArray();

        var resultado = new List<LugarBuscaResposta>();
        bool Duplicado(LugarBuscaResposta lugar) => resultado.Any(x =>
            Normalizar(x.Nome) == Normalizar(lugar.Nome)
            && (Math.Abs(x.Latitude - lugar.Latitude) < 0.0025
                && Math.Abs(x.Longitude - lugar.Longitude) < 0.0025
                || (lugar.Tipo is "rua" or "endereco"
                    && x.Tipo is "rua" or "endereco"
                    && Normalizar(x.Detalhe ?? "") == Normalizar(lugar.Detalhe ?? ""))));
        // Primeira passada com tetos, segunda completando: parada e
        // base nao ocupam a lista inteira quando ha OSM relevante.
        foreach (var comTeto in new[] { true, false })
        {
            foreach (var lugar in ordenados)
            {
                if (resultado.Count >= LimiteResultados) break;
                if (resultado.Contains(lugar) || Duplicado(lugar)) continue;
                if (comTeto && lugar.Tipo == "parada"
                    && resultado.Count(x => x.Tipo == "parada") >= 8) continue;
                if (comTeto && lugar.Fonte == "base"
                    && resultado.Count(x => x.Fonte == "base") >= 11
                    && ordenados.Any(x => x.Fonte == "osm")) continue;
                resultado.Add(lugar);
            }
        }
        return resultado;
    }

    private static IReadOnlyList<LugarBuscaResposta> Deduplicar(
        IReadOnlyList<LugarBuscaResposta> lugares) => lugares
        .GroupBy(x => (Normalizar(x.Nome), x.Latitude, x.Longitude))
        .Select(g => g.First()).ToArray();

    private async Task<(LugarBuscaResposta[] Lugares, string? Aviso)> BuscarOsmAsync(
        string termo, CancellationToken ct)
    {
        var chave = Normalizar(termo);
        if (CacheOsm.TryGetValue(chave, out var cache)
            && cache.Expira > DateTimeOffset.UtcNow)
            return (cache.Lugares, null);
        var plano = PlanejarOsm(termo);
        try
        {
            var lugares = new List<LugarBuscaResposta>();
            foreach (var url in plano.Urls)
            {
                lugares.AddRange(await ChamarNominatimAsync(url, plano.NumeroBuscado, ct));
                if (!plano.ExecutarTodas && lugares.Count > 0) break;
            }
            var resultado = Deduplicar(lugares).ToArray();
            CacheOsm[chave] = (DateTimeOffset.UtcNow.Add(CacheValidade), resultado);
            return (resultado, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception)
        {
            return ([], "Busca de ruas indisponível agora; mostrando só lugares e paradas da base.");
        }
    }

    private async Task<LugarBuscaResposta[]> ChamarNominatimAsync(
        string url, string? numeroBuscado, CancellationToken ct)
    {
        await PortaOsm.WaitAsync(ct);
        try
        {
            var espera = _ultimaChamadaOsm.AddSeconds(1) - DateTimeOffset.UtcNow;
            if (espera > TimeSpan.Zero) await Task.Delay(espera, ct);
            _ultimaChamadaOsm = DateTimeOffset.UtcNow;
            var cliente = httpFactory.CreateClient("nominatim-lugares");
            var itens = await cliente.GetFromJsonAsync<List<ItemNominatim>>(url, ct)
                ?? [];
            return itens
                .Where(x => double.TryParse(x.Lat, CultureInfo.InvariantCulture, out _)
                    && double.TryParse(x.Lon, CultureInfo.InvariantCulture, out _))
                .Select(x => Converter(x, numeroBuscado))
                .ToArray();
        }
        finally { PortaOsm.Release(); }
    }

    internal static LugarBuscaResposta Converter(
        ItemNominatim item, string? numeroBuscado)
    {
        var endereco = item.Address;
        // jsonv2 chama de category; class era o formato antigo e
        // vinha sempre vazio, entao rua nunca era marcada como rua.
        var categoria = item.Category ?? item.Class;
        var ehVia = categoria == "highway";
        var numero = endereco?.HouseNumber ?? numeroBuscado;
        string nome;
        string tipo;
        if (ehVia && numeroBuscado is not null)
        {
            nome = $"{endereco?.Road ?? NomeCurto(item)}, {numero}";
            tipo = "endereco";
        }
        else if (ehVia)
        {
            nome = NomeCurto(item);
            tipo = "rua";
        }
        else
        {
            nome = NomeCurto(item);
            tipo = numeroBuscado is not null && endereco?.HouseNumber is not null
                ? "endereco" : "lugar";
        }
        return new(nome, Detalhe(item, tipo, numeroBuscado), tipo, "osm",
            double.Parse(item.Lat!, CultureInfo.InvariantCulture),
            double.Parse(item.Lon!, CultureInfo.InvariantCulture));
    }

    private static string NomeCurto(ItemNominatim item)
    {
        if (!string.IsNullOrWhiteSpace(item.Name)) return item.Name.Trim();
        var primeiro = item.DisplayName?.Split(',')[0].Trim();
        return string.IsNullOrWhiteSpace(primeiro) ? "Lugar sem nome" : primeiro;
    }

    private static string? RotuloTipoOsm(string? tipo) => tipo switch
    {
        "university" => "Universidade", "college" => "Faculdade",
        "school" => "Escola", "hospital" => "Hospital",
        "clinic" => "Clínica", "pharmacy" => "Farmácia",
        "marketplace" => "Mercado", "supermarket" => "Supermercado",
        "mall" => "Shopping", "stadium" => "Estádio",
        "station" => "Estação", "bus_station" => "Terminal",
        "park" => "Parque", "church" => "Igreja",
        "place_of_worship" => "Igreja", "museum" => "Museu",
        "theatre" => "Teatro", "cinema" => "Cinema",
        "suburb" => "Bairro", "neighbourhood" => "Bairro",
        _ => null
    };

    private static string? Detalhe(
        ItemNominatim item, string tipo, string? numeroBuscado)
    {
        var endereco = item.Address;
        var nome = NomeCurto(item);
        var partes = new List<string?>();
        // Numero buscado sem numero no cadastro do OSM: o ponto e o
        // trecho da rua, aproximado, e o detalhe diz isso.
        if (tipo == "endereco" && endereco?.HouseNumber is null
            && numeroBuscado is not null)
            partes.Add("número aproximado");
        if (tipo == "lugar") partes.Add(RotuloTipoOsm(item.Type));
        var ruaComNumero = endereco?.Road is null ? null
            : endereco.HouseNumber is null ? endereco.Road
            : $"{endereco.Road}, {endereco.HouseNumber}";
        partes.Add(ruaComNumero);
        partes.Add(endereco?.Suburb ?? endereco?.Neighbourhood);
        partes.Add(endereco?.City ?? endereco?.Town ?? endereco?.Municipality);
        var detalhe = string.Join(" · ", partes
            .Where(x => !string.IsNullOrWhiteSpace(x)
                && Normalizar(x!) != Normalizar(nome)
                && !(tipo is "rua" or "endereco"
                    && Normalizar(x!) == Normalizar(endereco?.Road ?? "")))
            .DistinctBy(x => Normalizar(x!)));
        return detalhe.Length == 0 ? "OpenStreetMap" : detalhe;
    }

    internal sealed class ItemNominatim
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("display_name")]
        public string? DisplayName { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("lat")]
        public string? Lat { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("lon")]
        public string? Lon { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("category")]
        public string? Category { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("class")]
        public string? Class { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("type")]
        public string? Type { get; set; }
        [System.Text.Json.Serialization.JsonPropertyName("address")]
        public EnderecoNominatim? Address { get; set; }
    }

    internal sealed class EnderecoNominatim
    {
        [System.Text.Json.Serialization.JsonPropertyName("house_number")]
        public string? HouseNumber { get; set; }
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
