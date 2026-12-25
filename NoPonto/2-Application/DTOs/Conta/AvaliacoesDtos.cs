namespace NoPonto.Application.DTOs.Conta;

// Avaliacao de linha ou de parada/estacao. TipoAlvo e "linha" ou
// "parada" e AlvoId e o id estavel que o app ja usa para esse alvo
// (linhaId do cadastro, id da parada observada), nunca so o codigo
// exibido. Modal e contexto opcional (onibus, brt, vlt, trem, metro,
// barca). Nota de 1 a 5, ate 3 etiquetas da lista fechada do alvo e
// comentario opcional de texto puro com ate 280 caracteres.
public sealed record SalvarAvaliacaoRequest(
    string? TipoAlvo, string? AlvoId, string? Modal, int Nota,
    IReadOnlyList<string>? Etiquetas, string? Comentario);

// Avaliacao da propria conta, para preencher a tela de edicao. Oculta
// avisa que a administracao escondeu a avaliacao do publico.
public sealed record MinhaAvaliacaoDto(
    string TipoAlvo, string AlvoId, string? Modal, int Nota,
    IReadOnlyList<string> Etiquetas, string? Comentario, bool Oculta,
    DateTimeOffset CriadoEm, DateTimeOffset AtualizadoEm);

// Comentario como o publico ve: nome de exibicao, nota, etiquetas,
// texto e mes/ano. Nunca login, nunca id da conta, nunca data exata.
public sealed record ComentarioAvaliacaoDto(
    string NomeExibicao, int Nota, IReadOnlyList<string> Etiquetas,
    string Comentario, string MesAno);

public sealed record EtiquetaResumoDto(string Codigo, int Total);

// Resumo publico do alvo com os comentarios recentes paginados. Com
// menos de 5 avaliacoes visiveis, Media, Distribuicao e Etiquetas
// vem nulos; os comentarios individuais continuam aparecendo, porque
// o nome de exibicao e publico por escolha de quem avaliou.
public sealed record ResumoAvaliacoesDto(
    string TipoAlvo, string AlvoId, int TotalAvaliacoes,
    double? Media, IReadOnlyDictionary<string, int>? Distribuicao,
    IReadOnlyList<EtiquetaResumoDto>? Etiquetas,
    IReadOnlyList<ComentarioAvaliacaoDto> Comentarios,
    int Pagina, int Tamanho, int TotalComentarios);

// Avaliacao como a administracao ve para moderar: nome de exibicao e
// id curto da conta, sem login.
public sealed record AvaliacaoAdminDto(
    Guid Id, string TipoAlvo, string AlvoId, string? Modal, int Nota,
    IReadOnlyList<string> Etiquetas, string? Comentario, bool Oculta,
    DateTimeOffset CriadoEm, DateTimeOffset AtualizadoEm,
    string? NomeExibicao, string ContaIdCurto, bool AvaliacoesBloqueadas);

public sealed record BloqueioAvaliacoesDto(
    string ContaIdCurto, string? NomeExibicao, bool AvaliacoesBloqueadas);
