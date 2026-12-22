using NetTopologySuite.Geometries;

namespace NoPonto.Domain.Entities
{
    // Ponto de interesse da tela da linha: mercado, shopping, hospital
    // e afins ligados a parada onde descer. A base antiga (nome,
    // categoria, localizacao, prioridade) ganha origem OSM para
    // dedupe e curadoria que vence a importacao em lote. Nome e
    // categoria exibidos podem ser editados no painel; OsmNome e
    // OsmCategoria guardam o que veio da fonte para comparar.
    public class Poi : BaseEntity
    {
        public string Nome { get; set; } = null!;
        public string Categoria { get; set; } = null!;
        public Point Localizacao { get; set; } = null!;
        public int Prioridade { get; set; }  // nova propriedade para ordenação

        // Origem: OSM importado em lote ou MANUAL cadastrado no painel.
        // Manual nunca e apagado nem sobrescrito por importacao.
        public string Origem { get; set; } = OrigensPoi.Osm;
        public string? OsmTipo { get; set; }
        public long? OsmId { get; set; }
        public string? OsmNome { get; set; }
        public string? OsmCategoria { get; set; }
        public bool Destaque { get; set; }
        // ATIVO aparece; OCULTO e curadoria escondendo; SUMIDO_OSM e
        // candidato a remocao porque sumiu da fonte, sem sumir sozinho.
        public string StatusCuradoria { get; set; } = StatusCuradoriaPoi.Ativo;
        public bool EditadoManualmente { get; set; }
        public DateTimeOffset? UltimaVezVistoOsmEmUtc { get; set; }

        public ICollection<PoiParada> PoiParadas { get; set; } = new List<PoiParada>();
    }

    public static class OrigensPoi
    {
        public const string Osm = "OSM";
        public const string Manual = "MANUAL";
    }

    public static class StatusCuradoriaPoi
    {
        public const string Ativo = "ATIVO";
        public const string Oculto = "OCULTO";
        public const string SumidoOsm = "SUMIDO_OSM";

        public static string? Normalizar(string? valor) => valor?.Trim().ToUpperInvariant() switch
        {
            Ativo => Ativo,
            Oculto => Oculto,
            SumidoOsm => SumidoOsm,
            _ => null
        };
    }

    // Categorias fechadas do POI, com prioridade base e raio de
    // ligacao com a parada. Fora da lista nao entra: posto,
    // conveniencia e loja generica poluem e quase nunca sao destino
    // de onibus. Raio grande so para gerador de viagem cuja entrada
    // fica longe da parada; cotidiano fica perto.
    public static class CategoriasPoi
    {
        public sealed record Definicao(string Categoria, int Prioridade, double RaioMetros);

        public static readonly IReadOnlyList<Definicao> Todas =
        [
            new("hospital", 1, 800),
            new("terminal", 1, 800),
            new("estacao", 1, 800),
            new("shopping", 1, 800),
            new("universidade", 1, 800),
            new("estadio", 1, 800),
            new("clinica_upa", 2, 400),
            new("supermercado", 2, 300),
            new("farmacia", 2, 300),
            new("banco", 2, 300),
            new("correios", 2, 300),
            new("faculdade", 2, 600),
            new("mercado_feira", 2, 400),
            new("escola", 3, 300),
            new("parque", 3, 600),
            new("atracao", 3, 600),
            new("marco", 3, 600),
        ];

        private static readonly Dictionary<string, Definicao> PorNome =
            Todas.ToDictionary(x => x.Categoria, StringComparer.OrdinalIgnoreCase);

        public static Definicao? Buscar(string? categoria) =>
            categoria is not null && PorNome.TryGetValue(categoria.Trim(), out var definicao)
                ? definicao : null;
    }
}
