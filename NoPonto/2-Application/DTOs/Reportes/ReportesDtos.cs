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
    string? VersaoSistema = null);

// Confirmacao de recebimento devolvida ao app.
public sealed record ReporteCriadoDto(string Id);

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
    string? InstalacaoId,
    string Estado,
    string? Resposta,
    DateTimeOffset? RespondidoEm,
    DateTimeOffset CriadoEm);

// Mudanca de estado pela administracao: novo, lido ou resolvido.
public sealed record AtualizarEstadoReporteRequest(string? Estado);

// Resposta da administracao, enviada por push a instalacao do reporte.
public sealed record ResponderReporteRequest(string? Mensagem);
