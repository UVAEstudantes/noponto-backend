namespace NoPonto.Application.DTOs.Reportes;

// Envio de reporte pelo app; contexto e automatico (tela/linha/parada).
// Tipo ausente assume "problema". Sem campo de contato: dado sensivel
// que o projeto decidiu nao coletar.
public sealed record CriarReporteRequest(
    string? Tipo,
    string? Titulo,
    string? Texto,
    string? VersaoApp,
    string? Plataforma,
    string? Contexto,
    // UUID de instalacao gerado pelo app, para resposta por push.
    string? InstalacaoId = null,
    string? ModeloAparelho = null,
    string? VersaoSistema = null,
    int? BateriaPercentual = null,
    bool? BateriaCarregando = null,
    bool? ModoEconomiaBateria = null,
    string? TipoRede = null,
    string? UltimaFuncionalidade = null,
    string? FluxoLogs = null,
    string? PermissaoNotificacao = null,
    string? Tema = null,
    double? EscalaFonte = null,
    string? TamanhoTela = null,
    // UUID gerado pelo app uma vez por reporte guardado na fila e repetido
    // igual em cada nova tentativa: retry nao duplica reporte nem disparo
    // no Discord. Ausente (app antigo) cai no dedupe por conteudo.
    string? ChaveIdempotencia = null);

// Confirmacao de recebimento devolvida ao app. Duplicado=true quando a
// tentativa repetiu um reporte ja recebido (mesma chave de idempotencia
// ou mesmo conteudo da mesma instalacao na janela de dedupe): e sucesso,
// o app remove o item da fila; nao houve novo disparo de notificacao.
public sealed record ReporteCriadoDto(string Id, bool Duplicado = false);

// Reporte como a administracao o ve.
public sealed record ReporteAdminDto(
    string Id,
    string Tipo,
    string Titulo,
    string Texto,
    string? VersaoApp,
    string? Plataforma,
    string? Contexto,
    string? ModeloAparelho,
    string? VersaoSistema,
    int? BateriaPercentual,
    bool? BateriaCarregando,
    bool? ModoEconomiaBateria,
    string? TipoRede,
    string? UltimaFuncionalidade,
    string? FluxoLogs,
    string? PermissaoNotificacao,
    string? Tema,
    double? EscalaFonte,
    string? TamanhoTela,
    string? InstalacaoId,
    string Estado,
    string? Resposta,
    DateTimeOffset? RespondidoEm,
    DateTimeOffset CriadoEm);

// Mudanca de estado pela administracao: novo, lido ou resolvido.
public sealed record AtualizarEstadoReporteRequest(string? Estado);

// Resposta da administracao, enviada por push a instalacao do reporte.
public sealed record ResponderReporteRequest(string? Mensagem);
