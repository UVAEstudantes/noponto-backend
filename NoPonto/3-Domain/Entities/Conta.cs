namespace NoPonto.Domain.Entities;

// Conta opcional com nick e senha. Ao apagar, a linha fica como
// registro anonimo (soft delete hibrido): nick, senha e codigo saem,
// sessoes/favoritos/avaliacoes sao apagados de verdade e o nick fica
// reservado em tabela separada. Nada pessoal recuperavel permanece.
public sealed class ContaUsuario
{
    public Guid Id { get; set; }
    public string? Nick { get; set; }
    public string? NickNormalizado { get; set; }
    // Nome publico, separado do login: e o que aparece para outras
    // pessoas (avaliacoes). O nick e so login e nunca e exibido.
    // Conta antiga fica com null ate definir o nome. A caixa digitada
    // fica em NomeExibicao; a unicidade usa a forma normalizada
    // (minusculas, sem acento).
    public string? NomeExibicao { get; set; }
    public string? NomeExibicaoNormalizado { get; set; }
    public string? SenhaHash { get; set; }
    // Bloqueio de avaliar aplicado pela administracao. Nulo e conta
    // livre; preenchido, a conta nao cria nem edita avaliacao, mas
    // continua usando o resto e pode apagar as proprias.
    public DateTimeOffset? AvaliacoesBloqueadasEm { get; set; }
    // Cadastro que passou do limite de criacao fica pendente de
    // aprovacao da administracao ate este prazo: sem sessao, sem
    // favoritos e sem avaliar, mas com login e nome de exibicao
    // reservados. Nulo e conta ativa; vencido sem aprovacao, a
    // conta e anonimizada e os nomes sao liberados. O motivo e a
    // instalacao ficam so para a fila e o anti-spam, sem ir para a
    // resposta publica.
    public DateTimeOffset? PendenteAprovacaoAte { get; set; }
    public string? PendenciaMotivo { get; set; }
    public Guid? PendenciaInstalacaoId { get; set; }
    // Perfil publico opcional. Conta nasce privada: so quem liga o
    // perfil publico aparece em GET /perfis/{nomeExibicao}, e para
    // ligar precisa de NomePerfil. Instagram e NomePerfil guardados
    // com o perfil privado nao aparecem para ninguem. O avatar
    // (iniciais ou uma opcao desenhada, com cor) aparece junto das
    // avaliacoes da pessoa, com o perfil publico ou privado.
    public bool PerfilPublico { get; set; }
    // Favoritos no perfil publico sao escolha separada de ligar o
    // perfil: nasce desligado e so aparece para outras pessoas com
    // o perfil publico ligado E este campo ligado.
    public bool MostrarFavoritosPublico { get; set; }
    public string? NomePerfil { get; set; }
    public string? Instagram { get; set; }
    public string AvatarTipo { get; set; } = "iniciais";
    public string? AvatarCor { get; set; }
    public string? AvatarOpcao { get; set; }
    // Banner do cabecalho do perfil e cor dele, ids fechados do
    // catalogo do app (arte baia/ceu/busao/trilhos/farol, cor
    // dourado/azul/verde/turquesa/roxo/coral). Nascem no padrao que
    // o app ja mostrava sem servidor; so aparecem para outras
    // pessoas com o perfil publico ligado.
    public string BannerPerfil { get; set; } = "baia";
    public string CorBannerPerfil { get; set; } = "dourado";
    // Moderacao vinda de denuncia decidida pela administracao.
    // Troca de nome obrigatoria bloqueia avaliar ate a pessoa trocar
    // o nome de exibicao. SuspensaAte no futuro e BanidaEm preenchido
    // revogam as sessoes, barram login e escondem perfil e
    // avaliacoes do publico.
    public DateTimeOffset? TrocaNomeObrigatoriaEm { get; set; }
    public DateTimeOffset? SuspensaAte { get; set; }
    public DateTimeOffset? BanidaEm { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset? UltimoAcessoEm { get; set; }
    public DateTimeOffset? ApagadaEm { get; set; }
}

public sealed class ContaSessao
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    // SHA-256 do token opaco; o token puro so existe no aparelho.
    public string TokenHash { get; set; } = "";
    public Guid? InstalacaoId { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset UltimoUsoEm { get; set; }
    public DateTimeOffset ExpiraEm { get; set; }
    public DateTimeOffset? RevogadoEm { get; set; }
}

// Nick de conta apagada fica reservado por 12 meses para outra pessoa
// nao pegar o mesmo nome e se passar pela conta antiga.
public sealed class NickReservado
{
    public string NickNormalizado { get; set; } = "";
    public DateTimeOffset ReservadoAte { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}

// Tabela da proxima etapa (recuperacao), criada junto para nao gerar
// migration nova so para isso. Guarda apenas SHA-256 do codigo longo.
public sealed class ContaCodigoRecuperacao
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    public string CodigoHash { get; set; } = "";
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset? UsadoEm { get; set; }
    public DateTimeOffset? RevogadoEm { get; set; }
}

// Favoritos sincronizados. AlvoId e o linhaId estavel do cadastro,
// nunca so o codigo exibido; Codigo/Nome/ModalId guardam o que o app
// mostra sem precisar recarregar o cadastro. ApagadoEm e lapide de
// sincronizacao: favorito removido nao reaparece de outro aparelho.
// CriadoEm guarda quando a pessoa adicionou (adicionadaEm do app).
public sealed class ContaFavorito
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    public string TipoAlvo { get; set; } = "linha";
    public string AlvoId { get; set; } = "";
    public string? Codigo { get; set; }
    public string? Nome { get; set; }
    public string? Modal { get; set; }
    public string? ModalId { get; set; }
    public int Ordem { get; set; }
    public long Versao { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }
    public DateTimeOffset? ApagadoEm { get; set; }
}

