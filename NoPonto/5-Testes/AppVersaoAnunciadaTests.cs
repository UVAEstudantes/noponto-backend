using Microsoft.EntityFrameworkCore;
using NoPonto.API.Middlewares;
using NoPonto.Application.Avisos;
using NoPonto.Application.DTOs.Avisos;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Anuncio de versao pelo CI de APK: idempotencia do push, validacao do
// pedido, compatibilidade da leitura publica e traducao da consulta
// da versao vigente. O fluxo completo com banco fica para integracao
// com PostgreSQL descartavel; aqui so logica pura e SQL gerado.
public sealed class AppVersaoAnunciadaTests
{
    private static readonly DateTimeOffset Agora = new(2026, 12, 21, 18, 0, 0, TimeSpan.Zero);
    private const string Hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static AnunciarAppVersaoRequest Pedido(
        string? versao = "1.7.29-beta",
        string? url = "https://github.com/UVAEstudantes/noponto-frontend/releases/tag/v1.7.29-beta",
        string? urlApk = "https://github.com/UVAEstudantes/noponto-frontend/releases/download/v1.7.29-beta/noponto.apk",
        long? tamanho = 48_000_000,
        string? sha256 = Hash,
        bool anunciar = true) =>
        new(versao, url, urlApk, tamanho, sha256, anunciar);

    [Fact]
    public void PushSoDisparaUmaVezPorVersao()
    {
        // Versao nova anunciando: dispara. Mesma versao de novo, ja
        // carimbada: nao dispara, mesmo com anunciar=true (reexecucao
        // do workflow). Registro sem push ainda dispara na chamada
        // seguinte; anunciar=false nunca dispara.
        Assert.True(AvisosService.DeveDispararPush(anunciar: true, pushEnviadoEmUtc: null));
        Assert.False(AvisosService.DeveDispararPush(anunciar: true, pushEnviadoEmUtc: Agora));
        Assert.False(AvisosService.DeveDispararPush(anunciar: false, pushEnviadoEmUtc: null));
    }

    [Theory]
    [InlineData("enviado", true)]
    [InlineData("parcial", true)]
    [InlineData("sem_destinatarios", true)]
    [InlineData("bloqueado", false)]
    [InlineData("falhou", false)]
    public void PushQueNaoSaiuNaoCarimbaParaTentarDeNovo(string status, bool carimba) =>
        Assert.Equal(carimba, AvisosService.PushSaiu(status));

    [Fact]
    public void PedidoDoWorkflowAtualEValidoSemCamposNovos()
    {
        // Payload que o apk.yml ja manda: so versao, url e anunciar.
        var erros = AvisosService.ValidarAnuncio(new AnunciarAppVersaoRequest(
            "1.7.29-beta",
            "https://github.com/UVAEstudantes/noponto-frontend/releases/tag/v1.7.29-beta",
            Anunciar: true));
        Assert.Empty(erros);
        Assert.Empty(AvisosService.ValidarAnuncio(Pedido()));
    }

    [Fact]
    public void ValidacaoRejeitaPedidoInvalido()
    {
        Assert.NotEmpty(AvisosService.ValidarAnuncio(Pedido(versao: " ")));
        Assert.NotEmpty(AvisosService.ValidarAnuncio(Pedido(versao: new string('1', 41))));
        Assert.NotEmpty(AvisosService.ValidarAnuncio(Pedido(url: null)));
        Assert.NotEmpty(AvisosService.ValidarAnuncio(Pedido(url: "ftp://exemplo.invalid/app.apk")));
        Assert.NotEmpty(AvisosService.ValidarAnuncio(Pedido(urlApk: "nao-e-url")));
        Assert.NotEmpty(AvisosService.ValidarAnuncio(Pedido(tamanho: 0)));
        Assert.NotEmpty(AvisosService.ValidarAnuncio(Pedido(sha256: "abc")));
        Assert.NotEmpty(AvisosService.ValidarAnuncio(Pedido(sha256: new string('g', 64))));
    }

