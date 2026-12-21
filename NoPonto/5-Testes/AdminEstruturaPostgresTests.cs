using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Npgsql;
using NoPonto.Application.AdminEstrutura;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Application.Tarifas;
using NoPonto.Data.Tarifas;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

[CollectionDefinition("Admin Estrutura PostgreSQL")]
public sealed class AdminEstruturaPostgresCollection
    : ICollectionFixture<AdminEstruturaPostgresFixture> { }

/// <summary>
/// Somente banco descartavel explicito, loopback e nome prefixado.
/// Nunca le configuracao da API. Exige PostGIS no banco de teste.
/// </summary>
public sealed class AdminEstruturaPostgresFixture : IAsyncLifetime
{
    public string Connection { get; private set; } = "";
    public TransporteDbContext Db() => new(new DbContextOptionsBuilder<TransporteDbContext>()
        .UseNpgsql(Connection, x => { x.UseNetTopologySuite(); x.CommandTimeout(120); }).Options);

    public async Task InitializeAsync()
    {
        var raw = Environment.GetEnvironmentVariable("ESTRUTURA_ADMIN_TEST_CONNECTION")
            ?? throw new InvalidOperationException(
                "Defina ESTRUTURA_ADMIN_TEST_CONNECTION para banco PostgreSQL descartavel.");
        var options = new NpgsqlConnectionStringBuilder(raw);
        if (options.Host is not ("localhost" or "127.0.0.1")
            || !options.Database!.StartsWith("noponto_estrutura_", StringComparison.Ordinal))
            throw new InvalidOperationException(
                "Fixture exige loopback e database noponto_estrutura_* dedicado.");
        Connection = options.ConnectionString;
        await using var db = Db();
        if ((await db.Database.GetAppliedMigrationsAsync()).Any())
            throw new InvalidOperationException("Fixture exige banco novo vazio.");
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;
}

[Collection("Admin Estrutura PostgreSQL")]
public sealed class AdminEstruturaPostgresTests(AdminEstruturaPostgresFixture fixture)
{
    private sealed record Cenario(
        Guid ModalId, Guid LinhaId, Guid PadraoId, Guid VersaoBaseId,
        Guid ParadaA, Guid ParadaB, Guid ParadaC);

    // Linha reta leste-oeste com duas paradas na versao base e uma
    // terceira perto do tracado para entrar na versao nova.
    private async Task<Cenario> SemearAsync()
    {
        await using var db = fixture.Db();
        var modal = new Modal { Id = Guid.NewGuid(), Nome = "Ônibus" };
        var linha = new Linha
        {
            Id = Guid.NewGuid(), ModalId = modal.Id,
            Codigo = Guid.NewGuid().ToString("N")[..6], Nome = "Magarça x Centro"
        };
        var sentido = new Sentido { Id = Guid.NewGuid(), LinhaId = linha.Id, Nome = "Ida" };
        var padrao = new PadraoOperacional
        {
            Id = Guid.NewGuid(), SentidoId = sentido.Id,
            Chave = "principal", TipoServico = "REGULAR"
        };
        var versao = new PadraoVersao
        {
            Id = Guid.NewGuid(), PadraoOperacionalId = padrao.Id, Numero = 1,
            Geometria = new LineString(
                [new Coordinate(-43.30, -22.90), new Coordinate(-43.20, -22.90)]) { SRID = 4326 },
            Topologia = TopologiasPadrao.Linear, ComprimentoMetros = 10250,
            HashEstrutural = Guid.NewGuid().ToString("N"),
            MetodoConstrucao = "GTFS_AUTORITATIVO", Confianca = 1,
            AlgoritmoVersao = "teste", ResultadoValidacao = ResultadosValidacaoPadrao.Valida,
            CriadoEmUtc = DateTimeOffset.UtcNow, PublicadoEmUtc = DateTimeOffset.UtcNow
        };
        padrao.VersaoAtualId = versao.Id;
        Parada NovaParada(string codigo, double lon, double lat) => new()
        {
            Id = Guid.NewGuid(), Codigo = codigo, Nome = $"Parada {codigo}",
            Localizacao = new Point(lon, lat) { SRID = 4326 }, ModalId = modal.Id
        };
        var a = NovaParada("A", -43.29, -22.90);
        var b = NovaParada("B", -43.25, -22.9002);
        var c = NovaParada("C", -43.21, -22.90);
        db.AddRange(modal, linha, sentido, padrao, versao, a, b, c);
        db.OcorrenciasParadasPadroes.AddRange(
            new OcorrenciaParadaPadrao
            {
                Id = Guid.NewGuid(), PadraoVersaoId = versao.Id, ParadaId = a.Id,
                Ordem = 1, PosicaoTracado = 0.1, DistanciaAcumuladaMetros = 1025
            },
            new OcorrenciaParadaPadrao
            {
                Id = Guid.NewGuid(), PadraoVersaoId = versao.Id, ParadaId = c.Id,
                Ordem = 2, PosicaoTracado = 0.9, DistanciaAcumuladaMetros = 9225
            });
        await db.SaveChangesAsync();
        return new Cenario(modal.Id, linha.Id, padrao.Id, versao.Id, a.Id, b.Id, c.Id);
    }

