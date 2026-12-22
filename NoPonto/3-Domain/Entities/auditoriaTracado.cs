using NetTopologySuite.Geometries;

namespace NoPonto.Domain.Entities;

// Auditoria de tracado fora da rua: a varredura roda offline contra a
// malha do OpenStreetMap e o resultado entra em lote pelo painel admin.
// Cada problema fica amarrado a PadraoVersao auditada; versao nova do
// padrao nao herda problema nem aceite, porque o tracado mudou.
public sealed class AuditoriaTracadoExecucao
{
    public Guid Id { get; set; }
    public DateTimeOffset GeradoEmUtc { get; set; }
    public DateTimeOffset ImportadoEmUtc { get; set; }
    public string Fonte { get; set; } = null!;
    public string Criterio { get; set; } = null!;
    // Hash do lote inteiro: reimportar o mesmo arquivo nao duplica
    // execucao nem problema.
    public string ConteudoHash { get; set; } = null!;
    public string Relatorio { get; set; } = "{}";
    public ICollection<AuditoriaTracadoProblema> Problemas { get; set; } = [];
}

public sealed class AuditoriaTracadoProblema
{
    public Guid Id { get; set; }
    public Guid ExecucaoId { get; set; }
    public Guid PadraoVersaoId { get; set; }
    // Unico por versao: identifica o mesmo trecho entre execucoes para
    // o aceite sobreviver a reimportacao do mesmo tracado.
    public string Hash { get; set; } = null!;
    // FORTE acima de 40 m da rua, MEDIO de 15 a 40 m, DETALHE ate 15 m.
    public string Gravidade { get; set; } = null!;
    // FORA_DA_RUA e a metrica principal (distancia ate a rua);
    // CORTE_PROVAVEL e SEM_CONEXAO_NA_MALHA vem da janela-atalho, que
    // compara o desenhado com o caminho pela malha e enxerga corte de
    // esquina colado em rua, invisivel para a distancia.
    public string Classe { get; set; } = ClassesProblemaTracado.ForaDaRua;
    // Ja estava na lista principal (distancia acima do detalhe) e a
    // janela-atalho so confirmou: escondido por padrao na exibicao
    // para nao duplicar o mesmo trecho em duas listas.
    public bool JaForaDoDetalhe { get; set; }
    // Metrica da janela-atalho, quando houver: razao caminho pela
    // malha / desenhado, excesso em metros e desvio do tracado em
    // relacao a rota pela malha. Sem rota ate o teto de busca, razao
    // e excesso sao limite inferior e SemRotaAteTeto marca isso.
    public double? RazaoCaminhoMalha { get; set; }
    public double? ExcessoMetros { get; set; }
    public double? DesvioDaRotaMetros { get; set; }
    public double? CaminhoRuaMetros { get; set; }
    public bool SemRotaAteTeto { get; set; }
    public double? FracaoTransicao { get; set; }
    public bool ProvavelTransicaoTerminal { get; set; }
    public bool ProvavelTunel { get; set; }
    // Agrupamento por local (grade de ~300 m sobre o centro): a rede
    // resume em poucos locais em vez de centenas de trechos, e o
    // painel mostra por local primeiro.
    public string LocalChave { get; set; } = null!;
    // Nivel numerico da gravidade para ordenar forte antes de medio
    // sem depender da ordem alfabetica do texto.
    public int NivelGravidade { get; set; }
    public string Status { get; set; } = StatusProblemaTracado.Aberto;
    public double DistanciaMaximaMetros { get; set; }
    public double DistanciaMediaMetros { get; set; }
    public double ExtensaoMetros { get; set; }
    public double InicioMetros { get; set; }
    public double FimMetros { get; set; }
    public double Score { get; set; }
    public Point Centro { get; set; } = null!;
    public Point PiorPonto { get; set; } = null!;
    // Trecho do tracado fora da rua e rua sugerida pela varredura,
    // quando o lote traz a geometria; nulos no lote so com metricas.
    public LineString? GeometriaTrecho { get; set; }
    public LineString? GeometriaRuaSugerida { get; set; }
    public string? RuaMaisProxima { get; set; }
    public string? TipoRuaMaisProxima { get; set; }
    public bool ProvavelViaInterna { get; set; }
    public double FracaoViaInterna { get; set; }
    public Guid? ParadaAnteriorId { get; set; }
    public string? ParadaAnteriorNome { get; set; }
    public int? ParadaAnteriorOrdem { get; set; }
    public Guid? ParadaSeguinteId { get; set; }
    public string? ParadaSeguinteNome { get; set; }
    public int? ParadaSeguinteOrdem { get; set; }
    public DateTimeOffset CriadoEmUtc { get; set; }
    public DateTimeOffset AtualizadoEmUtc { get; set; }
    public DateTimeOffset? AceitoEmUtc { get; set; }
    public string? AceitoPor { get; set; }
    public string? JustificativaAceite { get; set; }
    public AuditoriaTracadoExecucao Execucao { get; set; } = null!;
    public PadraoVersao PadraoVersao { get; set; } = null!;
}

