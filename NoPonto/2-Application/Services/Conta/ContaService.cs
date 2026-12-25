using System.Globalization;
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
    CodigoRecuperacaoDto? Codigo = null,
    FavoritosContaDto? Favoritos = null,
    bool? Disponivel = null,
    bool ConflitoVersao = false,
    IReadOnlyList<string>? Erros = null,
    string? Erro = null,
    int? RetryAfterSegundos = null);

// Conta opcional com login (nick) unico, nome de exibicao publico
// separado e senha, sem e-mail nem dado pessoal alem dos nomes. O
// login nunca aparece para outras pessoas; quem aparece e o nome de
// exibicao. Os dois nomes dividem o mesmo espaco: nenhum pode ser
// igual ao login ou ao nome de exibicao de outra conta, nem a nome
// reservado, e a recusa e sempre generica para nao revelar qual dos
// dois esta ocupado. Apagar e soft delete hibrido: a linha fica anonima,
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

    // Nome de exibicao aceita letra acentuada e caixa alta; quem
    // compara e a forma normalizada, sem acento e em minusculas.
    [GeneratedRegex(@"^[\p{L}0-9](?:[\p{L}0-9]|_(?=[\p{L}0-9])){1,18}[\p{L}0-9]$")]
    private static partial Regex NomeExibicaoValido();

    public static string NormalizarNick(string? nick) =>
        (nick ?? "").Trim().ToLowerInvariant();

    // Forma guardada do nome de exibicao: sem espacos nas pontas, na
    // caixa que a pessoa digitou.
    public static string LimparNomeExibicao(string? nome) =>
        (nome ?? "").Trim().Normalize(NormalizationForm.FormC);

    // Forma de comparacao: minusculas e sem acento, para Jose, JOSE e
    // Jose com acento serem o mesmo nome na unicidade e na colisao
    // com login.
    public static string NormalizarNomeExibicao(string? nome)
    {
        var decomposto = LimparNomeExibicao(nome)
            .Normalize(NormalizationForm.FormD);
        var limpo = new StringBuilder(decomposto.Length);
        foreach (var c in decomposto)
            if (CharUnicodeInfo.GetUnicodeCategory(c) !=
                UnicodeCategory.NonSpacingMark)
                limpo.Append(c);
        return limpo.ToString().ToLowerInvariant()
            .Normalize(NormalizationForm.FormC);
    }

    private static bool Reservado(string normalizado) =>
        NicksReservados.Contains(normalizado.Replace("_", ""));

    private static bool FormatoNickValido(string normalizado) =>
        normalizado.Length is >= 3 and <= 20 &&
        NickValido().IsMatch(normalizado);

    private static bool FormatoNomeExibicaoValido(string? nome)
    {
        var limpo = LimparNomeExibicao(nome);
        return limpo.Length is >= 3 and <= 20 &&
               NomeExibicaoValido().IsMatch(limpo);
    }

    public static IReadOnlyList<string> ValidarNomeExibicao(string? nome)
    {
        var erros = new List<string>();
        if (!FormatoNomeExibicaoValido(nome))
            erros.Add("Nome de exibicao deve ter de 3 a 20 caracteres, so letras, numeros e _, sem comecar ou terminar com _ e sem __.");
        else if (Reservado(NormalizarNomeExibicao(nome)))
            erros.Add("Esse nome de exibicao e reservado. Escolha outro.");
        return erros;
    }

    public static IReadOnlyList<string> Validar(
        string? nick, string? senha, string? nomeExibicao)
    {
        var erros = new List<string>();
        var normalizado = NormalizarNick(nick);
        if (!FormatoNickValido(normalizado))
            erros.Add("Nick deve ter de 3 a 20 caracteres, so letras sem acento, numeros e _, sem comecar ou terminar com _.");
        else if (Reservado(normalizado))
            erros.Add("Esse nick e reservado. Escolha outro.");
        erros.AddRange(ValidarNomeExibicao(nomeExibicao));
        erros.AddRange(ValidarSenha(nick, senha));
        var nomeNormalizado = NormalizarNomeExibicao(nomeExibicao);
        if (!string.IsNullOrEmpty(senha) && nomeNormalizado.Length > 0 &&
            senha.ToLowerInvariant().Contains(nomeNormalizado))
            erros.Add("Senha nao pode conter o seu nome de exibicao.");
        return erros;
    }

    // Regra da senha sozinha, para trocar/recuperar validarem a nova
    // senha antes de conferir codigo ou gastar hash.
    public static IReadOnlyList<string> ValidarSenha(string? nick, string? senha)
    {
        var erros = new List<string>();
        var normalizado = NormalizarNick(nick);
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
        var erros = Validar(pedido.Nick, pedido.Senha, pedido.NomeExibicao);
        if (erros.Count > 0) return new(Erros: erros);
        var nick = NormalizarNick(pedido.Nick);
        var nomeExibicao = LimparNomeExibicao(pedido.NomeExibicao);
        var nomeNormalizado = NormalizarNomeExibicao(pedido.NomeExibicao);
        // Nome de exibicao igual ao proprio login mostraria o login
        // para todo mundo. A recusa e a mesma de qualquer colisao.
        if (nomeNormalizado == nick) return new(Erro: "indisponivel");

        // Limite antes do hash: criacao em massa nao consome Argon2.
        var espera = limite.Registrar(
                $"criar:instalacao:{pedido.InstalacaoId}", 3, TimeSpan.FromDays(1))
            ?? limite.Registrar("criar:global", 30, TimeSpan.FromHours(1));
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var agora = Clock.GetUtcNow();
        if (await AlgumNomeOcupadoAsync(
                null, agora, ct, nick, nomeNormalizado))
            return new(Erro: "indisponivel");

        var hash = await senhas.GerarHashAsync(pedido.Senha!, ct);
        if (hash is null)
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);

        var conta = new ContaUsuario
        {
            Id = Guid.NewGuid(),
            Nick = nick,
            NickNormalizado = nick,
            NomeExibicao = nomeExibicao,
            NomeExibicaoNormalizado = nomeNormalizado,
            SenhaHash = hash,
            CriadoEm = agora,
            UltimoAcessoEm = agora,
        };
        var sessao = NovaSessao(conta.Id, pedido.InstalacaoId, agora);
        var codigo = NovoCodigo(conta.Id, agora);

        // Recheca os dois nomes sob trava: sem isso, dois cadastros ao
        // mesmo tempo poderiam pegar o mesmo nome um como login e o
        // outro como nome de exibicao, porque o indice unico de cada
        // coluna nao enxerga a outra.
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await TravarNomesAsync([nick, nomeNormalizado], ct);
        if (await AlgumNomeOcupadoAsync(
                null, agora, ct, nick, nomeNormalizado))
            return new(Erro: "indisponivel");
        db.ContasUsuarios.Add(conta);
        db.ContasSessoes.Add(sessao.Registro);
        db.ContasCodigosRecuperacao.Add(codigo.Registro);
        try
        {
            await db.SaveChangesAsync(ct);
            await transacao.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Corrida entre duas criacoes com o mesmo nome.
            return new(Erro: "indisponivel");
        }
        return new(Sessao: SessaoDto(conta, sessao, codigo.Codigo));
    }

    // Disponibilidade para o cadastro: responde so disponivel ou nao,
    // sem dizer qual campo esta ocupado nem se o nome e login ou nome
    // de exibicao de outra conta. Formato invalido e nome reservado
    // tambem respondem nao disponivel. O limite por instalacao e o
    // teto global vem antes de qualquer consulta, para a rota nao
    // virar enumeracao de nomes.
    public async Task<ResultadoConta> DisponibilidadeAsync(
        DisponibilidadeRequest pedido, CancellationToken ct)
    {
        var janela = TimeSpan.FromMinutes(15);
        var espera = (pedido.InstalacaoId is { } instalacao
                ? limite.Registrar(
                    $"disponibilidade:instalacao:{instalacao}", 60, janela)
                : null)
            ?? limite.Registrar("disponibilidade:global", 600, janela);
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var candidatos = new List<string>();
        if (!string.IsNullOrWhiteSpace(pedido.Nick))
        {
            var nick = NormalizarNick(pedido.Nick);
            if (!FormatoNickValido(nick) || Reservado(nick))
                return new(Disponivel: false);
            candidatos.Add(nick);
        }
        if (!string.IsNullOrWhiteSpace(pedido.NomeExibicao))
        {
            if (ValidarNomeExibicao(pedido.NomeExibicao).Count > 0)
                return new(Disponivel: false);
            candidatos.Add(NormalizarNomeExibicao(pedido.NomeExibicao));
        }
        // Sem candidato, ou login igual ao nome de exibicao do mesmo
        // cadastro: nao disponivel, sem detalhe.
        if (candidatos.Count == 0 ||
            candidatos.Distinct().Count() != candidatos.Count)
            return new(Disponivel: false);

        var ocupado = await AlgumNomeOcupadoAsync(
            null, Clock.GetUtcNow(), ct, [.. candidatos]);
        return new(Disponivel: !ocupado);
    }

    // Definir ou trocar o nome de exibicao logado. Conta antiga sem
    // nome define o primeiro aqui; trocar so muda a caixa tambem
    // vale. Colisao com qualquer login ou nome de exibicao, inclusive
    // o proprio login, recusa com o erro generico.
    public async Task<ResultadoConta> DefinirNomeExibicaoAsync(
        string? token, NomeExibicaoRequest pedido, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");

        var erros = ValidarNomeExibicao(pedido.NomeExibicao);
        if (erros.Count > 0) return new(Erros: erros);
        var nomeExibicao = LimparNomeExibicao(pedido.NomeExibicao);
        var nomeNormalizado = NormalizarNomeExibicao(pedido.NomeExibicao);
        if (nomeNormalizado == conta.NickNormalizado)
            return new(Erro: "indisponivel");

        // Limite por conta: a troca nao vira enumeracao de nomes.
        var espera = limite.Registrar(
            $"nome-exibicao:{conta.Id}", 10, TimeSpan.FromHours(1));
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var agora = Clock.GetUtcNow();
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await TravarContaAsync(conta.Id, ct);
        await TravarNomesAsync([nomeNormalizado], ct);
        if (await AlgumNomeOcupadoAsync(
                conta.Id, agora, ct, nomeNormalizado))
            return new(Erro: "indisponivel");
        conta.NomeExibicao = nomeExibicao;
        conta.NomeExibicaoNormalizado = nomeNormalizado;
        try
        {
            await db.SaveChangesAsync(ct);
            await transacao.CommitAsync(ct);
        }
        catch (DbUpdateException)
        {
            return new(Erro: "indisponivel");
        }
        return new(Conta: ContaDto(conta));
    }

    public async Task<ResultadoConta> EntrarAsync(
        EntrarContaRequest pedido, CancellationToken ct)
    {
        var nick = NormalizarNick(pedido.Nick);
        // Senha fora do tamanho possivel recusa antes do Argon2, com o
        // mesmo erro generico de senha errada.
        if (nick.Length == 0 || string.IsNullOrEmpty(pedido.Senha) ||
            pedido.Senha.Length < 10 || pedido.Senha.Length > 128)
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
        return new(Sessao: SessaoDto(conta, sessao, null));
    }

    // Recuperar com o codigo longo: a nova senha e validada antes de
    // olhar o codigo, o limite vem antes de qualquer hash e o erro e
    // generico (nick inexistente, sem codigo e codigo errado respondem
    // igual). Sucesso consome o codigo, revoga todas as sessoes, troca
    // a senha e entrega sessao nova com um codigo novo.
    public async Task<ResultadoConta> RecuperarAsync(
        RecuperarContaRequest pedido, CancellationToken ct)
    {
        var nick = NormalizarNick(pedido.Nick);
        var erros = ValidarSenha(nick, pedido.NovaSenha);
        if (erros.Count > 0) return new(Erros: erros);

        var espera = limite.Consultar($"recuperar:nick:{nick}", 5, JanelaLogin)
            ?? (pedido.InstalacaoId is { } instalacao
                ? limite.Consultar(
                    $"recuperar:instalacao:{instalacao}", 10, JanelaLogin)
                : null)
            ?? limite.Consultar("recuperar:global", 100, JanelaLogin);
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var conta = await db.ContasUsuarios.FirstOrDefaultAsync(
            c => c.NickNormalizado == nick && c.ApagadaEm == null, ct);
        var codigoAtivo = conta is null
            ? null
            : await CodigoAtivoAsync(conta.Id, ct);
        if (conta is null || codigoAtivo is null ||
            !CodigoRecuperacaoConta.Conferir(
                pedido.CodigoRecuperacao, codigoAtivo.CodigoHash))
        {
            RegistrarFalhaRecuperacao(nick, pedido.InstalacaoId);
            return new(Erro: "recuperacao_invalida");
        }

        var agora = Clock.GetUtcNow();
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await TravarContaAsync(conta.Id, ct);

        // Uso unico de verdade: so uma recuperacao concorrente marca o
        // codigo como usado; a outra cai no erro generico.
        var consumidos = await db.ContasCodigosRecuperacao
            .Where(c => c.Id == codigoAtivo.Id &&
                        c.UsadoEm == null && c.RevogadoEm == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.UsadoEm, agora), ct);
        if (consumidos == 0)
        {
            RegistrarFalhaRecuperacao(nick, pedido.InstalacaoId);
            return new(Erro: "recuperacao_invalida");
        }

        var hash = await senhas.GerarHashAsync(pedido.NovaSenha!, ct);
        if (hash is null)
        {
            // Fila do Argon2 cheia: volta tudo e o codigo continua
            // valendo para tentar de novo.
            await transacao.RollbackAsync(ct);
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);
        }

        await db.ContasCodigosRecuperacao
            .Where(c => c.ContaId == conta.Id &&
                        c.UsadoEm == null && c.RevogadoEm == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.RevogadoEm, agora), ct);
        await db.ContasSessoes
            .Where(s => s.ContaId == conta.Id && s.RevogadoEm == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.RevogadoEm, agora), ct);

        conta.SenhaHash = hash;
        conta.UltimoAcessoEm = agora;
        var sessao = NovaSessao(conta.Id, pedido.InstalacaoId, agora);
        db.ContasSessoes.Add(sessao.Registro);
        var codigo = NovoCodigo(conta.Id, agora);
        db.ContasCodigosRecuperacao.Add(codigo.Registro);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);

        limite.LimparChave($"recuperar:nick:{nick}");
        limite.LimparChave($"login:nick:{nick}");
        return new(Sessao: SessaoDto(conta, sessao, codigo.Codigo));
    }

    // Regenerar exige a senha atual e revoga o codigo anterior. Conta
    // antiga, ainda sem codigo, gera o primeiro por aqui.
    public async Task<ResultadoConta> RegenerarCodigoAsync(
        string? token, RegenerarCodigoRequest pedido, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");

        var espera = limite.Consultar(
            $"regenerar:{conta.Id}", 5, JanelaLogin);
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);
        if (!SenhaAtualPossivel(pedido.SenhaAtual))
        {
            limite.Registrar($"regenerar:{conta.Id}", int.MaxValue, JanelaLogin);
            return new(Erro: "senha_incorreta");
        }

        var confere = await senhas.ConferirAsync(
            pedido.SenhaAtual!, conta.SenhaHash, ct);
        if (confere is null)
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);
        if (confere != true)
        {
            limite.Registrar($"regenerar:{conta.Id}", int.MaxValue, JanelaLogin);
            return new(Erro: "senha_incorreta");
        }

        var agora = Clock.GetUtcNow();
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await TravarContaAsync(conta.Id, ct);
        await db.ContasCodigosRecuperacao
            .Where(c => c.ContaId == conta.Id &&
                        c.UsadoEm == null && c.RevogadoEm == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(c => c.RevogadoEm, agora), ct);
        var codigo = NovoCodigo(conta.Id, agora);
        db.ContasCodigosRecuperacao.Add(codigo.Registro);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new(Codigo: new CodigoRecuperacaoDto(codigo.Codigo));
    }

    // Trocar a senha exige a atual, valida a nova antes do hash e
    // revoga as outras sessoes, mantendo a sessao que pediu.
    public async Task<ResultadoConta> TrocarSenhaAsync(
        string? token, TrocarSenhaRequest pedido, CancellationToken ct)
    {
        var (conta, sessao) = await ResolverSessaoAsync(token, ct);
        if (conta is null || sessao is null)
            return new(Erro: "sessao_invalida");

        var erros = ValidarSenha(conta.Nick, pedido.NovaSenha);
        if (erros.Count > 0) return new(Erros: erros);

        var espera = limite.Consultar(
            $"trocar-senha:{conta.Id}", 5, JanelaLogin);
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);
        if (!SenhaAtualPossivel(pedido.SenhaAtual))
        {
            limite.Registrar(
                $"trocar-senha:{conta.Id}", int.MaxValue, JanelaLogin);
            return new(Erro: "senha_incorreta");
        }

        var confere = await senhas.ConferirAsync(
            pedido.SenhaAtual!, conta.SenhaHash, ct);
        if (confere is null)
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);
        if (confere != true)
        {
            limite.Registrar(
                $"trocar-senha:{conta.Id}", int.MaxValue, JanelaLogin);
            return new(Erro: "senha_incorreta");
        }

        var hash = await senhas.GerarHashAsync(pedido.NovaSenha!, ct);
        if (hash is null)
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);

        var agora = Clock.GetUtcNow();
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await TravarContaAsync(conta.Id, ct);
        await db.ContasSessoes
            .Where(s => s.ContaId == conta.Id && s.Id != sessao.Id &&
                        s.RevogadoEm == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.RevogadoEm, agora), ct);
        conta.SenhaHash = hash;
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new();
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
        return new(Conta: ContaDto(conta));
    }

    internal static bool OrdenacaoContasValida(string? ordenacao) =>
        ordenacao is null or "" or "-criadaEm" or "criadaEm"
            or "-nomeExibicao" or "nomeExibicao"
            or "-ultimoAcessoEm" or "ultimoAcessoEm";

    // Lista de contas para a administracao, sem login nem dado
    // sensivel. Busca pelo nome de exibicao sem diferenciar caixa nem
    // acento; ordenacao padrao da mais nova para a mais antiga.
    public async Task<(IReadOnlyList<ContaAdminDto> Itens, int Total)>
        ListarContasAdminAsync(
            int pagina, int tamanho, string? busca, string? ordenacao,
            CancellationToken ct)
    {
        pagina = Math.Max(1, pagina);
        tamanho = Math.Clamp(tamanho, 1, 100);
        var consulta = db.ContasUsuarios.Where(c => c.ApagadaEm == null);
        var termo = NormalizarNomeExibicao(busca);
        if (termo.Length > 0)
            consulta = consulta.Where(c =>
                c.NomeExibicaoNormalizado != null &&
                c.NomeExibicaoNormalizado.Contains(termo));
        consulta = ordenacao switch
        {
            "criadaEm" => consulta.OrderBy(c => c.CriadoEm),
            "nomeExibicao" => consulta
                .OrderBy(c => c.NomeExibicaoNormalizado)
                .ThenByDescending(c => c.CriadoEm),
            "-nomeExibicao" => consulta
                .OrderByDescending(c => c.NomeExibicaoNormalizado)
                .ThenByDescending(c => c.CriadoEm),
            "ultimoAcessoEm" => consulta
                .OrderBy(c => c.UltimoAcessoEm)
                .ThenByDescending(c => c.CriadoEm),
            "-ultimoAcessoEm" => consulta
                .OrderByDescending(c => c.UltimoAcessoEm)
                .ThenByDescending(c => c.CriadoEm),
            _ => consulta.OrderByDescending(c => c.CriadoEm),
        };

        var total = await consulta.CountAsync(ct);
        var contas = await consulta
            .Skip((pagina - 1) * tamanho)
            .Take(tamanho)
            .ToListAsync(ct);
        var ids = contas.Select(c => c.Id).ToList();
        var favoritos = await db.ContasFavoritos
            .Where(f => ids.Contains(f.ContaId) && f.ApagadoEm == null)
            .GroupBy(f => f.ContaId)
            .Select(g => new { ContaId = g.Key, Total = g.Count() })
            .ToDictionaryAsync(g => g.ContaId, g => g.Total, ct);
        var avaliacoes = await db.ContasAvaliacoes
            .Where(a => ids.Contains(a.ContaId) && a.ApagadoEm == null)
            .GroupBy(a => a.ContaId)
            .Select(g => new
            {
                ContaId = g.Key,
                Total = g.Count(),
                Comentarios = g.Count(a => a.Comentario != null),
            })
            .ToDictionaryAsync(g => g.ContaId, ct);
        var itens = contas.Select(c => new ContaAdminDto(
            AvaliacoesConta.IdCurto(c.Id), c.NomeExibicao, c.CriadoEm,
            c.UltimoAcessoEm,
            favoritos.GetValueOrDefault(c.Id),
            avaliacoes.TryGetValue(c.Id, out var a) ? a.Total : 0,
            avaliacoes.TryGetValue(c.Id, out var b) ? b.Comentarios : 0,
            c.AvaliacoesBloqueadasEm is not null)).ToList();
        return (itens, total);
    }

    public async Task<ResultadoConta> FavoritosAsync(
        string? token, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");
        var linhas = await db.ContasFavoritos
            .Where(f => f.ContaId == conta.Id)
            .ToListAsync(ct);
        var versao = linhas.Count == 0 ? 0 : linhas.Max(f => f.Versao);
        return new(Favoritos: new FavoritosContaDto(
            versao, FavoritosConta.Ativos(linhas)));
    }

    // PUT da lista completa. Sem unir, versaoBase velha e conflito e
    // devolve a lista atual para o app se atualizar. Com unir
    // (primeiro login) junta local e servidor ignorando a base.
    // Transacao com trava da conta serializa dois aparelhos.
    public async Task<ResultadoConta> SalvarFavoritosAsync(
        string? token, SalvarFavoritosRequest pedido, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");
        if (pedido.VersaoBase < 0)
            return new(Erros: ["versaoBase invalida."]);

        var agora = Clock.GetUtcNow();
        var erros = FavoritosConta.Validar(
            pedido.Favoritos, agora, out var validados);
        if (erros.Count > 0) return new(Erros: erros);

        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await TravarContaAsync(conta.Id, ct);
        var linhas = await db.ContasFavoritos
            .Where(f => f.ContaId == conta.Id)
            .ToListAsync(ct);
        var plano = FavoritosConta.Planejar(
            linhas, validados, pedido.Unir == true, pedido.VersaoBase,
            conta.Id, agora);
        var dto = new FavoritosContaDto(plano.Versao, plano.Favoritos);
        if (plano.Conflito)
            return new(
                Favoritos: dto, ConflitoVersao: true,
                Erro: "versao_desatualizada");

        db.ContasFavoritos.AddRange(plano.Novos);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new(Favoritos: dto);
    }

    public async Task<bool> SairAsync(string? token, CancellationToken ct)
    {
        var (_, sessao) = await ResolverSessaoAsync(token, ct);
        if (sessao is null) return false;
        sessao.RevogadoEm = Clock.GetUtcNow();
        await db.SaveChangesAsync(ct);
        return true;
    }

    // Apagar exige senha atual E codigo de recuperacao: sessao aberta
    // num celular desbloqueado nao basta. Conta antiga ainda sem
    // codigo recebe codigo_necessario para gerar um antes; codigo
    // errado e generico e nao apaga nada. No sucesso o codigo some
    // junto com o resto, na mesma transacao do soft delete.
    public async Task<ResultadoConta> ApagarAsync(
        string? token, ApagarContaRequest pedido, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");

        // Limite antes do hash e antes de conferir o codigo.
        var espera = limite.Consultar(
            $"apagar:{conta.Id}", 5, JanelaLogin);
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var codigoAtivo = await CodigoAtivoAsync(conta.Id, ct);
        if (codigoAtivo is null)
            return new(Erro: "codigo_necessario");

        if (!SenhaAtualPossivel(pedido.SenhaAtual))
        {
            limite.Registrar($"apagar:{conta.Id}", int.MaxValue, JanelaLogin);
            return new(Erro: "senha_incorreta");
        }
        var confere = await senhas.ConferirAsync(
            pedido.SenhaAtual!, conta.SenhaHash, ct);
        if (confere is null)
            return new(Erro: "limite_conta", RetryAfterSegundos: 5);
        if (confere != true)
        {
            limite.Registrar($"apagar:{conta.Id}", int.MaxValue, JanelaLogin);
            return new(Erro: "senha_incorreta");
        }
        if (!CodigoRecuperacaoConta.Conferir(
                pedido.CodigoRecuperacao, codigoAtivo.CodigoHash))
        {
            limite.Registrar($"apagar:{conta.Id}", int.MaxValue, JanelaLogin);
            return new(Erro: "codigo_invalido");
        }

        var agora = Clock.GetUtcNow();
        // Login e nome de exibicao ficam reservados: outra pessoa nao
        // pega nenhum dos dois para se passar pela conta apagada.
        var nomes = new[] { conta.NickNormalizado, conta.NomeExibicaoNormalizado }
            .Where(nome => !string.IsNullOrEmpty(nome))
            .Select(nome => nome!)
            .Distinct()
            .ToList();
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await TravarContaAsync(conta.Id, ct);
        await TravarNomesAsync(nomes, ct);

        foreach (var nome in nomes)
        {
            var reserva = await db.NicksReservados
                .FirstOrDefaultAsync(n => n.NickNormalizado == nome, ct);
            if (reserva is null)
            {
                db.NicksReservados.Add(new NickReservado
                {
                    NickNormalizado = nome,
                    ReservadoAte = agora.AddMonths(12),
                    CriadoEm = agora,
                });
            }
            else
            {
                reserva.ReservadoAte = agora.AddMonths(12);
                reserva.CriadoEm = agora;
            }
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
        conta.NomeExibicao = null;
        conta.NomeExibicaoNormalizado = null;
        conta.SenhaHash = null;
        conta.UltimoAcessoEm = null;
        conta.ApagadaEm = agora;
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new();
    }

    private static MinhaContaDto ContaDto(ContaUsuario conta) => new(
        conta.Nick!, conta.Nick!, conta.NomeExibicao, conta.CriadoEm);

    private static SessaoContaDto SessaoDto(
        ContaUsuario conta,
        (ContaSessao Registro, string Token) sessao,
        string? codigoRecuperacao) => new(
        conta.Nick!, conta.Nick!, conta.NomeExibicao,
        sessao.Token, sessao.Registro.ExpiraEm, codigoRecuperacao);

    // Um nome esta ocupado se e login de conta viva, nome de exibicao
    // de outra conta viva ou nome reservado de conta apagada. Na troca
    // do proprio nome, o nome de exibicao atual nao bloqueia (mudar so
    // a caixa vale), mas o proprio login bloqueia sempre.
    internal static bool NomeOcupado(
        string normalizado,
        Guid? contaId,
        IEnumerable<(Guid Id, string? NickNormalizado,
            string? NomeExibicaoNormalizado)> contas,
        bool reservado) =>
        reservado || contas.Any(conta =>
            conta.NickNormalizado == normalizado ||
            (conta.NomeExibicaoNormalizado == normalizado &&
             conta.Id != contaId));

    private async Task<bool> AlgumNomeOcupadoAsync(
        Guid? contaId, DateTimeOffset agora, CancellationToken ct,
        params string[] normalizados)
    {
        var contas = await db.ContasUsuarios
            .Where(c => c.ApagadaEm == null &&
                (normalizados.Contains(c.NickNormalizado) ||
                 normalizados.Contains(c.NomeExibicaoNormalizado)))
            .Select(c => new
            {
                c.Id,
                c.NickNormalizado,
                c.NomeExibicaoNormalizado,
            })
            .ToListAsync(ct);
        var reservados = await db.NicksReservados
            .Where(n => normalizados.Contains(n.NickNormalizado) &&
                        n.ReservadoAte > agora)
            .Select(n => n.NickNormalizado)
            .ToListAsync(ct);
        var linhas = contas
            .Select(c => (c.Id, c.NickNormalizado, c.NomeExibicaoNormalizado))
            .ToList();
        return normalizados.Any(nome => NomeOcupado(
            nome, contaId, linhas, reservados.Contains(nome)));
    }

    // Trava consultiva por nome normalizado ate o fim da transacao,
    // em ordem fixa para dois cadastros nao travarem um ao outro. E
    // ela que fecha a colisao cruzada login x nome de exibicao entre
    // cadastros simultaneos.
    private async Task TravarNomesAsync(
        IEnumerable<string> normalizados, CancellationToken ct)
    {
        foreach (var nome in normalizados
                     .Distinct().OrderBy(n => n, StringComparer.Ordinal))
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"SELECT pg_advisory_xact_lock(hashtextextended({"conta-nome:" + nome}, 0))",
                ct);
    }

    // Conta da sessao para servicos vizinhos (avaliacoes), sem expor
    // a sessao em si.
    internal async Task<ContaUsuario?> ResolverContaAsync(
        string? token, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        return conta;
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

    private async Task<ContaCodigoRecuperacao?> CodigoAtivoAsync(
        Guid contaId, CancellationToken ct) =>
        await db.ContasCodigosRecuperacao
            .Where(c => c.ContaId == contaId &&
                        c.UsadoEm == null && c.RevogadoEm == null)
            .OrderByDescending(c => c.CriadoEm)
            .FirstOrDefaultAsync(ct);

    private void RegistrarFalhaRecuperacao(string nick, Guid? instalacaoId)
    {
        limite.Registrar($"recuperar:nick:{nick}", int.MaxValue, JanelaLogin);
        if (instalacaoId is { } instalacao)
            limite.Registrar(
                $"recuperar:instalacao:{instalacao}", int.MaxValue, JanelaLogin);
        limite.Registrar("recuperar:global", int.MaxValue, JanelaLogin);
    }

    // Senha atual fora do tamanho que a criacao aceita nunca confere;
    // recusar antes do Argon2 economiza o servidor fraco.
    private static bool SenhaAtualPossivel(string? senha) =>
        !string.IsNullOrEmpty(senha) && senha.Length is >= 10 and <= 128;

    // Trava a linha da conta ate o fim da transacao para serializar
    // recuperar/regenerar/trocar/apagar da mesma conta.
    private async Task TravarContaAsync(Guid contaId, CancellationToken ct) =>
        await db.ContasUsuarios
            .FromSqlInterpolated(
                $"SELECT * FROM \"ContasUsuarios\" WHERE \"Id\" = {contaId} FOR UPDATE")
            .AsNoTracking()
            .FirstOrDefaultAsync(ct);

    private static (ContaCodigoRecuperacao Registro, string Codigo) NovoCodigo(
        Guid contaId, DateTimeOffset agora)
    {
        var codigo = CodigoRecuperacaoConta.Gerar();
        return (new ContaCodigoRecuperacao
        {
            Id = Guid.NewGuid(),
            ContaId = contaId,
            CodigoHash = CodigoRecuperacaoConta.Hash(codigo),
            CriadoEm = agora,
        }, codigo);
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)))
            .ToLowerInvariant();
}
