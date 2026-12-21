namespace NoPonto.Application.DTOs.Avisos;

// Resposta de GET /app/versao. Os tres primeiros campos sao o contrato
// original do app; UrlApk/TamanhoBytes/Sha256 alimentam o download do
// APK dentro do app e vem nulos quando a versao vem so da variavel de
// ambiente ou o CI nao informou os dados do arquivo.
public sealed record AppVersaoDto(
    string VersaoRecente,
    string VersaoMinimaSuportada,
    string UrlAtualizacao,
    string? UrlApk = null,
    long? TamanhoBytes = null,
    string? Sha256 = null);

// Anuncio de versao nova pelo CI de APK (POST /admin/app-versao).
// Versao e Url sao o contrato original do workflow; UrlApk,
// TamanhoBytes e Sha256 sao opcionais para o download dentro do app.
// Anunciar=false so registra a versao, sem push.
public sealed record AnunciarAppVersaoRequest(
    string? Versao,
    string? Url,
    string? UrlApk = null,
    long? TamanhoBytes = null,
    string? Sha256 = null,
    bool Anunciar = true);

// Resultado do anuncio: JaAnunciada=true quando a versao ja tinha push
// disparado e esta chamada nao disparou outro.
public sealed record AppVersaoAnunciadaDto(
    string Versao,
    string UrlAtualizacao,
    string? UrlApk,
    long? TamanhoBytes,
    string? Sha256,
    bool JaAnunciada,
    string PushStatus,
    int PushDestinatarios,
    int PushEnviados,
    int PushFalhas);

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
