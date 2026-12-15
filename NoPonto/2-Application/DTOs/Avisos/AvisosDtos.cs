namespace NoPonto.Application.DTOs.Avisos;

// Resposta de GET /app/versao.
public sealed record AppVersaoDto(
    string VersaoRecente,
    string VersaoMinimaSuportada,
    string UrlAtualizacao);

// Um aviso ativo retornado por GET /avisos.
public sealed record AvisoDto(
    string Id,
    string Tipo,
    string Titulo,
    string Mensagem,
    string? Url,
    string Nivel,
    DateTimeOffset? Inicio,
    DateTimeOffset? Fim);

// Criacao de aviso pela administracao. EnviarPush registra a intencao;
// o disparo real entra na fatia 2b.
public sealed record CriarAvisoRequest(
    string? Tipo,
    string? Titulo,
    string? Mensagem,
    string? Url,
    string? Nivel,
    DateTimeOffset? Inicio,
    DateTimeOffset? Fim,
    bool EnviarPush = false);

// Aviso como a administracao o ve, incluindo os fora da janela.
public sealed record AvisoAdminDto(
    string Id,
    string Tipo,
    string Titulo,
    string Mensagem,
    string? Url,
    string Nivel,
    DateTimeOffset? Inicio,
    DateTimeOffset? Fim,
    DateTimeOffset CriadoEm,
    bool PushSolicitado);
