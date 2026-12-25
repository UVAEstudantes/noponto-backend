namespace NoPonto.Application.DTOs.Conta;

public sealed record CriarContaRequest(string? Nick, string? Senha, Guid? InstalacaoId);
public sealed record EntrarContaRequest(string? Nick, string? Senha, Guid? InstalacaoId);
public sealed record RecuperarContaRequest(
    string? Nick, string? CodigoRecuperacao, string? NovaSenha, Guid? InstalacaoId);
public sealed record RegenerarCodigoRequest(string? SenhaAtual);
public sealed record TrocarSenhaRequest(string? SenhaAtual, string? NovaSenha);
public sealed record ApagarContaRequest(string? SenhaAtual, string? CodigoRecuperacao);

// CodigoRecuperacao so vem preenchido ao criar e ao recuperar, quando
// um codigo novo nasce e precisa ser mostrado uma vez. No login vem
// nulo: codigo existente nunca e devolvido de novo.
public sealed record SessaoContaDto(
    string Nick, string Token, DateTimeOffset ExpiraEm, string? CodigoRecuperacao);
public sealed record CodigoRecuperacaoDto(string CodigoRecuperacao);
public sealed record MinhaContaDto(string Nick, DateTimeOffset CriadoEm);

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
