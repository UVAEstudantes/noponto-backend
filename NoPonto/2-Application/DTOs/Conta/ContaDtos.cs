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
