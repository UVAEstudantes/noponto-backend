namespace NoPonto.Application.DTOs.Conta;

// Denuncia de comentario ou de perfil. TipoAlvo e "comentario" (com
// AvaliacaoId, o id que a lista publica de avaliacoes mostra) ou
// "perfil" (com NomeExibicao da conta denunciada). Motivo e um dos
// codigos fechados do tipo; Detalhe e texto puro opcional. Quem
// denuncia precisa estar logado e nunca aparece para a pessoa
// denunciada nem para a administracao.
public sealed record CriarDenunciaRequest(
    string? TipoAlvo, Guid? AvaliacaoId, string? NomeExibicao,
    string? Motivo, string? Detalhe);

// Confirmacao para quem denunciou. Denuncia repetida do mesmo alvo
// enquanto a primeira esta pendente devolve a mesma linha, com o
// mesmo id e status, sem criar outra.
public sealed record DenunciaCriadaDto(
    Guid Id, string TipoAlvo, string Motivo, string Status,
    DateTimeOffset CriadoEm);

public sealed record MotivosDenunciaDto(
    IReadOnlyList<string> Comentario, IReadOnlyList<string> Perfil);

// Decisao da administracao sobre uma denuncia pendente. Acao vale
// recusar, ocultar, obrigar_troca_nome, bloquear_avaliacoes,
// suspender ou banir. DuracaoDias so vale para suspender (padrao 7,
// de 1 a 90). Observacao e interna da moderacao.
public sealed record DecidirDenunciaRequest(
    string? Acao, string? Observacao, int? DuracaoDias);

// Alvo da denuncia como a administracao ve para julgar: nome de
// exibicao, id curto e o conteudo denunciado. Nunca login e nunca
// quem denunciou.
public sealed record AlvoDenunciaAdminDto(
    string? NomeExibicao, string ContaIdCurto, Guid? AvaliacaoId,
    string? TipoAlvoAvaliacao, string? AlvoId, string? Modal,
    int? Nota, string? Comentario, bool ComentarioOculto,
    bool PerfilPublico, string? NomePerfil, string? Instagram,
    string AvatarTipo, string AvatarCor, string? AvatarOpcao);

// Reincidencia da conta denunciada: quantas denuncias ja recebeu,
// quantas terminaram com acao da moderacao e o estado atual dela.
public sealed record ReincidenciaDenunciaDto(
    int DenunciasRecebidas, int DenunciasComAcao,
    int DenunciasRecusadas, int Suspensoes, bool Banida,
    bool AvaliacoesBloqueadas, bool TrocaNomeObrigatoria,
    DateTimeOffset? SuspensaAte);

public sealed record DenunciaAdminDto(
    Guid Id, string TipoAlvo, string Motivo, string Status,
    string? AcaoDecisao, DateTimeOffset CriadoEm,
    DateTimeOffset? DecididoEm, AlvoDenunciaAdminDto Alvo,
    int DenunciasRecebidas, int DenunciasComAcao);

// Decisao anterior sobre a mesma conta, para a administracao ver o
// historico antes de decidir de novo.
public sealed record HistoricoDecisaoDenunciaDto(
    Guid DenunciaId, string TipoAlvo, string Motivo, string Acao,
    string? Observacao, DateTimeOffset DecididoEm);

public sealed record DenunciaDetalheAdminDto(
    Guid Id, string TipoAlvo, string Motivo, string? Detalhe,
    string Status, string? AcaoDecisao, string? ObservacaoDecisao,
    DateTimeOffset CriadoEm, DateTimeOffset? DecididoEm,
    AlvoDenunciaAdminDto Alvo, ReincidenciaDenunciaDto Reincidencia,
    IReadOnlyList<HistoricoDecisaoDenunciaDto> Historico);
