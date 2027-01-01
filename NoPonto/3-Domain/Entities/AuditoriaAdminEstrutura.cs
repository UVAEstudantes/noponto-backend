namespace NoPonto.Domain.Entities;

// Auditoria append-only das escritas de estrutura pelo painel admin:
// mover pino de parada, criar versao de padrao e publicar/rollback.
// Nao ha identidade de usuario no painel, entao o ator e a via de
// acesso (sessao do painel ou chave de admin). Os ids sao referencias
// soltas, sem FK, para o registro sobreviver a qualquer exclusao.
public sealed class AuditoriaAdminEstrutura
{
    public Guid Id { get; set; }
    public DateTimeOffset CriadoEmUtc { get; set; }
    public string Ator { get; set; } = null!;
    public string Acao { get; set; } = null!;
    public string EntidadeTipo { get; set; } = null!;
    public Guid EntidadeId { get; set; }
    public Guid? LinhaId { get; set; }
    public Guid? PadraoOperacionalId { get; set; }
    public Guid? PadraoVersaoAnteriorId { get; set; }
    public Guid? PadraoVersaoNovaId { get; set; }
    public Guid? ParadaId { get; set; }
    public string? Antes { get; set; }
    public string? Depois { get; set; }
    public string? Justificativa { get; set; }
}

public static class AtoresAdminEstrutura
{
    public const string Sessao = "sessao";
    public const string Chave = "chave";
    // Acao automatica da propria API, sem pessoa na tela: expiracao
    // de ativacao em teste vencida sem confirmacao.
    public const string Sistema = "sistema";
}

public static class AcoesAuditoriaAdminEstrutura
{
    public const string ParadaLocalizacaoMovida = "PARADA_LOCALIZACAO_MOVIDA";
    public const string VersaoCriada = "VERSAO_CRIADA";
    public const string VersaoCriadaPublicada = "VERSAO_CRIADA_PUBLICADA";
    public const string VersaoReutilizadaPublicada = "VERSAO_REUTILIZADA_PUBLICADA";
    public const string VersaoPublicada = "VERSAO_PUBLICADA";
    public const string VersaoTesteAtivada = "VERSAO_TESTE_ATIVADA";
    public const string VersaoTesteConfirmada = "VERSAO_TESTE_CONFIRMADA";
    public const string VersaoTesteRecusada = "VERSAO_TESTE_RECUSADA";
    public const string VersaoTesteExpirada = "VERSAO_TESTE_EXPIRADA";
    public const string ProblemaTracadoAceito = "PROBLEMA_TRACADO_ACEITO";
    public const string ProblemaTracadoReaberto = "PROBLEMA_TRACADO_REABERTO";
    public const string ImportacaoLoteAplicada = "IMPORTACAO_LOTE_APLICADA";
    public const string ImportacaoGtfsEscopadaAplicada = "IMPORTACAO_GTFS_ESCOPADA_APLICADA";
    public const string PoiEditado = "POI_EDITADO";
    public const string PoiCriadoManual = "POI_CRIADO_MANUAL";
}
