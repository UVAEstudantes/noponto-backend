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
