using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using Npgsql;
using NoPonto.Application.AdminEstrutura;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Application.EstruturaCurada;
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

    // Regressao do 500 em producao: criar o rascunho e depois mandar
    // o mesmo conteudo com publicar=true reutiliza a versao PENDENTE.
    // A troca da atual nao pode vir antes de marcar a versao VALIDA,
    // senao o trigger de imutabilidade da versao atual bloqueia.
    [Fact]
    public async Task CriarPublicandoReutilizaRascunhoPendenteEPublica()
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

        var publicada = await service.CriarVersaoAsync(cenario.PadraoId,
            new NovaVersaoPadraoAdminRequest
            {
                VersaoBaseId = cenario.VersaoBaseId,
                OcorrenciasParadaIds = [cenario.ParadaA, cenario.ParadaB, cenario.ParadaC],
                Justificativa = "publicar o mesmo conteudo", Publicar = true
            }, "sessao");
        Assert.True(publicada.Reutilizada);
        Assert.True(publicada.Publicada);
        Assert.Equal(rascunho.VersaoId, publicada.VersaoId);
        Assert.Equal(ResultadosValidacaoPadrao.Valida, publicada.ResultadoValidacao);

        await using var leitura = fixture.Db();
        Assert.Equal(rascunho.VersaoId, (await leitura.PadroesOperacionais.AsNoTracking()
            .SingleAsync(x => x.Id == cenario.PadraoId)).VersaoAtualId);
        var versao = await leitura.PadroesVersoes.AsNoTracking()
            .SingleAsync(x => x.Id == rascunho.VersaoId);
        Assert.Equal(ResultadosValidacaoPadrao.Valida, versao.ResultadoValidacao);
        Assert.NotNull(versao.PublicadoEmUtc);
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

    private async Task<Guid> CriarRascunhoAsync(
        AdminEstruturaService service, Cenario cenario, Guid versaoBaseId,
        IReadOnlyList<Guid> paradas)
    {
        var rascunho = await service.CriarVersaoAsync(cenario.PadraoId,
            new NovaVersaoPadraoAdminRequest
            {
                VersaoBaseId = versaoBaseId, OcorrenciasParadaIds = paradas,
                Justificativa = "rascunho para teste", Publicar = false
            }, "sessao");
        return rascunho.VersaoId;
    }

    [Fact]
    public async Task AtivarTesteConfirmaERecusaComCasEAuditoria()
    {
        var cenario = await SemearAsync();
        await using var db = fixture.Db();
        var service = new AdminEstruturaService(db);
        var rascunhoId = await CriarRascunhoAsync(service, cenario,
            cenario.VersaoBaseId, [cenario.ParadaA, cenario.ParadaB, cenario.ParadaC]);

        var casErrado = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.AtivarTesteVersaoAsync(cenario.PadraoId, rascunhoId,
                new AtivarTesteVersaoPadraoAdminRequest
                { VersaoEsperadaId = Guid.NewGuid(), Justificativa = "testar" }, "sessao"));
        Assert.Equal("versao_desatualizada", casErrado.Codigo);
        var jaAtual = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.AtivarTesteVersaoAsync(cenario.PadraoId, cenario.VersaoBaseId,
                new AtivarTesteVersaoPadraoAdminRequest
                { VersaoEsperadaId = cenario.VersaoBaseId, Justificativa = "testar" },
                "sessao"));
        Assert.Equal("versao_ja_atual", jaAtual.Codigo);

        // Sem duracaoMinutos vale o padrao de 10 minutos.
        var emTeste = await service.AtivarTesteVersaoAsync(cenario.PadraoId, rascunhoId,
            new AtivarTesteVersaoPadraoAdminRequest
            { VersaoEsperadaId = cenario.VersaoBaseId, Justificativa = "testar no mapa" },
            "sessao");
        Assert.Equal(rascunhoId, emTeste.VersaoAtualId);
        Assert.NotNull(emTeste.Teste);
        Assert.Equal(rascunhoId, emTeste.Teste!.VersaoId);
        Assert.Equal(cenario.VersaoBaseId, emTeste.Teste.VersaoAnteriorId);
        Assert.Equal(TimeSpan.FromMinutes(10),
            emTeste.Teste.ExpiraEmUtc - emTeste.Teste.IniciadoEmUtc);

        var duplicado = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.AtivarTesteVersaoAsync(cenario.PadraoId, cenario.VersaoBaseId,
                new AtivarTesteVersaoPadraoAdminRequest
                { VersaoEsperadaId = rascunhoId, Justificativa = "outro teste" }, "sessao"));
        Assert.Equal(409, duplicado.Status);
        Assert.Equal("teste_em_andamento", duplicado.Codigo);
        var publicar = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.PublicarVersaoAsync(cenario.PadraoId, cenario.VersaoBaseId,
                new PublicarVersaoPadraoAdminRequest
                { VersaoEsperadaId = rascunhoId, Justificativa = "publicar por cima" },
                "sessao"));
        Assert.Equal("teste_em_andamento", publicar.Codigo);

        var confirmado = await service.ConfirmarTesteAsync(cenario.PadraoId,
            new DecisaoTestePadraoAdminRequest { Justificativa = "ficou bom" }, "sessao");
        Assert.Equal(rascunhoId, confirmado.VersaoAtualId);
        Assert.Null(confirmado.Teste);

        var semTeste = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.ConfirmarTesteAsync(cenario.PadraoId,
                new DecisaoTestePadraoAdminRequest { Justificativa = "de novo" }, "sessao"));
        Assert.Equal("sem_teste_em_andamento", semTeste.Codigo);

        // Novo teste com a base, recusado: volta para a confirmada.
        await service.AtivarTesteVersaoAsync(cenario.PadraoId, cenario.VersaoBaseId,
            new AtivarTesteVersaoPadraoAdminRequest
            {
                VersaoEsperadaId = rascunhoId, Justificativa = "comparar de novo",
                DuracaoMinutos = 5
            }, "chave");
        var recusado = await service.RecusarTesteAsync(cenario.PadraoId,
            new DecisaoTestePadraoAdminRequest { Justificativa = "piorou" }, "chave");
        Assert.Equal(rascunhoId, recusado.VersaoAtualId);
        Assert.Null(recusado.Teste);

        await using var leitura = fixture.Db();
        var acoes = await leitura.AuditoriaAdminEstrutura.AsNoTracking()
            .Where(x => x.PadraoOperacionalId == cenario.PadraoId)
            .Select(x => x.Acao).ToListAsync();
        Assert.Contains(AcoesAuditoriaAdminEstrutura.VersaoTesteAtivada, acoes);
        Assert.Contains(AcoesAuditoriaAdminEstrutura.VersaoTesteConfirmada, acoes);
        Assert.Contains(AcoesAuditoriaAdminEstrutura.VersaoTesteRecusada, acoes);
    }

    [Fact]
    public async Task TesteExpiraSozinhoEVersaoRejeitadaNaoAtiva()
    {
        var cenario = await SemearAsync();
        await using var db = fixture.Db();
        var service = new AdminEstruturaService(db);
        var rascunhoId = await CriarRascunhoAsync(service, cenario,
            cenario.VersaoBaseId, [cenario.ParadaA, cenario.ParadaB, cenario.ParadaC]);

        await using (var escrita = fixture.Db())
        {
            escrita.PadroesVersoes.Add(new PadraoVersao
            {
                Id = Guid.NewGuid(), PadraoOperacionalId = cenario.PadraoId, Numero = 99,
                Geometria = new LineString(
                    [new Coordinate(-43.30, -22.90), new Coordinate(-43.20, -22.90)])
                    { SRID = 4326 },
                Topologia = TopologiasPadrao.Linear, ComprimentoMetros = 10250,
                HashEstrutural = Guid.NewGuid().ToString("N"),
                MetodoConstrucao = "TESTE", Confianca = 0, AlgoritmoVersao = "teste",
                ResultadoValidacao = ResultadosValidacaoPadrao.Rejeitada,
                CriadoEmUtc = DateTimeOffset.UtcNow
            });
            await escrita.SaveChangesAsync();
        }
        var rejeitadaId = await db.PadroesVersoes.AsNoTracking()
            .Where(x => x.PadraoOperacionalId == cenario.PadraoId
                && x.ResultadoValidacao == ResultadosValidacaoPadrao.Rejeitada)
            .Select(x => x.Id).SingleAsync();
        var rejeitada = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.AtivarTesteVersaoAsync(cenario.PadraoId, rejeitadaId,
                new AtivarTesteVersaoPadraoAdminRequest
                { VersaoEsperadaId = cenario.VersaoBaseId, Justificativa = "testar" },
                "sessao"));
        Assert.Equal("versao_rejeitada", rejeitada.Codigo);

        await service.AtivarTesteVersaoAsync(cenario.PadraoId, rascunhoId,
            new AtivarTesteVersaoPadraoAdminRequest
            {
                VersaoEsperadaId = cenario.VersaoBaseId, Justificativa = "testar",
                DuracaoMinutos = 1
            }, "sessao");
        // Varredura do worker com o relogio depois do prazo.
        var expirados = await service.ExpirarTestesVencidosAsync(
            DateTimeOffset.UtcNow.AddMinutes(2));
        Assert.Equal(1, expirados);
        var detalhe = await service.BuscarPadraoAsync(cenario.PadraoId);
        Assert.Equal(cenario.VersaoBaseId, detalhe.VersaoAtualId);
        Assert.Null(detalhe.Teste);

        await using var leitura = fixture.Db();
        var expiracao = await leitura.AuditoriaAdminEstrutura.AsNoTracking()
            .SingleAsync(x => x.PadraoOperacionalId == cenario.PadraoId
                && x.Acao == AcoesAuditoriaAdminEstrutura.VersaoTesteExpirada);
        Assert.Equal(AtoresAdminEstrutura.Sistema, expiracao.Ator);
        Assert.Null(expiracao.Justificativa);
        Assert.Equal(rascunhoId, expiracao.PadraoVersaoAnteriorId);
        Assert.Equal(cenario.VersaoBaseId, expiracao.PadraoVersaoNovaId);

        // Expiracao preguicosa: prazo vencido no banco, a leitura do
        // detalhe ja devolve a versao anterior.
        await service.AtivarTesteVersaoAsync(cenario.PadraoId, rascunhoId,
            new AtivarTesteVersaoPadraoAdminRequest
            { VersaoEsperadaId = cenario.VersaoBaseId, Justificativa = "testar de novo" },
            "sessao");
        await using (var escrita = fixture.Db())
        {
            var padrao = await escrita.PadroesOperacionais
                .SingleAsync(x => x.Id == cenario.PadraoId);
            padrao.TesteIniciadoEmUtc = DateTimeOffset.UtcNow.AddMinutes(-20);
            padrao.TesteExpiraEmUtc = DateTimeOffset.UtcNow.AddMinutes(-10);
            await escrita.SaveChangesAsync();
        }
        var preguicoso = await service.BuscarPadraoAsync(cenario.PadraoId);
        Assert.Equal(cenario.VersaoBaseId, preguicoso.VersaoAtualId);
        Assert.Null(preguicoso.Teste);
    }

    [Fact]
    public async Task AtualMudadaDuranteTesteNaoESobrescrita()
    {
        var cenario = await SemearAsync();
        await using var db = fixture.Db();
        var service = new AdminEstruturaService(db);
        var rascunhoId = await CriarRascunhoAsync(service, cenario,
            cenario.VersaoBaseId, [cenario.ParadaA, cenario.ParadaB, cenario.ParadaC]);
        var outraId = await CriarRascunhoAsync(service, cenario,
            cenario.VersaoBaseId, [cenario.ParadaB, cenario.ParadaC]);

        await service.AtivarTesteVersaoAsync(cenario.PadraoId, rascunhoId,
            new AtivarTesteVersaoPadraoAdminRequest
            { VersaoEsperadaId = cenario.VersaoBaseId, Justificativa = "testar" },
            "sessao");
        // Importacao troca a atual por fora durante o teste.
        await using (var escrita = fixture.Db())
        {
            var padrao = await escrita.PadroesOperacionais
                .SingleAsync(x => x.Id == cenario.PadraoId);
            padrao.VersaoAtualId = outraId;
            await escrita.SaveChangesAsync();
        }
        var confirmar = await Assert.ThrowsAsync<AdminEstruturaException>(() =>
            service.ConfirmarTesteAsync(cenario.PadraoId,
                new DecisaoTestePadraoAdminRequest { Justificativa = "confirmar" },
                "sessao"));
        Assert.Equal("versao_desatualizada", confirmar.Codigo);

        var expirados = await service.ExpirarTestesVencidosAsync(
            DateTimeOffset.UtcNow.AddMinutes(11));
        Assert.Equal(1, expirados);
        var detalhe = await service.BuscarPadraoAsync(cenario.PadraoId);
        Assert.Equal(outraId, detalhe.VersaoAtualId);
        Assert.Null(detalhe.Teste);
    }

    // Regressao: a importacao curada criava as 71 paradas de
    // VLT/metro sem nenhuma ligacao PoiParada, porque o recalculo
    // so rodava no lote de POIs e na edicao do painel. POI perto de
    // estacao importada tem que sair ligado do proprio ImportAsync.
    [Fact]
    public async Task ImportacaoCuradaLigaPoiPertoDaEstacaoImportada()
    {
        await using (var escrita = fixture.Db())
        {
            escrita.Pois.Add(new Poi
            {
                Id = Guid.NewGuid(), Nome = "Mercado da estacao",
                Categoria = "supermercado", Prioridade = 2,
                // Cerca de 50 m a leste da Antonio Carlos do VLT,
                // dentro do raio de 300 m da categoria.
                Localizacao = new Point(-43.1716, -22.9113) { SRID = 4326 }
            });
            await escrita.SaveChangesAsync();
        }

        await using var db = fixture.Db();
        var relatorio = await new EstruturaCuradaImportService(db).ImportAsync();
        Assert.Equal(71, relatorio.Paradas);
        Assert.True(relatorio.LigacoesPoiParada > 0);

        await using var leitura = fixture.Db();
        var estacao = await leitura.Paradas.AsNoTracking()
            .SingleAsync(x => x.Codigo == "VLT:antonio-carlos");
        var ligacao = await leitura.PoiParadas.AsNoTracking()
            .SingleAsync(x => x.ParadaId == estacao.Id);
        Assert.InRange(ligacao.DistanciaMetros, 1, 300);

        var admin = new AdminEstruturaService(leitura);
        var pois = await admin.ListarPoisAdminAsync(
            "Mercado", null, null, null, null, 1, 10, null);
        var poi = Assert.Single(pois.Itens);
        Assert.True(poi.QtdParadasLigadas >= 1);
    }
}
