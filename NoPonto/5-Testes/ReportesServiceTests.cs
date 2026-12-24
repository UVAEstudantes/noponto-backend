using NoPonto.Application.DTOs.Reportes;
using NoPonto.Application.Reportes;
using Xunit;

namespace NoPonto.Tests;

public sealed class ReportesServiceTests
{
    [Fact]
    public void ValidacaoAceitaReporteCompleto()
    {
        var pedido = new CriarReporteRequest(
            "sugestao", "Mapa mais rapido", "Onibus nao passou",
            "1.6.0-beta", "android", "linha 855, parada A",
            ModeloAparelho: "Redmi Note 10 Pro", VersaoSistema: "Android 13",
            BateriaPercentual: 23, BateriaCarregando: false,
            ModoEconomiaBateria: true, TipoRede: "wifi",
            UltimaFuncionalidade: "mapa", FluxoLogs: "abriu mapa; tocou parada",
            PermissaoNotificacao: "concedida", Tema: "escuro",
            EscalaFonte: 1.15, TamanhoTela: "1080x2400");
        Assert.Empty(ReportesService.Validar(pedido));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidacaoAceitaTituloVazioGeradoNoServidor(string? titulo)
    {
        var pedido = new CriarReporteRequest(null, titulo, "Descricao", null, null, null);
        Assert.Empty(ReportesService.Validar(pedido));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void ValidacaoRejeitaTextoVazio(string? texto)
    {
        var pedido = new CriarReporteRequest(null, "Titulo", texto, null, null, null);
        Assert.NotEmpty(ReportesService.Validar(pedido));
    }

    [Fact]
    public void ValidacaoRejeitaCamposAcimaDoLimite()
    {
        var pedido = new CriarReporteRequest(
            "problema", new string('a', 121), new string('b', 1001),
            new string('c', 41), new string('d', 41), new string('e', 501),
            ModeloAparelho: new string('f', 81), VersaoSistema: new string('g', 41),
            BateriaPercentual: 101, TipoRede: "satelite",
            UltimaFuncionalidade: new string('h', 121),
            FluxoLogs: new string('i', 4001),
            PermissaoNotificacao: new string('j', 31), Tema: "azul",
            EscalaFonte: 4, TamanhoTela: new string('k', 31));
        Assert.Equal(15, ReportesService.Validar(pedido).Count);
    }

    [Theory]
    [InlineData("problema", true)]
    [InlineData("SUGESTAO", true)]
    [InlineData("pergunta", true)]
    [InlineData("linha_faltando", true)]
    [InlineData(" outro ", true)]
    [InlineData("elogio", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void TipoValidoSomenteOsCinco(string? tipo, bool esperado) =>
        Assert.Equal(esperado, ReportesService.TipoValido(tipo));

    [Fact]
    public void ValidacaoRejeitaTipoInvalido()
    {
        var pedido = new CriarReporteRequest(
            "elogio", "Titulo", "Descricao", null, null, null);
        Assert.NotEmpty(ReportesService.Validar(pedido));
    }

    [Theory]
    [InlineData(null, "problema")]
    [InlineData("", "problema")]
    [InlineData(" SUGESTAO ", "sugestao")]
    [InlineData("outro", "outro")]
    public void NormalizarTipoAplicaPadrao(string? tipo, string esperado) =>
        Assert.Equal(esperado, ReportesService.NormalizarTipo(tipo));

    [Theory]
    [InlineData("novo", true)]
    [InlineData("LIDO", true)]
    [InlineData(" resolvido ", true)]
    [InlineData("fechado", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void EstadoValidoSomenteOsTres(string? estado, bool esperado) =>
        Assert.Equal(esperado, ReportesService.EstadoValido(estado));

    [Fact]
    public async Task CriarSemBancoRetornaErroSemLancar()
    {
        var servico = new ReportesService();
        var resultado = await servico.CriarAsync(
            new CriarReporteRequest(null, "Titulo", "Problema", null, null, null));
        Assert.Null(resultado.Criado);
        Assert.NotEmpty(resultado.Erros);
        Assert.Null(resultado.RetryAfterSegundos);
    }

    [Fact]
    public void ValidacaoRejeitaChaveIdempotenciaInvalida()
    {
        var pedido = new CriarReporteRequest(
            "problema", "Titulo", "Descricao", null, null, null,
            ChaveIdempotencia: "nao-e-uuid");
        Assert.NotEmpty(ReportesService.Validar(pedido));
        Assert.NotEmpty(ReportesService.Validar(
            pedido with { ChaveIdempotencia = Guid.Empty.ToString() }));
        Assert.Empty(ReportesService.Validar(
            pedido with { ChaveIdempotencia = Guid.NewGuid().ToString() }));
    }

    private sealed class IdempotenciaFake : IReportesIdempotencia
    {
        public Guid? Existente;
        public bool Reservada = true;
        public Task<Guid?> BuscarAsync(string chaveHash, CancellationToken ct = default)
            => Task.FromResult(Existente);
        public Task<bool> ReservarAsync(string chaveHash, CancellationToken ct = default)
            => Task.FromResult(Reservada);
        public Task ConfirmarAsync(string chaveHash, Guid reporteId, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task LiberarAsync(string chaveHash, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task RetryComMesmaChaveDevolveOriginalSemCriarOutro()
    {
        var original = Guid.NewGuid();
        var servico = new ReportesService(
            idempotencia: new IdempotenciaFake { Existente = original });
        var resultado = await servico.CriarAsync(new CriarReporteRequest(
            null, "Titulo", "Problema", null, null, null,
            ChaveIdempotencia: Guid.NewGuid().ToString()));
        Assert.Equal(original.ToString(), resultado.Criado!.Id);
        Assert.True(resultado.Criado.Duplicado);
        Assert.Null(resultado.RetryAfterSegundos);
    }

    [Fact]
    public void LimitePorInstalacaoLiberaNaJanelaCerta()
    {
        var agora = DateTimeOffset.Parse("2026-12-17T12:00:00Z");
        var limites = new ReportesOptions();
        // Quatro na ultima hora: ainda pode enviar o quinto.
        var quatro = Enumerable.Range(0, 4)
            .Select(i => agora.AddMinutes(-10 - i)).ToList();
        Assert.Null(ReportesService.AvaliarLimiteInstalacao(quatro, agora, limites));
        // Cinco na ultima hora: espera o mais antigo dos cinco sair.
        var cinco = quatro.Append(agora.AddMinutes(-50)).ToList();
        Assert.Equal(600, ReportesService.AvaliarLimiteInstalacao(cinco, agora, limites));
        // Quinze no dia fora da ultima hora: limite diario manda.
        var quinze = Enumerable.Range(0, 15)
            .Select(i => agora.AddHours(-2 - i)).ToList();
        Assert.Equal(8 * 3600,
            ReportesService.AvaliarLimiteInstalacao(quinze, agora, limites));
        // Sem historico nunca limita.
        Assert.Null(ReportesService.AvaliarLimiteInstalacao([], agora, limites));
    }

    [Fact]
    public void HashIdempotenciaSeparaInstalacoes()
    {
        var chave = Guid.NewGuid();
        Assert.NotEqual(
            ReportesIdempotenciaRedis.Hash(Guid.NewGuid(), chave),
            ReportesIdempotenciaRedis.Hash(Guid.NewGuid(), chave));
        var instalacao = Guid.NewGuid();
        Assert.Equal(
            ReportesIdempotenciaRedis.Hash(instalacao, chave),
            ReportesIdempotenciaRedis.Hash(instalacao, chave));
    }

    [Fact]
    public void ValidacaoRejeitaInstalacaoInvalida()
    {
        var pedido = new CriarReporteRequest(
            "problema", "Titulo", "Descricao", null, null, null, "nao-e-uuid");
        Assert.NotEmpty(ReportesService.Validar(pedido));
        var valido = pedido with { InstalacaoId = Guid.NewGuid().ToString() };
        Assert.Empty(ReportesService.Validar(valido));
    }

    [Fact]
    public void InstalacoesDevParseiaListaSeparadaPorVirgula()
    {
        var a = Guid.NewGuid();
        var opcoes = new ReportesOptions { InstalacoesDev = $"{a}, invalido, {a}" };
        Assert.Equal([a], opcoes.InstalacoesDevValidas());
        Assert.Empty(new ReportesOptions().InstalacoesDevValidas());
    }
}
