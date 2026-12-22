namespace NoPonto.Application.DTOs.PoisPublicos;

// Contratos de POI: leitura publica por versao do padrao (atras da
// flag Pois:Enabled) e curadoria no painel admin. Fica fora de
// DTOs/Pois e DTOs/Admin, excluidos da compilacao no csproj.

// POI ligado a ocorrencia da parada na versao pedida, ordenado pela
// ordem do itinerario. A distancia e em linha reta e vai rotulada
// como aproximada; a distancia a pe, quando calculada em lote, vem
// ao lado sem esconder a aproximada.
public sealed record PoiPorPadraoVersaoResposta(
    Guid PoiId, string Nome, string Categoria, int Prioridade, bool Destaque,
    double Latitude, double Longitude,
    Guid OcorrenciaId, int OrdemParada, Guid ParadaId, string NomeParada,
    double DistanciaAproximadaMetros, double? DistanciaAPeMetros,
    string DistanciaTipo, string StatusCuradoria);

public sealed record PoisPorPadraoVersaoResposta(
    Guid PadraoVersaoId, int Total, bool Truncado,
    IReadOnlyList<PoiPorPadraoVersaoResposta> Itens);

public sealed record PoiAdminResposta(
    Guid PoiId, string Nome, string Categoria, int Prioridade, bool Destaque,
    double Latitude, double Longitude, string Origem,
    string? OsmTipo, long? OsmId, string? OsmNome, string? OsmCategoria,
    string StatusCuradoria, bool EditadoManualmente,
    DateTimeOffset? UltimaVezVistoOsmEmUtc, int QtdParadasLigadas,
    DateTime CreatedAt, DateTime? UpdatedAt);

public sealed class EditarPoiAdminRequest
{
    public string? Nome { get; set; }
    public string? Categoria { get; set; }
    public int? Prioridade { get; set; }
    public bool? Destaque { get; set; }
    public string? StatusCuradoria { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
}

public sealed class NovoPoiManualAdminRequest
{
    public string? Nome { get; set; }
    public string? Categoria { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public bool Destaque { get; set; }
}

public sealed record CategoriaPoiAdminResposta(
    string Categoria, int Prioridade, double RaioMetros, int QtdPois);