    [Fact]
    public async Task CriarVersaoPublicandoTrocaAtualComCasOverrideEAuditoria()
    {
        var cenario = await SemearAsync();
        await using var db = fixture.Db();
        var service = new AdminEstruturaService(db);

        var casErrado = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.CriarVersaoAsync(cenario.PadraoId, new NovaVersaoPadraoAdminRequest
            {
                VersaoBaseId = Guid.NewGuid(), Justificativa = "incluir parada B",
                Publicar = true
            }, "sessao"));
        Assert.Equal(409, casErrado.Status);

        var resposta = await service.CriarVersaoAsync(cenario.PadraoId,
            new NovaVersaoPadraoAdminRequest
            {
                VersaoBaseId = cenario.VersaoBaseId,
                OcorrenciasParadaIds = [cenario.ParadaA, cenario.ParadaB, cenario.ParadaC],
                Justificativa = "incluir parada B", Publicar = true
            }, "sessao");
        Assert.Equal(2, resposta.Numero);
        Assert.False(resposta.Reutilizada);
        Assert.True(resposta.Publicada);
        Assert.Equal([cenario.ParadaB], resposta.Diff.Incluir);
        Assert.Equal(3, resposta.QtdParadas);

        await using var leitura = fixture.Db();
        var padrao = await leitura.PadroesOperacionais.AsNoTracking()
            .SingleAsync(x => x.Id == cenario.PadraoId);
        Assert.Equal(resposta.VersaoId, padrao.VersaoAtualId);
        var overrideAtivo = await leitura.OverridesOcorrenciasPadroes.AsNoTracking()
            .SingleAsync(x => x.PadraoOperacionalId == cenario.PadraoId
                && x.ObsoletoEmUtc == null);
        Assert.Equal(AcoesOverrideOcorrencia.Incluir, overrideAtivo.Acao);
        Assert.Equal(2, overrideAtivo.OrdemDesejada);
        var auditoria = await service.ListarAuditoriaAsync(
            cenario.LinhaId, null, null, null, null, null);
        Assert.Equal(1, auditoria.TotalRegistros);
        Assert.Equal(AcoesAuditoriaAdminEstrutura.VersaoCriadaPublicada, auditoria.Itens[0].Acao);
        Assert.Equal("sessao", auditoria.Itens[0].Ator);

        // Repetir o mesmo conteudo reutiliza a versao, sem duplicar.
        var repetida = await service.CriarVersaoAsync(cenario.PadraoId,
            new NovaVersaoPadraoAdminRequest
            {
                VersaoBaseId = resposta.VersaoId,
                OcorrenciasParadaIds = [cenario.ParadaA, cenario.ParadaB, cenario.ParadaC],
                Justificativa = "repetir sem mudar", Publicar = true
            }, "chave");
        Assert.True(repetida.Reutilizada);
        Assert.Equal(resposta.VersaoId, repetida.VersaoId);
    }