public static class GravidadesProblemaTracado
{
    public const string Forte = "FORTE";
    public const string Medio = "MEDIO";
    public const string Detalhe = "DETALHE";

    public static int Nivel(string gravidade) => gravidade switch
    {
        Forte => 3,
        Medio => 2,
        Detalhe => 1,
        _ => 0
    };

    // Aceita a grafia do lote offline (forte/medio/detalhe) e a do banco.
    public static string? Normalizar(string? valor) => valor?.Trim().ToUpperInvariant() switch
    {
        Forte => Forte,
        Medio or "MÉDIO" => Medio,
        Detalhe => Detalhe,
        _ => null
    };
}

public static class ClassesProblemaTracado
{
    public const string ForaDaRua = "FORA_DA_RUA";
    public const string CorteProvavel = "CORTE_PROVAVEL";
    public const string SemConexaoNaMalha = "SEM_CONEXAO_NA_MALHA";

    // Aceita a grafia do lote offline (corte-provavel,
    // sem-conexao-na-malha, ja-fora-do-detalhe) e a do banco.
    // Ja-fora nao e classe propria: e FORA_DA_RUA com a marca de
    // duplicidade, para a exibicao esconder por padrao.
    public static (string Classe, bool JaForaDoDetalhe)? Normalizar(string? valor) =>
        valor?.Trim().ToUpperInvariant().Replace('-', '_') switch
        {
            null or "" or ForaDaRua => (ForaDaRua, false),
            CorteProvavel => (CorteProvavel, false),
            SemConexaoNaMalha => (SemConexaoNaMalha, false),
            "JA_FORA_DO_DETALHE" => (ForaDaRua, true),
            _ => null
        };

    // Grade de ~300 m: mesmo local cai na mesma chave mesmo com o
    // centro variando poucos metros entre linhas e sentidos.
    public static string LocalChaveDe(double latitude, double longitude)
    {
        var lat = (long)Math.Floor(latitude / 0.0027);
        var lon = (long)Math.Floor(longitude / 0.0029);
        return $"{lat}:{lon}";
    }
}

public static class StatusProblemaTracado
{
    public const string Aberto = "ABERTO";
    public const string Aceito = "ACEITO";

    public static string? Normalizar(string? valor) => valor?.Trim().ToUpperInvariant() switch
    {
        Aberto => Aberto,
        Aceito => Aceito,
        _ => null
    };
}

// Semaforos da malha OSM contados por trecho entre paradas da versao.
// Pista para o ETA e para o mapa do painel, nao verdade: onde o
// agregado de trechos tem dado observado, ele manda.
public sealed class SemaforoTrecho
{
    public Guid PadraoVersaoId { get; set; }
    public Guid OcorrenciaOrigemId { get; set; }
    public Guid OcorrenciaDestinoId { get; set; }
    public int Quantidade { get; set; }
    public string Fonte { get; set; } = null!;
    public DateTimeOffset AtualizadoEmUtc { get; set; }
    public PadraoVersao PadraoVersao { get; set; } = null!;
    public OcorrenciaParadaPadrao OcorrenciaOrigem { get; set; } = null!;
    public OcorrenciaParadaPadrao OcorrenciaDestino { get; set; } = null!;
}

// Lote de importacao em staging: o payload fica guardado com o
// relatorio da validacao ate aplicar em transacao ou descartar.
// Idempotencia pelo hash do conteudo por tipo de lote.
public sealed class ImportacaoLoteAdmin
{
    public Guid Id { get; set; }
    public string Tipo { get; set; } = null!;
    public string Status { get; set; } = StatusImportacaoLoteAdmin.Pendente;
    public string ConteudoHash { get; set; } = null!;
    public string Payload { get; set; } = null!;
    public string Relatorio { get; set; } = "{}";
    public string CriadoPor { get; set; } = null!;
    public DateTimeOffset CriadoEmUtc { get; set; }
    public DateTimeOffset? AplicadoEmUtc { get; set; }
    public string? AplicadoPor { get; set; }
}

public static class TiposImportacaoLoteAdmin
{
    public const string AuditoriaTracado = "AUDITORIA_TRACADO";
    public const string Semaforos = "SEMAFOROS";
    public const string Pois = "POIS";

    public static string? Normalizar(string? valor) => valor?.Trim().ToUpperInvariant() switch
    {
        AuditoriaTracado => AuditoriaTracado,
        Semaforos => Semaforos,
        Pois => Pois,
        _ => null
    };
}

public static class StatusImportacaoLoteAdmin
{
    public const string Pendente = "PENDENTE";
    public const string Aplicado = "APLICADO";
    public const string Descartado = "DESCARTADO";
}
