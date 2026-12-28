namespace NoPonto.Application.DTOs.Rotas;

// Contrato da rota direta de onibus em sombra no painel admin
// (POST /admin/rotas/direta). Tempos sao estimados: caminhada em linha
// reta com fator de correcao, espera assumida e viagem por velocidade
// tipica. Nada aqui e tempo real nem promessa de chegada.
public sealed class LugarRotaRequest
{
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Nome { get; set; }
}

public sealed class RotaDiretaRequest
{
    public LugarRotaRequest? Origem { get; set; }
    public LugarRotaRequest? Destino { get; set; }
    public double? RaioCaminhadaMetros { get; set; }
}

public sealed record ParadaRotaResposta(
    Guid ParadaId, string Nome, double Latitude, double Longitude, int Ordem);

public sealed record EtapaRotaResposta(
    string Tipo, string Descricao, double TempoMinutos,
    double DistanciaMetros, double[][] Geometria);

public sealed record RotaDiretaResposta(
    string LinhaCodigo, string LinhaNome, string SentidoNome, string Modal,
    double TempoTotalMinutos, double TempoCaminhadaMinutos,
    double TempoEsperaMinutos, double TempoViagemMinutos,
    double DistanciaCaminhadaMetros, decimal? Tarifa,
    ParadaRotaResposta Embarque, ParadaRotaResposta Desembarque,
    IReadOnlyList<EtapaRotaResposta> Etapas, double[][] Geometria,
    // Paradas entre embarque e desembarque, inclusive, na ordem do
    // sentido: sao as bolinhas da rota no mapa.
    IReadOnlyList<ParadaRotaResposta> Paradas);

public sealed record RotasDiretaResposta(
    IReadOnlyList<RotaDiretaResposta> Rotas, string? MotivoSemRota);

// Busca de lugares para origem/destino (GET /admin/rotas/lugares):
// POIs e paradas da base propria primeiro, ruas e locais conhecidos
// do OpenStreetMap (Nominatim) completando. Tipo diz o que e
// (poi/parada/rua/lugar) e fonte de onde veio (base/osm).
public sealed record LugarBuscaResposta(
    string Nome, string? Detalhe, string Tipo, string Fonte,
    double Latitude, double Longitude);

public sealed record LugaresBuscaResposta(
    IReadOnlyList<LugarBuscaResposta> Lugares, string? Aviso);