// Avaliacao de linha ou de parada/estacao, uma por conta e alvo. O
// AlvoId e o id estavel que o app ja usa (linhaId do cadastro, id da
// parada observada), nunca so o codigo exibido. Quem aparece para
// outras pessoas e o nome de exibicao da conta; login e id da conta
// nao vao para a resposta publica. ApagadoEm e a lapide de quem
// apagou a propria avaliacao (comentario e etiquetas somem junto);
// OcultaEm e a moderacao da administracao, reversivel.
public sealed class ContaAvaliacao
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    public string TipoAlvo { get; set; } = "linha";
    public string AlvoId { get; set; } = "";
    public string? Modal { get; set; }
    public int Nota { get; set; }
    public string? Etiquetas { get; set; }
    public string? Comentario { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }
    public DateTimeOffset? ApagadoEm { get; set; }
    public DateTimeOffset? OcultaEm { get; set; }
}

// Denuncia de comentario (avaliacao) ou de perfil, feita por conta
// logada. Quem denunciou fica so nesta linha, para idempotencia e
// limite de abuso: nenhum DTO, nem o da administracao, expoe o
// denunciante. O retrato do nome e do comentario no momento da
// denuncia fica para a moderacao julgar mesmo se a pessoa editar ou
// apagar depois. Status pendente vira recusada (sem acao) ou
// resolvida (com a acao registrada); a linha decidida e o historico
// e alimenta a reincidencia da conta denunciada.
public sealed class ContaDenuncia
{
    public Guid Id { get; set; }
    public Guid DenuncianteContaId { get; set; }
    public Guid ContaAlvoId { get; set; }
    // So em denuncia de comentario. Apagar a avaliacao pela
    // administracao nao apaga a denuncia: o vinculo vira nulo e o
    // retrato continua.
    public Guid? AvaliacaoId { get; set; }
    public string TipoAlvo { get; set; } = "comentario";
    public string Motivo { get; set; } = "";
    public string? Detalhe { get; set; }
    public string? NomeExibicaoAlvo { get; set; }
    public string? ComentarioAlvo { get; set; }
    public string Status { get; set; } = "pendente";
    public string? AcaoDecisao { get; set; }
    public string? ObservacaoDecisao { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset? DecididoEm { get; set; }
}

// Conquista desbloqueada de uma conta, uma linha por conquista do
// catalogo fechado do app. DesbloqueadaEm e quando o servidor
// registrou (a sincronizacao do estado local nao traz a data
// original do aparelho). DestaqueOrdem 0..2 marca os ate 3
// trofeus em destaque no perfil, na ordem escolhida; nulo e fora
// do destaque. XP e nivel nao moram aqui: sao calculados do
// catalogo, para nao divergirem das conquistas guardadas.
public sealed class ContaConquista
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    public string ConquistaId { get; set; } = "";
    public int? DestaqueOrdem { get; set; }
    public DateTimeOffset DesbloqueadaEm { get; set; }
}
