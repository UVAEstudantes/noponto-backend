namespace NoPonto.Application.DTOs.Conta;

public sealed record CriarContaRequest(string? Nick, string? Senha, Guid? InstalacaoId);
public sealed record EntrarContaRequest(string? Nick, string? Senha, Guid? InstalacaoId);
public sealed record ApagarContaRequest(string? Senha);
public sealed record SessaoContaDto(string Nick, string Token, DateTimeOffset ExpiraEm);
public sealed record MinhaContaDto(string Nick, DateTimeOffset CriadoEm);
