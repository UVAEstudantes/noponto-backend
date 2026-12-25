using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;
using Xunit;

namespace NoPonto.Tests;

// Conta com nick e senha: validacao, hash Argon2id, limite de
// tentativas e modelo das tabelas. Fluxo completo com banco fica
// para integracao com PostgreSQL descartavel.
public sealed class ContaTests
{
    [Theory]
    [InlineData("guilherme", "senha-boa-123", true)]
    [InlineData("gui_838", "outra-senha-boa", true)]
    [InlineData("ab", "senha-boa-123", false)]
    [InlineData("_gui", "senha-boa-123", false)]
    [InlineData("gui_", "senha-boa-123", false)]
    [InlineData("gui__838", "senha-boa-123", false)]
    [InlineData("guilherme!", "senha-boa-123", false)]
    [InlineData("admin", "senha-boa-123", false)]
    [InlineData("a_d_m_i_n", "senha-boa-123", false)]
    [InlineData("guilherme", "curta", false)]
    [InlineData("guilherme", "1234567890", false)]
    [InlineData("guilherme", "guilherme-123", false)]
    public void ValidacaoDeNickESenha(string nick, string senha, bool valido) =>
        Assert.Equal(valido, ContaService.Validar(nick, senha).Count == 0);

    [Fact]
    public async Task HashArgon2idConfereSenhaCertaERecusaErrada()
    {
        var senhas = new SenhaConta();
        var hash = await senhas.GerarHashAsync(
            "senha-boa-123", CancellationToken.None);
        Assert.NotNull(hash);
        Assert.StartsWith("argon2id$v1$m=65536,t=3,p=1$", hash);
        Assert.True(await senhas.ConferirAsync(
            "senha-boa-123", hash, CancellationToken.None));
        Assert.False(await senhas.ConferirAsync(
            "senha-errada-123", hash, CancellationToken.None));
        Assert.False(await senhas.ConferirAsync(
            "senha-boa-123", null, CancellationToken.None));
    }

    [Fact]
    public void LimiteEstouraNaJanelaELiberaDepois()
    {
        var agora = new DateTimeOffset(2026, 12, 25, 14, 0, 0, TimeSpan.Zero);
        var relogio = new RelogioManual(agora);
        var limite = new LimiteConta(relogio);
        Assert.Null(limite.Registrar("login:nick:gui", 2, TimeSpan.FromMinutes(15)));
        Assert.Null(limite.Registrar("login:nick:gui", 2, TimeSpan.FromMinutes(15)));
        Assert.NotNull(limite.Registrar("login:nick:gui", 2, TimeSpan.FromMinutes(15)));
        relogio.Agora = agora.AddMinutes(16);
        Assert.Null(limite.Consultar("login:nick:gui", 2, TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public void ModeloTemTabelasDaContaEProximasEtapas()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened", x => x.UseNetTopologySuite())
                .Options);
        var tabelas = db.Model.GetEntityTypes()
            .Select(e => e.GetTableName()).ToHashSet();
        Assert.Contains("ContasUsuarios", tabelas);
        Assert.Contains("ContasSessoes", tabelas);
        Assert.Contains("NicksReservados", tabelas);
        Assert.Contains("ContasCodigosRecuperacao", tabelas);
        Assert.Contains("ContasFavoritos", tabelas);
        Assert.Contains("ContasAvaliacoes", tabelas);
    }

    [Fact]
    public void CodigoDeRecuperacaoFormatoAlfabetoEHash()
    {
        Assert.Equal(31, CodigoRecuperacaoConta.Alfabeto.Length);
        Assert.DoesNotContain('0', CodigoRecuperacaoConta.Alfabeto);
        Assert.DoesNotContain('1', CodigoRecuperacaoConta.Alfabeto);
        Assert.DoesNotContain('I', CodigoRecuperacaoConta.Alfabeto);
        Assert.DoesNotContain('L', CodigoRecuperacaoConta.Alfabeto);
        Assert.DoesNotContain('O', CodigoRecuperacaoConta.Alfabeto);

        var codigo = CodigoRecuperacaoConta.Gerar();
        Assert.Matches(
            "^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", codigo);
        var normalizado = CodigoRecuperacaoConta.Normalizar(codigo);
        Assert.Equal(16, normalizado!.Length);
        // Com ou sem hifen, maiuscula ou minuscula: mesmo codigo.
        Assert.Equal(normalizado, CodigoRecuperacaoConta.Normalizar(
            codigo.Replace("-", "").ToLowerInvariant()));
        Assert.Equal(normalizado, CodigoRecuperacaoConta.Normalizar(
            codigo.Replace("-", " ")));

        var hash = CodigoRecuperacaoConta.Hash(codigo);
        Assert.Equal(64, hash.Length);
        Assert.True(CodigoRecuperacaoConta.Conferir(codigo, hash));
        Assert.True(CodigoRecuperacaoConta.Conferir(
            codigo.ToLowerInvariant(), hash));
        Assert.False(CodigoRecuperacaoConta.Conferir(
            CodigoRecuperacaoConta.Gerar(), hash));
        Assert.False(CodigoRecuperacaoConta.Conferir("curto", hash));
        Assert.False(CodigoRecuperacaoConta.Conferir(codigo, null));
        Assert.Null(CodigoRecuperacaoConta.Normalizar("OOOO-OOOO-OOOO-OOOO"));
        Assert.Null(CodigoRecuperacaoConta.Normalizar(null));
    }

    // Banco nao aberto de proposito: se a guarda nao barrar antes, a
    // chamada tenta conectar e o teste falha.
    private static ContaService ServicoSemBanco(LimiteConta limite)
    {
        var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened",
                    x => x.UseNetTopologySuite())
                .Options);
        return new ContaService(db, new SenhaConta(), limite);
    }

    [Fact]
    public async Task LoginComSenhaCurtaRecusaAntesDoHashEBanco()
    {
        var servico = ServicoSemBanco(new LimiteConta());
        var resultado = await servico.EntrarAsync(
            new EntrarContaRequest("guilherme", "curta", null),
            CancellationToken.None);
        Assert.Equal("credenciais_invalidas", resultado.Erro);
    }

    [Fact]
    public async Task RecuperarValidaNovaSenhaAntesDoCodigo()
    {
        var servico = ServicoSemBanco(new LimiteConta());
        var curta = await servico.RecuperarAsync(
            new RecuperarContaRequest("guilherme", "qualquer", "curta", null),
            CancellationToken.None);
        Assert.NotNull(curta.Erros);
        var comNick = await servico.RecuperarAsync(
            new RecuperarContaRequest(
                "guilherme", "qualquer", "guilherme-123", null),
            CancellationToken.None);
        Assert.NotNull(comNick.Erros);
    }

    [Fact]
    public async Task RecuperarRespeitaLimiteAntesDoBanco()
    {
        var limite = new LimiteConta();
        for (var i = 0; i < 5; i++)
            limite.Registrar(
                "recuperar:nick:guilherme", int.MaxValue,
                TimeSpan.FromMinutes(15));
        var servico = ServicoSemBanco(limite);
        var resultado = await servico.RecuperarAsync(
            new RecuperarContaRequest(
                "guilherme", "ABCD-EFGH-JKMN-PQRS", "senha-nova-123", null),
            CancellationToken.None);
        Assert.Equal("limite_conta", resultado.Erro);
        Assert.NotNull(resultado.RetryAfterSegundos);
    }

    private sealed class RelogioManual(DateTimeOffset agora) : TimeProvider
    {
        public DateTimeOffset Agora { get; set; } = agora;
        public override DateTimeOffset GetUtcNow() => Agora;
    }
}