    [Fact]
    public void AplicarAnuncioNormalizaHashEDeduzUrlDoApk()
    {
        var registro = new AppVersaoAnunciada { Versao = "1.7.29-beta" };
        AvisosService.AplicarAnuncio(registro, Pedido(sha256: Hash.ToUpperInvariant()));
        Assert.Equal(Hash, registro.Sha256);
        Assert.EndsWith("noponto.apk", registro.UrlApk);

        // Url ja apontando para o APK vira tambem a url de download.
        var direto = new AppVersaoAnunciada { Versao = "1.7.30-beta" };
        AvisosService.AplicarAnuncio(direto, Pedido(
            url: "https://exemplo.invalid/noponto.apk", urlApk: null, tamanho: null, sha256: null));
        Assert.Equal("https://exemplo.invalid/noponto.apk", direto.UrlApk);

        // Chamada repetida sem os campos opcionais nao apaga o gravado.
        AvisosService.AplicarAnuncio(registro, Pedido(urlApk: null, tamanho: null, sha256: null));
        Assert.EndsWith("noponto.apk", registro.UrlApk);
        Assert.Equal(48_000_000, registro.TamanhoBytes);
        Assert.Equal(Hash, registro.Sha256);
    }

    [Fact]
    public void LeituraPublicaPrefereBancoECaiParaAmbiente()
    {
        var doAmbiente = new AppVersaoDto("1.7.28-beta", "1.7.0-beta", "https://exemplo.invalid");
        // Sem registro: contrato original, campos novos nulos.
        var semRegistro = AvisosService.MontarVersao(null, doAmbiente);
        Assert.Equal(doAmbiente, semRegistro);
        Assert.Null(semRegistro.UrlApk);
        Assert.Null(semRegistro.TamanhoBytes);
        Assert.Null(semRegistro.Sha256);

        var anunciada = new AppVersaoAnunciada
        {
            Versao = "1.7.29-beta",
            Url = "https://exemplo.invalid/release",
            UrlApk = "https://exemplo.invalid/noponto.apk",
            TamanhoBytes = 48_000_000,
            Sha256 = Hash,
        };
        var vigente = AvisosService.MontarVersao(anunciada, doAmbiente);
        Assert.Equal("1.7.29-beta", vigente.VersaoRecente);
        Assert.Equal("1.7.0-beta", vigente.VersaoMinimaSuportada);
        Assert.Equal("https://exemplo.invalid/release", vigente.UrlAtualizacao);
        Assert.Equal("https://exemplo.invalid/noponto.apk", vigente.UrlApk);
        Assert.Equal(48_000_000, vigente.TamanhoBytes);
        Assert.Equal(Hash, vigente.Sha256);
    }

    [Fact]
    public void RotaDeAnuncioExigeChaveAdminELeituraSeguePublica()
    {
        Assert.True(RotasAdministrativas.ExigeChaveAdmin("POST", "/admin/app-versao"));
        Assert.False(RotasAdministrativas.ExigeChaveAdmin("GET", "/app/versao"));
    }

    [Fact]
    public void ConsultaDaVersaoVigenteTraduzParaSql()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=127.0.0.1;Port=1;Database=not_opened", x => x.UseNetTopologySuite())
                .Options);
        var sql = db.AppVersoesAnunciadas.AsNoTracking()
            .OrderByDescending(v => v.CriadoEmUtc)
            .Take(1)
            .ToQueryString();
        Assert.Contains("AppVersoesAnunciadas", sql);
        Assert.Contains("ORDER BY", sql);
    }

    [Fact]
    public void ModeloTemIndiceUnicoPorVersao()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=127.0.0.1;Port=1;Database=not_opened", x => x.UseNetTopologySuite())
                .Options);
        var entidade = db.Model.FindEntityType(typeof(AppVersaoAnunciada));
        Assert.NotNull(entidade);
        Assert.Contains(entidade!.GetIndexes(),
            i => i.IsUnique && i.Properties.Any(p => p.Name == nameof(AppVersaoAnunciada.Versao)));
        // Snapshot em dia: sem mudanca pendente fora da migration.
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
