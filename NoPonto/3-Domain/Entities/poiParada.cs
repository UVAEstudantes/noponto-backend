// NoPonto.Domain.Entities/PoiParada.cs
namespace NoPonto.Domain.Entities;

public class PoiParada : BaseEntity
{
    public Guid PoiId { get; set; }
    public Guid ParadaId { get; set; }
    // Distancia em linha reta POI -> parada, rotulada como aproximada
    // na leitura. A distancia a pe pela malha entra depois, em lote
    // offline; nula enquanto nao foi calculada.
    public double DistanciaMetros { get; set; }
    public double? DistanciaAPeMetros { get; set; }

    public Poi Poi { get; set; } = null!;
    public Parada Parada { get; set; } = null!;
}
