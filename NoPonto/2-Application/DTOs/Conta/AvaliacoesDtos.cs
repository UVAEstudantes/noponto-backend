namespace NoPonto.Application.DTOs.Conta;

// Avaliacao de linha ou de parada/estacao. TipoAlvo e "linha" ou
// "parada" e AlvoId e o id estavel que o app ja usa para esse alvo
// (linhaId do cadastro, id da parada observada), nunca so o codigo
// exibido. Modal e contexto opcional (onibus, brt, vlt, trem, metro,
// barca). Nota de 1 a 5, ate 3 etiquetas no total entre as da lista
// fechada do alvo e personalizadas de ate 2 palavras e 24 caracteres
// de texto puro, e comentario opcional de texto puro com ate 280
// caracteres.
public sealed record SalvarAvaliacaoRequest(
    string? TipoAlvo, string? AlvoId, string? Modal, int Nota,
    IReadOnlyList<string>? Etiquetas, string? Comentario);

// Avaliacao da propria conta, para preencher a tela de edicao. Oculta
// avisa que a administracao escondeu a avaliacao do publico.
public sealed record MinhaAvaliacaoDto(
    string TipoAlvo, string AlvoId, string? Modal, int Nota,
    IReadOnlyList<string> Etiquetas, string? Comentario, bool Oculta,
    DateTimeOffset CriadoEm, DateTimeOffset AtualizadoEm);

// Avaliacao como o publico ve na lista do alvo: id da avaliacao
// (para denunciar o comentario), nome de exibicao e avatar de quem
// avaliou, nota, etiquetas, comentario (nulo quando a avaliacao e
// so nota ou nota com etiqueta) e mes/ano. Nunca login, nunca id
// da conta, nunca data exata.
public sealed record ComentarioAvaliacaoDto(
    Guid Id, string NomeExibicao, string AvatarTipo, string AvatarCor,
    string? AvatarOpcao, int Nota, IReadOnlyList<string> Etiquetas,
    string? Comentario, string MesAno);

public sealed record EtiquetaResumoDto(string Codigo, int Total);

// Resumo publico do alvo com as avaliacoes paginadas na ordenacao
// pedida (recentes, antigas, nota_maior, nota_menor) e filtro
// opcional por nota, incluindo as sem comentario; o campo
// Comentarios mantem o nome, Total e TotalComentarios vem ja
// filtrados contando as sem comentario (os dois com o mesmo valor,
// TotalComentarios fica por compatibilidade), Pagina e Tamanho sao
// os efetivos depois do ajuste de faixa, TemMais diz se existe
// proxima pagina da lista filtrada e o agregado (TotalAvaliacoes,
// Media, Distribuicao, Etiquetas) nao filtra. Com menos de
// 5 avaliacoes visiveis, Media, Distribuicao e Etiquetas vem nulos;
// as avaliacoes individuais continuam aparecendo, porque o nome de
// exibicao e publico por escolha de quem avaliou.
public sealed record ResumoAvaliacoesDto(
    string TipoAlvo, string AlvoId, int TotalAvaliacoes,
    double? Media, IReadOnlyDictionary<string, int>? Distribuicao,
    IReadOnlyList<EtiquetaResumoDto>? Etiquetas,
    IReadOnlyList<ComentarioAvaliacaoDto> Comentarios,
    int Pagina, int Tamanho, int TotalComentarios,
    int Total, bool TemMais);

// Avaliacao como a administracao ve para moderar: nome de exibicao e
// id curto da conta, sem login.
public sealed record AvaliacaoAdminDto(
    Guid Id, string TipoAlvo, string AlvoId, string? Modal, int Nota,
    IReadOnlyList<string> Etiquetas, string? Comentario, bool Oculta,
    DateTimeOffset CriadoEm, DateTimeOffset AtualizadoEm,
    string? NomeExibicao, string ContaIdCurto, bool AvaliacoesBloqueadas);

public sealed record BloqueioAvaliacoesDto(
    string ContaIdCurto, string? NomeExibicao, bool AvaliacoesBloqueadas);
