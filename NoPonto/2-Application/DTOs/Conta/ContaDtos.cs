namespace NoPonto.Application.DTOs.Conta;

// Nick e o login, privado. NomeExibicao e o nome publico, obrigatorio
// em cadastro novo e unico sem diferenciar caixa nem acento. Conta
// antiga, criada antes do nome de exibicao, define o dela depois em
// PUT /conta/nome-exibicao.
public sealed record CriarContaRequest(
    string? Nick, string? Senha, string? NomeExibicao, Guid? InstalacaoId);
public sealed record NomeExibicaoRequest(string? NomeExibicao);

// Consulta de disponibilidade antes do cadastro. Aceita nick,
// nomeExibicao ou os dois; a resposta e so o booleano, sem dizer qual
// campo esta ocupado nem se o nome e login ou nome de exibicao de
// alguem. InstalacaoId alimenta o limite de consultas.
public sealed record DisponibilidadeRequest(
    string? Nick, string? NomeExibicao, Guid? InstalacaoId);
public sealed record DisponibilidadeDto(bool Disponivel);
public sealed record EntrarContaRequest(string? Nick, string? Senha, Guid? InstalacaoId);
public sealed record RecuperarContaRequest(
    string? Nick, string? CodigoRecuperacao, string? NovaSenha, Guid? InstalacaoId);
public sealed record RegenerarCodigoRequest(string? SenhaAtual);
public sealed record TrocarSenhaRequest(string? SenhaAtual, string? NovaSenha);
public sealed record ApagarContaRequest(string? SenhaAtual, string? CodigoRecuperacao);

// CodigoRecuperacao so vem preenchido ao criar e ao recuperar, quando
// um codigo novo nasce e precisa ser mostrado uma vez. No login vem
// nulo: codigo existente nunca e devolvido de novo.
// Nick e Login sao o mesmo valor: Nick fica por compatibilidade com
// o app ja publicado e Login deixa claro que e so o acesso, nunca o
// nome mostrado para outras pessoas. NomeExibicao vem nulo em conta
// antiga que ainda nao definiu o nome.
public sealed record SessaoContaDto(
    string Nick, string Login, string? NomeExibicao,
    string Token, DateTimeOffset ExpiraEm, string? CodigoRecuperacao);
public sealed record CodigoRecuperacaoDto(string CodigoRecuperacao);

// Conta como a administracao lista: nome de exibicao, datas, contagens
// e bloqueio de avaliar, com id curto para moderacao. Nunca login,
// senha, codigo, token nem favoritos detalhados. Reporte nao entra na
// contagem porque reporte nao tem vinculo com conta.
public sealed record ContaAdminDto(
    string IdCurto, string? NomeExibicao,
    DateTimeOffset CriadaEm, DateTimeOffset? UltimoAcessoEm,
    int Favoritos, int Avaliacoes, int Comentarios,
    bool BloqueadaAvaliar);
public sealed record MinhaContaDto(
    string Nick, string Login, string? NomeExibicao, DateTimeOffset CriadoEm);

// Favorito como o app guarda localmente. AdicionadaEm pode vir nula
// de lista antiga; o servidor usa o momento da sincronizacao.
public sealed record FavoritoContaDto(
    string? LinhaId, string? Codigo, string? Nome, string? Modal,
    string? ModalId, DateTimeOffset? AdicionadaEm);
public sealed record FavoritosContaDto(
    long Versao, IReadOnlyList<FavoritoContaDto> Favoritos);

// Unir so no primeiro login deste aparelho: junta a lista local com a
// do servidor ignorando a versaoBase. Depois disso a lista tem versao
// e PUT com versaoBase velha recebe conflito.
public sealed record SalvarFavoritosRequest(
    long VersaoBase, IReadOnlyList<FavoritoContaDto>? Favoritos, bool? Unir);
