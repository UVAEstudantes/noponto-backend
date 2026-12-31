namespace NoPonto.Application.DTOs.Rotas;

// Contrato das rotas multimodais em sombra no painel admin
// (POST /admin/rotas/direta): direta, com uma ou com duas
// baldeacoes, misturadas e ordenadas pelo criterio pedido. Tempos
// sao estimados: caminhada pelas ruas via OSRM foot local quando ele responde
// (trecho rotulado "pelas ruas, caminho real") e em linha reta
// com fator de correcao quando nao responde (rotulado "linha
// reta, sem caminho real"),
// espera assumida e viagem por velocidade tipica. Nada aqui e
// tempo real nem promessa de chegada. Os campos antigos continuam
// valendo: numa baldeacao, linhaCodigo junta as linhas das pernas
// ("10 + 22 + 1"), embarque e o da primeira perna, desembarque o
// da ultima, tarifa e a soma das pernas (null se alguma nao tiver
// tarifa) e paradas junta as bolinhas de todas as pernas. O
// detalhe por perna fica em pernas (1 a 3 na busca comum, ate 6
// na cadeia de linhas forcadas completa), o de cada troca em
// trocas. Troca de BRT para BRT dentro da mesma estacao
// (plataformas distintas da mesma estacao, ex.: A16/A18) sai
// como mesmaParada, com caminhada e penalidade zero e tarifa
// zero na segunda perna de BRT; o total soma so a primeira. Cada perna e alternativa traz tambem
// geometriaAntesEmbarque: o trecho do padrao imediatamente antes
// do embarque (ate 12 km, terminando no embarque), para a tela
// desenhar suave e mostrar o veiculo chegando; vazio quando o
// embarque e o inicio do padrao. Junto vai paradasAntesEmbarque:
// as paradas desse trecho anterior (sem a do embarque, no maximo
// 40, dentro dos mesmos 12 km), para as bolinhas de onde o
// veiculo vem. Nada disso entra em tempo, tarifa, paradas da
// viagem nem nas etapas. Opcoes equivalentes (mesma estrutura,
// mesmos embarque e desembarque em cada perna, mesmo modal e
// mesma tarifa por perna, mudando so a linha de alguma perna)
// nao ocupam vagas
// separadas na lista: entra uma representante e as outras linhas
// vao em pernas[].alternativas, com paradas, geometria, tempo de
// viagem, espera e tarifa proprios para a tela trocar a linha da
// perna sem recalcular a rota. linhaCodigo continua sendo o
// codigo guardado (ex.: "TREM-SANTA-CRUZ", "METRO-1", "884") e
// linhaNomeExibicao e o nome para mostrar (ex.: "Trem Santa
// Cruz", "Metrô Linha 1", "Ônibus 884"), na rota e em cada
// perna/alternativa; quem ja consome linhaCodigo nao muda.
// trocas (0 a 2, na ordem) e troca continua sendo a primeira
// troca ou null, para quem ja consome o formato antigo. Tempo
// total fecha com caminhada + espera + viagem + penalidades.
// POST /admin/rotas/direta/progressivo devolve o mesmo resultado
// em NDJSON: primeiro um evento parcial (direta e uma baldeacao,
// completa=false) e depois o final com ate duas baldeacoes, para
// a tela mostrar o que ja tem sem esperar a busca maior.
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
    // combo como brt+brt+metro aparece mesmo perdendo no tempo.
    public string[]? ModaisPermitidos { get; set; }
    // tempo (padrao), caminhada, valor ou trocas. Valor usa a
    // tarifa total, com tarifa desconhecida por ultimo; trocas
    // poe direta primeiro e desempata pelo tempo.
    public string? Ordenacao { get; set; }
    // Quantas rotas devolver: padrao 10, teto 12.
    public int? Limite { get; set; }
    // Teto de trocas da busca comum: 0 (so direta), 1 ou 2
    // (padrao). Acima de 2, ate 5, so quando linhasForcadas
    // cobre todas as pernas (quantidade de forcadas igual a
    // maximoBaldeacoes + 1, de 4 a 6 linhas): ai a busca e a
    // cadeia dirigida das linhas pedidas, sem combinatoria
    // aberta. Sem forcadas completas, pedir mais de 2 e erro.
    public int? MaximoBaldeacoes { get; set; }
    // Linhas que a pessoa prefere, ex.: ["brt:10", "brt:12"].
    // Prefixo de modal e opcional ("884" casa qualquer modal);
    // sem prefixo o codigo precisa ser igual, com prefixo ele
    // tambem casa codigo guardado como "Linha 1" para "metro:1".
    // Rota com perna preferida ganha bonus na ordenacao e na
    // selecao (o tempo exibido nao muda) e devolve as atendidas
    // em linhasPreferidasAtendidas. No maximo 6.
    public string[]? LinhasPreferidas { get; set; }
    // Linhas que a rota precisa usar, na ordem, ex.:
    // ["brt:22", "metro:1"] exige uma perna BRT 22 antes de uma
    // perna de metro linha 1 (pode haver perna antes, entre ou
    // depois, dentro do teto de baldeacoes). Sem rota que
    // cumpra, rotas vem vazia e o motivo diz isso, em vez de
    // ignorar o pedido. No maximo 6, e nao pode pedir mais
    // linhas do que maximoBaldeacoes + 1 pernas. Com 4 a 6
    // linhas cobrindo todas as pernas (maximoBaldeacoes igual a
    // quantidade - 1), a rota e exatamente essa cadeia, na
    // ordem, com troca a pe de ate 500 m entre pernas vizinhas;
    // linha repetida na cadeia e aceita como pedida.
    public string[]? LinhasForcadas { get; set; }
}

