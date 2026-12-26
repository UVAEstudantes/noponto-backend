namespace NoPonto.Application.GPS;

// Estratos de julgamento da ponte ITS em sombra. Os totais gerais e do
// filtro seguro nao dizem onde a identidade quebra: a mesma divergencia
// pode vir de episodio longo, fim de rota, sentido velho da zirix com
// posicao da conecta ou retorno tardio do GTFS. Aqui cada ponte criada
// entra em faixas fixas (allowlist, sem valor livre) e o desfecho e
// contado nas mesmas faixas, para o painel mostrar contagem bruta com
// denominador explicito: divergencia sobre julgadas
// (correta + errada) e sem retorno sobre desfechos fechados
// (correta + errada + sem retorno). Nada aqui publica posicao nem
// alimenta ETA, Radar, frequencia ou historico; e so a memoria da
// medicao, no mesmo agregado horario ja existente.
public sealed record ItsPonteEstratoEstado(
    string Escopo, string Dimensao, string Valor,
    long Entradas, long Correta, long Errada,
    long ErradaLinha, long ErradaSentido, long ErradaProgresso,
    long ErradaDistancia, long SemRetorno)
{
    public long Julgadas => Correta + Errada;
    public long Desfechos => Julgadas + SemRetorno;
    public long Pendentes => Math.Max(0, Entradas - Desfechos);
    public double? DivergenciaPercentual => Julgadas == 0
        ? null : Math.Round(100.0 * Errada / Julgadas, 1);
    public double? SemRetornoPercentual => Desfechos == 0
        ? null : Math.Round(100.0 * SemRetorno / Desfechos, 1);
}

// Faixas de uma ponte, decididas na consulta. A latencia do retorno so
// existe no julgamento e entra a parte.
public sealed record ItsPonteFaixas(
    string Tipo, string Duracao, string Progresso,
    string Fornecedores, string IdadeSentido)
{
    public IEnumerable<(string Dimensao, string Valor)> Todas()
    {
        yield return ("tipo", Tipo);
        yield return ("duracao", Duracao);
        yield return ("progresso", Progresso);
        yield return ("fornecedores", Fornecedores);
        yield return ("idade_sentido", IdadeSentido);
    }
}

public static class ItsPonteEstratos
{
    public const string Geral = "geral";
    public const string Segura = "segura";

