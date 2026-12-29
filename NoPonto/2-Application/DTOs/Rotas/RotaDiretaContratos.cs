namespace NoPonto.Application.DTOs.Rotas;

// Contrato das rotas de onibus em sombra no painel admin
// (POST /admin/rotas/direta): direta e com uma baldeacao, misturadas
// e ordenadas pelo tempo total estimado. Tempos sao estimados:
// caminhada em linha reta com fator de correcao, espera assumida e
// viagem por velocidade tipica. Nada aqui e tempo real nem promessa
// de chegada. Os campos antigos da rota direta continuam valendo:
// numa baldeacao, linhaCodigo junta as duas linhas ("884 + 838"),
// embarque e o da primeira perna, desembarque o da segunda, tarifa e
// a soma das duas (null se alguma nao tiver tarifa) e paradas junta
// as bolinhas das duas pernas. O detalhe por perna fica em pernas e
// o da troca em troca (null na direta). Tempo total fecha com
// caminhada + espera + viagem + penalidade da troca.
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
    // Modais aceitos nas pernas: onibus, brt, vlt, metro, trem,
    // barca. Null aceita todos; lista vazia ou chave desconhecida
    // e erro. A selecao e diversa por assinatura modal, entao
    // combo como onibus+trem aparece mesmo perdendo no tempo.
    public string[]? ModaisPermitidos { get; set; }
    // tempo (padrao), caminhada, valor ou trocas. Valor usa a
    // tarifa total, com tarifa desconhecida por ultimo; trocas
    // poe direta primeiro e desempata pelo tempo.
    public string? Ordenacao { get; set; }
    // Quantas rotas devolver: padrao 10, teto 12.
    public int? Limite { get; set; }
}

public sealed record ParadaRotaResposta(
    Guid ParadaId, string Nome, double Latitude, double Longitude, int Ordem);

public sealed record EtapaRotaResposta(
    string Tipo, string Descricao, double TempoMinutos,
    double DistanciaMetros, double[][] Geometria);

// Uma perna de onibus da rota: na direta e a unica, na baldeacao
// sao duas, na ordem da viagem. Geometria e o traçado recortado
// entre embarque e desembarque da perna; paradas sao as bolinhas
// dela, inclusive as pontas, na ordem do sentido.
public sealed record PernaRotaResposta(
    string LinhaCodigo, string LinhaNome, string SentidoNome, string Modal,
    ParadaRotaResposta Embarque, ParadaRotaResposta Desembarque,
    double TempoViagemMinutos, double DistanciaViagemMetros, decimal? Tarifa,
    IReadOnlyList<ParadaRotaResposta> Paradas, double[][] Geometria);

// A troca entre as duas pernas. MesmaParada true quando desce e
// embarca no mesmo ponto; senao e caminhada curta entre paradas
// proximas, com distancia e tempo estimados. PenalidadeMinutos e o
// custo fixo assumido de trocar de onibus, alem da caminhada e da
// espera assumida da segunda perna.
public sealed record TrocaRotaResposta(
    ParadaRotaResposta ParadaDesembarque, ParadaRotaResposta ParadaEmbarque,
    bool MesmaParada, double DistanciaCaminhadaMetros,
    double TempoCaminhadaMinutos, double TempoEsperaMinutos,
    double PenalidadeMinutos);

public sealed record RotaDiretaResposta(
    string LinhaCodigo, string LinhaNome, string SentidoNome, string Modal,
    double TempoTotalMinutos, double TempoCaminhadaMinutos,
    double TempoEsperaMinutos, double TempoViagemMinutos,
    double DistanciaCaminhadaMetros, decimal? Tarifa,
    ParadaRotaResposta Embarque, ParadaRotaResposta Desembarque,
    IReadOnlyList<EtapaRotaResposta> Etapas, double[][] Geometria,
    // Paradas entre embarque e desembarque, inclusive, na ordem do
    // sentido: sao as bolinhas da rota no mapa.
    IReadOnlyList<ParadaRotaResposta> Paradas,
    // "direta" ou "baldeacao".
    string Tipo,
    IReadOnlyList<PernaRotaResposta> Pernas,
    TrocaRotaResposta? Troca);

public sealed record RotasDiretaResposta(
    IReadOnlyList<RotaDiretaResposta> Rotas, string? MotivoSemRota);

// Busca de lugares para origem/destino (GET /admin/rotas/lugares):
// POIs e paradas da base propria e ruas, enderecos e locais
// conhecidos do OpenStreetMap (Nominatim), ordenados pela
// relevancia para o termo (sigla conhecida expandida, endereco com
// numero buscado como endereco). Tipo diz o que e
// (poi/parada/rua/endereco/lugar), fonte de onde veio (base/osm) e
// detalhe traz categoria ou rua, bairro e cidade quando houver.
public sealed record LugarBuscaResposta(
    string Nome, string? Detalhe, string Tipo, string Fonte,
    double Latitude, double Longitude);

public sealed record LugaresBuscaResposta(
    IReadOnlyList<LugarBuscaResposta> Lugares, string? Aviso);