public sealed record ParadaRotaResposta(
    Guid ParadaId, string Nome, double Latitude, double Longitude, int Ordem);

public sealed record EtapaRotaResposta(
    string Tipo, string Descricao, double TempoMinutos,
    double DistanciaMetros, double[][] Geometria);

// Uma perna da rota: na direta e a unica, com duas baldeacoes sao
// tres, na ordem da viagem. Geometria e o traçado recortado entre
// embarque e desembarque da perna; paradas sao as bolinhas dela,
// inclusive as pontas, na ordem do sentido.
// Outra linha que faz a mesma perna da representante: mesmo
// modal, mesmo embarque, mesmo desembarque e mesma tarifa da
// perna principal, com sentido, paradas, geometria, tempo de
// viagem e espera proprios. Trocar a linha da perna na tela e
// trocar estes campos e ajustar o tempo total pela diferenca de
// tempoViagemMinutos + tempoEsperaMinutos; tarifa e caminhada
// nao mudam. No maximo 6 por perna, as melhores pelo criterio
// da busca, e teto total por resposta para o payload nao explodir.
public sealed record AlternativaPernaRotaResposta(
    string LinhaCodigo, string LinhaNome, string LinhaNomeExibicao,
    string SentidoNome, string Modal,
    ParadaRotaResposta Embarque, ParadaRotaResposta Desembarque,
    double TempoViagemMinutos, double TempoEsperaMinutos,
    double DistanciaViagemMetros, decimal? Tarifa,
    IReadOnlyList<ParadaRotaResposta> Paradas, double[][] Geometria)
{
    // Trecho do padrao antes do embarque, igual ao da perna
    // principal (ver PernaRotaResposta): trocar a linha na tela
    // nao pode perder o trecho de onde o veiculo vem.
    public double[][] GeometriaAntesEmbarque { get; init; } = [];
    // Paradas desse trecho anterior, igual as da perna principal.
    public IReadOnlyList<ParadaRotaResposta> ParadasAntesEmbarque
        { get; init; } = [];
}