    [Fact]
    public async Task RascunhoNaoPublicaEPublicarFazRollback()
    {
        var cenario = await SemearAsync();
        await using var db = fixture.Db();
        var service = new AdminEstruturaService(db);
        var rascunho = await service.CriarVersaoAsync(cenario.PadraoId,
            new NovaVersaoPadraoAdminRequest
            {
                VersaoBaseId = cenario.VersaoBaseId,
                OcorrenciasParadaIds = [cenario.ParadaA, cenario.ParadaB, cenario.ParadaC],
                Justificativa = "rascunho para revisar", Publicar = false
            }, "sessao");
        Assert.Equal(ResultadosValidacaoPadrao.Pendente, rascunho.ResultadoValidacao);

        await using var leitura = fixture.Db();
        Assert.Equal(cenario.VersaoBaseId, (await leitura.PadroesOperacionais.AsNoTracking()
            .SingleAsync(x => x.Id == cenario.PadraoId)).VersaoAtualId);

        var publicada = await service.PublicarVersaoAsync(cenario.PadraoId, rascunho.VersaoId,
            new PublicarVersaoPadraoAdminRequest
            {
                VersaoEsperadaId = cenario.VersaoBaseId, Justificativa = "publicar rascunho"
            }, "sessao");
        Assert.Equal(rascunho.VersaoId, publicada.VersaoAtualId);

        var rollback = await service.PublicarVersaoAsync(cenario.PadraoId, cenario.VersaoBaseId,
            new PublicarVersaoPadraoAdminRequest
            {
                VersaoEsperadaId = rascunho.VersaoId, Justificativa = "voltar para a base"
            }, "chave");
        Assert.Equal(cenario.VersaoBaseId, rollback.VersaoAtualId);
        Assert.Equal([cenario.ParadaB], rollback.Diff.Excluir);
    }

    [Fact]
    public async Task MoverPinoBloqueiaDistanciaGrandeEAudita()
    {
        var cenario = await SemearAsync();
        await using var db = fixture.Db();
        var service = new AdminEstruturaService(db);
        var bloqueado = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.MoverParadaAsync(cenario.ParadaA, new MoverParadaAdminRequest
            {
                Latitude = -22.87, Longitude = -43.29, Justificativa = "correcao grande"
            }, "sessao"));
        Assert.Equal("distancia_grande", bloqueado.Codigo);

        var movida = await service.MoverParadaAsync(cenario.ParadaA, new MoverParadaAdminRequest
        {
            Latitude = -22.9005, Longitude = -43.2905, Justificativa = "pino na calcada certa"
        }, "sessao");
        Assert.InRange(movida.DistanciaMovidaMetros, 50, 90);
        Assert.Single(movida.Impacto);
        var auditoria = await service.ListarAuditoriaAsync(
            null, null, cenario.ParadaA, null, null, null);
        Assert.Equal(1, auditoria.TotalRegistros);
    }

    [Fact]
    public async Task ListasPaginadasComBuscaSemAcentoEOrdenacao()
    {
        var cenario = await SemearAsync();
        await using var db = fixture.Db();
        var service = new AdminEstruturaService(db);
        var linhas = await service.ListarLinhasAsync(
            "magarca", cenario.ModalId, null, null, 1, 10, "-qtdParadas,codigo");
        Assert.Equal(1, linhas.TotalRegistros);
        Assert.Equal(2, linhas.Itens[0].QtdParadasVersaoAtual);
        Assert.Equal("Parada A", linhas.Itens[0].TerminalA);

        var tarifas = new TarifaService(db, new TarifasStore(db));
        await tarifas.DefinirAsync(null, cenario.LinhaId, 5.50m);
        var excecoes = await tarifas.ListarExcecoesAdminAsync(
            "magarca", null, "MANUAL", 1, 10, "-valor");
        Assert.Equal(1, excecoes.TotalRegistros);
        Assert.Equal((decimal?)5.50m, excecoes.Itens[0].Valor);

        var detalhe = await service.BuscarVersaoAsync(cenario.VersaoBaseId, "edicao");
        Assert.Equal(2, detalhe.TotalVertices);
        Assert.Equal(2, detalhe.Ocorrencias.Count);
        Assert.Equal("LineString", detalhe.Geometria.Type);
    }
}
