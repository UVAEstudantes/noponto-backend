using System.Text.Json;

namespace NoPonto.Application.DTOs.EstruturaAdmin;

// Contratos da auditoria de tracado fora da rua e da importacao em
// lote do painel admin. Tudo sob /admin; nenhum contrato publico muda.

public sealed record ResumoAuditoriaTracadoAdminResposta(
    int TotalProblemas, int Abertos, int Aceitos,
    int FortesAbertos, int MediosAbertos, int DetalhesAbertos,
    int LinhasAfetadas, int ProvavelViaInternaAbertos,
    int LocaisAfetados, int ForaDaRuaAbertos, int CorteProvavelAbertos,
    int SemConexaoAbertos, int JaForaDoDetalheAbertos,
    double ExtensaoAbertaMetros,
    Guid? UltimaExecucaoId, DateTimeOffset? UltimaExecucaoGeradoEmUtc,
    DateTimeOffset? UltimaExecucaoImportadoEmUtc, string? UltimaExecucaoFonte);

public sealed record ParadaVizinhaAuditoriaAdminResposta(
    Guid? ParadaId, string? Nome, int? Ordem);

public sealed record ProblemaTracadoAdminResposta(
    Guid ProblemaId, Guid ExecucaoId, Guid PadraoVersaoId,
    Guid PadraoOperacionalId, Guid SentidoId, string Sentido,
    Guid LinhaId, string CodigoLinha, string NomeLinha, string Modal,
    bool VersaoEhAtual, string Gravidade, string Classe, bool JaForaDoDetalhe,
    double? RazaoCaminhoMalha, double? ExcessoMetros, double? DesvioDaRotaMetros,
    double? CaminhoRuaMetros, bool SemRotaAteTeto, double? FracaoTransicao,
    bool ProvavelTransicaoTerminal, bool ProvavelTunel, string LocalChave,
    string Status,
    double DistanciaMaximaMetros, double DistanciaMediaMetros,
    double ExtensaoMetros, double InicioMetros, double FimMetros,
    double Score, double CentroLatitude, double CentroLongitude,
    double PiorLatitude, double PiorLongitude,
    string? RuaMaisProxima, string? TipoRuaMaisProxima,
    bool ProvavelViaInterna, double FracaoViaInterna,
    ParadaVizinhaAuditoriaAdminResposta ParadaAnterior,
    ParadaVizinhaAuditoriaAdminResposta ParadaSeguinte,
    DateTimeOffset CriadoEmUtc, DateTimeOffset AtualizadoEmUtc,
    DateTimeOffset? AceitoEmUtc, string? AceitoPor, string? JustificativaAceite)
{
    // Geometria so no detalhe: a lista fica leve para paginar.
    public GeometriaGeoJsonAdmin? GeometriaTrecho { get; init; }
    public GeometriaGeoJsonAdmin? GeometriaRuaSugerida { get; init; }
}

// Local agrupado (grade de ~300 m): a rede resume em poucos locais
// em vez de centenas de trechos, e o painel mostra por local
// primeiro, abrindo os problemas do local depois.
public sealed record LocalAuditoriaTracadoAdminResposta(
    string LocalChave, double CentroLatitude, double CentroLongitude,
    int TotalProblemas, int Abertos, int Aceitos,
    int ForaDaRua, int CorteProvavel, int SemConexaoNaMalha,
    int JaForaDoDetalhe, int LinhasAfetadas,
    double? RazaoMaxima, double? ExcessoMaximoMetros,
    double DistanciaMaximaMetros, bool ProvavelTransicaoTerminal,
    bool ProvavelTunel, IReadOnlyList<string> CodigosLinhas);

public sealed class DecisaoProblemaTracadoAdminRequest
{
    public string? Justificativa { get; set; }
}

// Lote em staging: criar valida e guarda o payload com o relatorio;
// aplicar grava em transacao; descartar fecha sem gravar nada.
public sealed class NovoLoteImportacaoAdminRequest
{
    public string? Tipo { get; set; }
    public JsonElement Payload { get; set; }
}

public sealed record LoteImportacaoAdminResposta(
    Guid LoteId, string Tipo, string Status, string ConteudoHash,
    JsonElement Relatorio, string CriadoPor, DateTimeOffset CriadoEmUtc,
    DateTimeOffset? AplicadoEmUtc, string? AplicadoPor, bool JaExistia);