public sealed record PernaRotaResposta(
    string LinhaCodigo, string LinhaNome, string SentidoNome, string Modal,
    ParadaRotaResposta Embarque, ParadaRotaResposta Desembarque,
    double TempoViagemMinutos, double DistanciaViagemMetros, decimal? Tarifa,
    IReadOnlyList<ParadaRotaResposta> Paradas, double[][] Geometria)
{
    // Nome para mostrar na tela, com o modal por extenso quando o
    // codigo guardado e interno (TREM-SANTA-CRUZ vira "Trem Santa
    // Cruz", METRO-1 vira "Metrô Linha 1"). linhaCodigo nao muda.
    public string LinhaNomeExibicao { get; init; } = "";
    // Espera assumida desta perna (estimativa por modal, mesma
    // conta do tempoEsperaMinutos da rota somado por perna).
    public double TempoEsperaMinutos { get; init; }
    // Linhas equivalentes desta perna (ver
    // AlternativaPernaRotaResposta); vazio quando so esta linha
    // faz a perna entre as opcoes encontradas.
    public IReadOnlyList<AlternativaPernaRotaResposta> Alternativas
        { get; init; } = [];
    // Trecho do padrao imediatamente antes do embarque, em
    // [latitude, longitude], terminando no embarque: e de onde o
    // veiculo vem, para a tela desenhar suave e mostrar ele
    // chegando. Teto de 12 km antes do embarque (linha inteira
    // explodiria o payload com varias rotas e alternativas) e
    // simplificacao um pouco mais forte que a da geometria da
    // viagem, porque e so referencia. Vazio quando o embarque e
    // o inicio do padrao ou nao ha geometria confiavel. Nao entra
    // em tempo, tarifa, paradas nem nas etapas da rota.
    public double[][] GeometriaAntesEmbarque { get; init; } = [];
    // Paradas do trecho antes do embarque, na ordem do sentido e
    // sem a parada do embarque (ela ja e a bolinha do embarque):
    // as ultimas 40 dentro dos 12 km anteriores, para a tela
    // mostrar as bolinhas de onde o veiculo vem. Vazio quando o
    // embarque e o inicio do padrao. Nao entra em tempo, tarifa,
    // paradas da viagem nem nas etapas.
    public IReadOnlyList<ParadaRotaResposta> ParadasAntesEmbarque
        { get; init; } = [];
}

// Uma troca entre pernas vizinhas. MesmaParada true quando desce e
// embarca no mesmo ponto ou na mesma estacao de BRT (plataformas
// distintas); senao e caminhada curta entre paradas proximas, com
// distancia e tempo estimados. PenalidadeMinutos e o custo fixo
// assumido de trocar, alem da caminhada e da espera assumida da
// perna seguinte; na mesma estacao de BRT ela e zero, junto com
// a caminhada.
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
    // "direta" ou "baldeacao" (uma ou duas trocas).
    string Tipo,
    IReadOnlyList<PernaRotaResposta> Pernas,
    // Primeira troca ou null: formato antigo, mantido.
    TrocaRotaResposta? Troca)
{
    // Todas as trocas, na ordem: 0 na direta, 1 ou 2 na busca
    // comum e ate 5 na cadeia de linhas forcadas completa.
    public IReadOnlyList<TrocaRotaResposta> Trocas { get; init; } = [];
    public int NumeroBaldeacoes { get; init; }
    // Das linhasPreferidas pedidas, as que esta rota usa, no
    // formato em que foram pedidas.
    public IReadOnlyList<string> LinhasPreferidasAtendidas { get; init; } = [];
    // linhaNomeExibicao das pernas juntas com " + ", para o titulo
    // da opcao sem mostrar codigo interno de trem/metro.
    public string LinhaNomeExibicao { get; init; } = "";
}

public sealed record RotasDiretaResposta(
    IReadOnlyList<RotaDiretaResposta> Rotas, string? MotivoSemRota)
{
    // false so no evento parcial do endpoint progressivo: ainda
    // falta a busca com duas baldeacoes e a lista pode mudar.
    public bool Completa { get; init; } = true;
    // "direta_e_uma_baldeacao" no parcial, "final" no resultado
    // fechado (inclusive quando o teto pedido e menor que 2).
    public string EtapaCalculo { get; init; } = "final";
    public int MaximoBaldeacoesConsiderado { get; init; } = 2;
}

// Uma linha do NDJSON do endpoint progressivo. Rotas e
// motivoSemRota tem o mesmo formato da resposta comum, entao a
// tela reaproveita o mesmo adaptador para parcial e final e so
// troca a lista quando o evento seguinte chega.
public sealed record RotasProgressoResposta(
    string Tipo, string Etapa, bool Completa,
    int MaximoBaldeacoesConsiderado,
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
