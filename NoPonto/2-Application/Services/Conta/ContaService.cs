using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Conta;

public sealed record ResultadoConta(
    SessaoContaDto? Sessao = null,
    MinhaContaDto? Conta = null,
    IReadOnlyList<string>? Erros = null,
    string? Erro = null,
    int? RetryAfterSegundos = null);

// Conta opcional com nick unico e senha, sem e-mail nem dado pessoal
// alem do nick. Apagar e soft delete hibrido: a linha fica anonima,
// sessoes/favoritos/avaliacoes/codigos somem de verdade e o nick fica
// reservado por 12 meses.
public sealed partial class ContaService(
    TransporteDbContext db,
    SenhaConta senhas,
    LimiteConta limite,
    TimeProvider? clock = null)
{
    private TimeProvider Clock => clock ?? TimeProvider.System;
    private static readonly TimeSpan JanelaLogin = TimeSpan.FromMinutes(15);

    private static readonly HashSet<string> NicksReservados =
    [
        "admin", "administrador", "noponto", "equipe", "moderacao",
        "suporte", "oficial", "sistema", "root",
    ];

    private static readonly HashSet<string> SenhasComuns =
    [
        "1234567890", "123456789", "senha1234", "password123",
        "qwerty1234", "1111111111", "0000000000", "abc1234567",
        "noponto123", "futebol123", "brasil1234",
    ];

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9]|_(?=[a-z0-9])){1,18}[a-z0-9]$")]
    private static partial Regex NickValido();

    public static string NormalizarNick(string? nick) =>
        (nick ?? "").Trim().ToLowerInvariant();

    public static IReadOnlyList<string> Validar(string? nick, string? senha)
    {
        var erros = new List<string>();
        var normalizado = NormalizarNick(nick);
        if (normalizado.Length is < 3 or > 20 || !NickValido().IsMatch(normalizado))
            erros.Add("Nick deve ter de 3 a 20 caracteres, so letras sem acento, numeros e _, sem comecar ou terminar com _.");
        else if (NicksReservados.Contains(normalizado.Replace("_", "")))
            erros.Add("Esse nick e reservado. Escolha outro.");
        if (string.IsNullOrEmpty(senha) || senha.Length < 10)
            erros.Add("Senha deve ter pelo menos 10 caracteres.");
        else if (senha.Length > 128)
            erros.Add("Senha deve ter no maximo 128 caracteres.");
        else if (SenhasComuns.Contains(senha.ToLowerInvariant()))
            erros.Add("Essa senha e muito comum. Escolha outra.");
        else if (normalizado.Length > 0 &&
                 senha.ToLowerInvariant().Contains(normalizado))
            erros.Add("Senha nao pode conter o seu nick.");
        return erros;
    }

    public async Task<ResultadoConta> CriarAsync(
        CriarContaRequest pedido, CancellationToken ct)
    {
        var erros = Validar(pedido.Nick, pedido.Senha);
        if (erros.Count > 0) return new(Erros: erros);
        var nick = NormalizarNick(pedido.Nick);

        // Limite antes do hash: criacao em massa nao consome Argon2.
        var espera = limite.Registrar(
                $"criar:instalacao:{pedido.InstalacaoId}", 3, TimeSpan.FromDays(1))
            ?? limite.Registrar("criar:global", 30, TimeSpan.FromHours(1));
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var agora = Clock.GetUtcNow();
        var emUso = await db.ContasUsuarios.AnyAsync(
            c => c.NickNormalizado == nick && c.ApagadaEm == null, ct);
        var reservado = await db.NicksReservados.AnyAsync(
            n => n.NickNormalizado == nick && n.ReservadoAte > agora, ct);
        if (emUso || reservado) return new(Erro: "nick_em_uso");

        var hash = await senhas.GerarHashAsync(pedido.Senha!, ct);
        if (hash is null)
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);

        var conta = new ContaUsuario
        {
            Id = Guid.NewGuid(),
            Nick = nick,
            NickNormalizado = nick,
            SenhaHash = hash,
            CriadoEm = agora,
            UltimoAcessoEm = agora,
        };
        db.ContasUsuarios.Add(conta);
        var sessao = NovaSessao(conta.Id, pedido.InstalacaoId, agora);
        db.ContasSessoes.Add(sessao.Registro);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Corrida entre duas criacoes com o mesmo nick.
            return new(Erro: "nick_em_uso");
        }
        return new(Sessao: new SessaoContaDto(nick, sessao.Token, sessao.Registro.ExpiraEm));
    }

    public async Task<ResultadoConta> EntrarAsync(
        EntrarContaRequest pedido, CancellationToken ct)
    {
        var nick = NormalizarNick(pedido.Nick);
        if (nick.Length == 0 || string.IsNullOrEmpty(pedido.Senha) ||
            pedido.Senha.Length > 128)
            return new(Erro: "credenciais_invalidas");

        // Limite antes do hash, por nick, instalacao e teto global.
        var espera = limite.Consultar($"login:nick:{nick}", 10, JanelaLogin)
            ?? limite.Consultar(
                $"login:instalacao:{pedido.InstalacaoId}", 20, JanelaLogin)
            ?? limite.Consultar("login:global", 200, JanelaLogin);
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var conta = await db.ContasUsuarios.FirstOrDefaultAsync(
            c => c.NickNormalizado == nick && c.ApagadaEm == null, ct);
        var confere = await senhas.ConferirAsync(
            pedido.Senha, conta?.SenhaHash, ct);
        if (confere is null)
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);
        if (conta is null || confere != true)
        {
            limite.Registrar($"login:nick:{nick}", int.MaxValue, JanelaLogin);
            limite.Registrar(
                $"login:instalacao:{pedido.InstalacaoId}", int.MaxValue, JanelaLogin);
            limite.Registrar("login:global", int.MaxValue, JanelaLogin);
            return new(Erro: "credenciais_invalidas");
        }

        limite.LimparChave($"login:nick:{nick}");
        var agora = Clock.GetUtcNow();
        conta.UltimoAcessoEm = agora;
        var sessao = NovaSessao(conta.Id, pedido.InstalacaoId, agora);
        db.ContasSessoes.Add(sessao.Registro);
        await db.SaveChangesAsync(ct);
        return new(Sessao: new SessaoContaDto(
            conta.Nick!, sessao.Token, sessao.Registro.ExpiraEm));
    }

    public async Task<ResultadoConta> MinhaContaAsync(
        string? token, CancellationToken ct)
    {
        var (conta, sessao) = await ResolverSessaoAsync(token, ct);
        if (conta is null || sessao is null)
            return new(Erro: "sessao_invalida");
        var agora = Clock.GetUtcNow();
        // Validade deslizante de 90 dias, renovada no uso sem gravar
        // a cada chamada.
        if (sessao.UltimoUsoEm < agora.AddDays(-1))
        {
            sessao.UltimoUsoEm = agora;
            sessao.ExpiraEm = agora.AddDays(90);
            conta.UltimoAcessoEm = agora;
            await db.SaveChangesAsync(ct);
        }
        return new(Conta: new MinhaContaDto(conta.Nick!, conta.CriadoEm));
    }

    public async Task<bool> SairAsync(string? token, CancellationToken ct)
    {
        var (_, sessao) = await ResolverSessaoAsync(token, ct);
        if (sessao is null) return false;
        sessao.RevogadoEm = Clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<ResultadoConta> ApagarAsync(
        string? token, ApagarContaRequest pedido, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");
        if (string.IsNullOrEmpty(pedido.Senha) || pedido.Senha.Length > 128)
            return new(Erro: "senha_incorreta");

        var espera = limite.Consultar(
            $"apagar:{conta.Id}", 5, JanelaLogin);
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var confere = await senhas.ConferirAsync(
            pedido.Senha, conta.SenhaHash, ct);
        if (confere is null)
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);
        if (confere != true)
        {
            limite.Registrar($"apagar:{conta.Id}", int.MaxValue, JanelaLogin);
            return new(Erro: "senha_incorreta");
        }

        var agora = Clock.GetUtcNow();
        var nick = conta.NickNormalizado!;
        await using var transacao = await db.Database.BeginTransactionAsync(ct);

        var reserva = await db.NicksReservados
            .FirstOrDefaultAsync(n => n.NickNormalizado == nick, ct);
        if (reserva is null)
        {
            db.NicksReservados.Add(new NickReservado
            {
                NickNormalizado = nick,
                ReservadoAte = agora.AddMonths(12),
                CriadoEm = agora,
            });
        }
        else
        {
            reserva.ReservadoAte = agora.AddMonths(12);
            reserva.CriadoEm = agora;
        }

        // Soft delete hibrido: some o dado pessoal e tudo que e da
        // pessoa; fica so a linha anonima com as datas.
        await db.ContasSessoes.Where(s => s.ContaId == conta.Id)
            .ExecuteDeleteAsync(ct);
        await db.ContasFavoritos.Where(f => f.ContaId == conta.Id)
            .ExecuteDeleteAsync(ct);
        await db.ContasAvaliacoes.Where(a => a.ContaId == conta.Id)
            .ExecuteDeleteAsync(ct);
        await db.ContasCodigosRecuperacao.Where(c => c.ContaId == conta.Id)
            .ExecuteDeleteAsync(ct);
        conta.Nick = null;
        conta.NickNormalizado = null;
        conta.SenhaHash = null;
        conta.UltimoAcessoEm = null;
        conta.ApagadaEm = agora;
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new();
    }

    private async Task<(ContaUsuario?, ContaSessao?)> ResolverSessaoAsync(
        string? token, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token) || token.Length > 200)
            return (null, null);
        var hash = HashToken(token.Trim());
        var agora = Clock.GetUtcNow();
        var sessao = await db.ContasSessoes.FirstOrDefaultAsync(
            s => s.TokenHash == hash && s.RevogadoEm == null &&
                 s.ExpiraEm > agora, ct);
        if (sessao is null) return (null, null);
        var conta = await db.ContasUsuarios.FirstOrDefaultAsync(
            c => c.Id == sessao.ContaId && c.ApagadaEm == null, ct);
        return conta is null ? (null, null) : (conta, sessao);
    }

    private static (ContaSessao Registro, string Token) NovaSessao(
        Guid contaId, Guid? instalacaoId, DateTimeOffset agora)
    {
        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .Replace('+', '-').Replace('/', '_').TrimEnd('=');
        return (new ContaSessao
        {
            Id = Guid.NewGuid(),
            ContaId = contaId,
            TokenHash = HashToken(token),
            InstalacaoId = instalacaoId,
            CriadoEm = agora,
            UltimoUsoEm = agora,
            ExpiraEm = agora.AddDays(90),
        }, token);
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))
            .ToLowerInvariant();
}