    // Catalogo fechado: dimensao -> valores possiveis, na ordem de
    // leitura do painel. Chave de contador fora do catalogo e ignorada
    // na reconstrucao do acumulado.
    public static readonly IReadOnlyDictionary<string, string[]> Catalogo =
        new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["tipo"] = ["sumiu", "sem_sentido"],
            ["duracao"] = ["61_120", "121_300", "acima_300"],
            ["progresso"] =
                ["desconhecido", "0_50", "50_80", "80_90", "90_95", "95_100"],
            ["fornecedores"] =
            [
                "posicao_zirix_sentido_zirix",
                "posicao_conecta_sentido_zirix",
                "posicao_outro_sentido_zirix",
                "posicao_zirix_sem_sentido",
                "posicao_conecta_sem_sentido",
                "posicao_outro_sem_sentido",
            ],
            ["idade_sentido"] =
                ["ausente", "futuro", "ate_30", "31_60", "61_90", "acima_90"],
            ["latencia_retorno"] =
                ["ate_180", "181_300", "301_900", "acima_900", "sem_retorno"],
        };

    public static ItsPonteFaixas Classificar(
        string tipo, double duracaoEpisodioSegundos, double? progressoAnterior,
        string? fornecedorPosicao, bool sentidoPresente,
        DateTimeOffset? sentidoGpsEm, DateTimeOffset consultadaEm) => new(
        tipo == "sem_sentido" ? "sem_sentido" : "sumiu",
        duracaoEpisodioSegundos <= 120 ? "61_120"
            : duracaoEpisodioSegundos <= 300 ? "121_300" : "acima_300",
        progressoAnterior switch
        {
            null => "desconhecido",
            < 0.50 => "0_50",
            < 0.80 => "50_80",
            < 0.90 => "80_90",
            <= 0.95 => "90_95",
            _ => "95_100",
        },
        $"posicao_{(fornecedorPosicao is "zirix" or "conecta"
            ? fornecedorPosicao : "outro")}" +
            (sentidoPresente ? "_sentido_zirix" : "_sem_sentido"),
        !sentidoPresente || sentidoGpsEm is null ? "ausente"
            : (consultadaEm - sentidoGpsEm.Value).TotalSeconds switch
            {
                < -5 => "futuro",
                <= 30 => "ate_30",
                <= 60 => "31_60",
                <= 90 => "61_90",
                _ => "acima_90",
            });

    public static string LatenciaRetorno(double? segundosAteRetorno) =>
        segundosAteRetorno switch
        {
            null => "sem_retorno",
            <= 180 => "ate_180",
            <= 300 => "181_300",
            <= 900 => "301_900",
            _ => "acima_900",
        };

    // Chave curta e estavel no json horario do agregado:
    // pe_{g|s}_{dimensao}_{valor}_{metrica}. O catalogo fechado limita
    // o total de chaves; delta zero nao grava.
    public static string Chave(string escopo, string dimensao,
        string valor, string metrica) =>
        $"pe_{(escopo == Segura ? "s" : "g")}_{dimensao}_{valor}_{metrica}";

    public static bool TentarLerChave(string chave, out string escopo,
        out string dimensao, out string valor, out string metrica)
    {
        escopo = dimensao = valor = metrica = "";
        if (!chave.StartsWith("pe_", StringComparison.Ordinal)) return false;
        var resto = chave[3..];
        if (resto.Length < 4 || resto[1] != '_') return false;
        escopo = resto[0] switch { 'g' => Geral, 's' => Segura, _ => "" };
        if (escopo.Length == 0) return false;
        resto = resto[2..];
        foreach (var (dim, valores) in Catalogo)
        {
            if (!resto.StartsWith(dim + "_", StringComparison.Ordinal))
                continue;
            var depois = resto[(dim.Length + 1)..];
            foreach (var candidato in valores)
            {
                if (!depois.StartsWith(candidato + "_",
                        StringComparison.Ordinal))
                    continue;
                var met = depois[(candidato.Length + 1)..];
                if (met is not ("entradas" or "correta" or "errada"
                        or "errada_linha" or "errada_sentido"
                        or "errada_progresso" or "errada_distancia"
                        or "sem_retorno"))
                    return false;
                dimensao = dim;
                valor = candidato;
                metrica = met;
                return true;
            }
            return false;
        }
        return false;
    }
}

// Contadores mutaveis dos estratos dentro do servico em sombra.
public sealed class ItsPonteEstratosContadores
{
    private sealed class Celula
    {
        public long Entradas, Correta, Errada, ErradaLinha, ErradaSentido;
        public long ErradaProgresso, ErradaDistancia, SemRetorno;
    }

    private readonly Dictionary<string, Celula> _celulas =
        new(StringComparer.Ordinal);

    private Celula De(string escopo, string dimensao, string valor)
    {
        var chave = $"{escopo}|{dimensao}|{valor}";
        if (!_celulas.TryGetValue(chave, out var celula))
            _celulas[chave] = celula = new Celula();
        return celula;
    }

    // Ponte criada: entra nas faixas da consulta. A faixa de latencia
    // ainda nao existe e nao ganha entrada aqui.
    public void RegistrarEntrada(ItsPonteFaixas faixas, bool segura)
    {
        foreach (var (dimensao, valor) in faixas.Todas())
        {
            De(ItsPonteEstratos.Geral, dimensao, valor).Entradas++;
            if (segura)
                De(ItsPonteEstratos.Segura, dimensao, valor).Entradas++;
        }
    }

