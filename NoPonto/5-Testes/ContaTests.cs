using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Conta;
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

    private sealed class RelogioManual(DateTimeOffset agora) : TimeProvider
    {
        public DateTimeOffset Agora { get; set; } = agora;
        public override DateTimeOffset GetUtcNow() => Agora;
    }
}
