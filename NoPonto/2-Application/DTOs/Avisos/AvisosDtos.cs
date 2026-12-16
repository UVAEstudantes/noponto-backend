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

// Criacao de aviso pela administracao; EnviarPush dispara push aos aparelhos registrados.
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
    bool PushSolicitado,
    bool PushEnviado = false,
    int PushDestinatarios = 0,
    string? PushStatus = null);

// Resultado do anuncio de atualizacao ou do disparo de push de um aviso.
public sealed record AnuncioAtualizacaoDto(
    string VersaoRecente,
    string UrlAtualizacao,
    string PushStatus,
    int PushDestinatarios,
    int PushEnviados,
    int PushFalhas);

// Registro do aparelho para push de avisos, independente do Radar.
public sealed record RegistrarDispositivoRequest(
    string? Token,
    string? Plataforma,
    string? VersaoApp,
    // UUID de instalacao gerado pelo app; vincula token e instalacao.
    string? InstalacaoId = null);