    // Desfecho julgado ou expirado. segundosAteRetorno nulo = sem
    // retorno dentro da janela da ponte. A latencia ganha entrada e
    // desfecho juntos, entao nela pendentes e sempre zero.
    public void RegistrarDesfecho(ItsPonteFaixas faixas, bool segura,
        double? segundosAteRetorno, bool errada, bool erradaLinha,
        bool erradaSentido, bool erradaProgresso, bool erradaDistancia)
    {
        var latencia = ItsPonteEstratos.LatenciaRetorno(segundosAteRetorno);
        foreach (var (dimensao, valor) in faixas.Todas()
            .Append(("latencia_retorno", latencia)))
        {
            Aplicar(De(ItsPonteEstratos.Geral, dimensao, valor),
                dimensao == "latencia_retorno", segundosAteRetorno,
                errada, erradaLinha, erradaSentido, erradaProgresso,
                erradaDistancia);
            if (segura)
                Aplicar(De(ItsPonteEstratos.Segura, dimensao, valor),
                    dimensao == "latencia_retorno", segundosAteRetorno,
                    errada, erradaLinha, erradaSentido, erradaProgresso,
                    erradaDistancia);
        }
    }

    private static void Aplicar(Celula celula, bool contarEntrada,
        double? segundosAteRetorno, bool errada, bool erradaLinha,
        bool erradaSentido, bool erradaProgresso, bool erradaDistancia)
    {
        if (contarEntrada) celula.Entradas++;
        if (segundosAteRetorno is null)
        {
            celula.SemRetorno++;
            return;
        }
        if (erradaLinha) celula.ErradaLinha++;
        if (erradaSentido) celula.ErradaSentido++;
        if (erradaProgresso) celula.ErradaProgresso++;
        if (erradaDistancia) celula.ErradaDistancia++;
        if (errada) celula.Errada++;
        else celula.Correta++;
    }

    public IReadOnlyList<ItsPonteEstratoEstado> Estado() =>
        ItsPonteEstratos.Catalogo
            .SelectMany(dim => dim.Value.Select(valor => (dim.Key, valor)))
            .SelectMany(x => new[] { ItsPonteEstratos.Geral,
                    ItsPonteEstratos.Segura }
                .Select(escopo => (escopo, x.Key, x.valor)))
            .Select(x =>
            {
                var c = _celulas.GetValueOrDefault(
                    $"{x.escopo}|{x.Key}|{x.valor}");
                return new ItsPonteEstratoEstado(x.escopo, x.Key, x.valor,
                    c?.Entradas ?? 0, c?.Correta ?? 0, c?.Errada ?? 0,
                    c?.ErradaLinha ?? 0, c?.ErradaSentido ?? 0,
                    c?.ErradaProgresso ?? 0, c?.ErradaDistancia ?? 0,
                    c?.SemRetorno ?? 0);
            })
            .Where(x => x.Entradas > 0)
            .ToArray();

    // Reconstrucao do acumulado a partir dos contadores persistidos.
    public static IReadOnlyList<ItsPonteEstratoEstado> DeContadores(
        IReadOnlyDictionary<string, long> contadores)
    {
        var celulas = new Dictionary<string, Celula>(StringComparer.Ordinal);
        foreach (var (chave, total) in contadores)
        {
            if (!ItsPonteEstratos.TentarLerChave(chave, out var escopo,
                    out var dimensao, out var valor, out var metrica))
                continue;
            var id = $"{escopo}|{dimensao}|{valor}";
            if (!celulas.TryGetValue(id, out var celula))
                celulas[id] = celula = new Celula();
            switch (metrica)
            {
                case "entradas": celula.Entradas = total; break;
                case "correta": celula.Correta = total; break;
                case "errada": celula.Errada = total; break;
                case "errada_linha": celula.ErradaLinha = total; break;
                case "errada_sentido": celula.ErradaSentido = total; break;
                case "errada_progresso":
                    celula.ErradaProgresso = total; break;
                case "errada_distancia":
                    celula.ErradaDistancia = total; break;
                case "sem_retorno": celula.SemRetorno = total; break;
            }
        }
        var contadoresEstratos = new ItsPonteEstratosContadores();
        foreach (var (id, celula) in celulas)
            contadoresEstratos._celulas[id] = celula;
        return contadoresEstratos.Estado();
    }
}
