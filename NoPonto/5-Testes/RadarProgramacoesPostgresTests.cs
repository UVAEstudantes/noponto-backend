using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;
using NoPonto.Application.Radar;
using NoPonto.API.Controllers;
using NoPonto.API.Extensions;
using NoPonto.Application.DTOs.EstruturaV2;
using NoPonto.Data.Repositories;
using Npgsql;
using StackExchange.Redis;
using Xunit;

namespace NoPonto.Tests;

public sealed class RadarProgramacoesPostgresFactAttribute : FactAttribute
{
    public RadarProgramacoesPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NOPONTO_RADAR_TEST_POSTGRES"))
            || string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("NOPONTO_RADAR_TEST_REDIS")))
            Skip = "Requer PostgreSQL e Redis descartáveis em loopback explicitamente configurados.";
    }
}

[Collection("RadarRedis")]
public sealed class RadarProgramacoesPostgresTests : IAsyncLifetime
{
    private string connection = "";
    private readonly string schema = "radar_test_" + Guid.NewGuid().ToString("N");
    private ConnectionMultiplexer? redis;
    private RadarRedisStore store = null!;
    private readonly TestClock clock = new();
    private readonly List<RadarRegistroResponse> owners = [];
    private readonly RadarCatalog catalog = new();
    private readonly IOptions<RadarOptions> options = Options.Create(new RadarOptions());

    private TransporteDbContext Db() => new(new DbContextOptionsBuilder<TransporteDbContext>()
        .UseNpgsql(connection, x => x.UseNetTopologySuite()).Options);
    private RadarService Radar(IRadarStore? target = null) => new(target ?? store, catalog, options);
    private RadarProgramacoesService Service(TransporteDbContext db)
        => new(Radar(), Radar(), new(db), clock);
    private RadarProgramacoesExecutor Executor(TransporteDbContext db, IRadarStore? target = null,
        IAvisosPushDispatcher? push = null)
        => new(db, new(db), Radar(), target ?? store, options, clock,
            NullLogger<RadarProgramacoesExecutor>.Instance, push);
    private static string Auth(RadarRegistroResponse owner) => "Bearer " + owner.Credencial;
    private RadarProgramacaoRequest Request(int hour = 8) => new()
    { Nome = "Trabalho", Fuso = "America/Sao_Paulo", HoraLocal = new(hour, 0), Dias = [DayOfWeek.Monday], Configuracao = RadarCatalog.Request() };

    public async Task InitializeAsync()
    {
        var raw = Environment.GetEnvironmentVariable("NOPONTO_RADAR_TEST_POSTGRES");
        var redisRaw = Environment.GetEnvironmentVariable("NOPONTO_RADAR_TEST_REDIS");
        if (string.IsNullOrWhiteSpace(raw) || string.IsNullOrWhiteSpace(redisRaw)) return;
        var pg = new NpgsqlConnectionStringBuilder(raw);
        Assert.True(IsLocal(pg.Host ?? ""));
        Assert.StartsWith("noponto_radar_test", pg.Database);
        pg.SearchPath = schema;
        connection = pg.ConnectionString;
        var config = ConfigurationOptions.Parse(redisRaw);
        Assert.All(config.EndPoints, ep => Assert.True(IsLocal(ep is DnsEndPoint dns ? dns.Host : ((IPEndPoint)ep).Address.ToString())));
        redis = await ConnectionMultiplexer.ConnectAsync(config);
        store = new(redis);
        await using var db = Db();
        await db.Database.ExecuteSqlRawAsync("CREATE SCHEMA \"" + schema + "\"");
        await db.Database.ExecuteSqlRawAsync("CREATE TABLE \"__EFMigrationsHistory\" (\"MigrationId\" varchar(150) PRIMARY KEY, \"ProductVersion\" varchar(32) NOT NULL)");
        var script = db.GetService<IMigrator>().GenerateScript("20261023014903_FormaPagamentoAparencia", "20261116180000_RadarProgramacoes");
        await db.Database.ExecuteSqlRawAsync(script);
    }

    private static bool IsLocal(string host) => host == "localhost" || IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip);
    private async Task<RadarRegistroResponse> Register()
    {
        var owner = await Radar().RegistrarAsync(default);
        owners.Add(owner);
        return owner;
    }

    public async Task DisposeAsync()
    {
        if (redis is null) return;
        foreach (var owner in owners) await store.ExecutarAsync(RadarService.Parse(Auth(owner)) with { Operacao = "revoke" }, default);
        await using var db = Db();
        var ids = await db.RadarProgramacaoExecucoes.Select(x => x.SessaoId).ToListAsync();
        foreach (var id in ids) await redis.GetDatabase().KeyDeleteAsync(RadarRedisStore.Prefix + "occurrence:" + id.ToString("N"));
        await db.Database.ExecuteSqlRawAsync("DROP SCHEMA \"" + schema + "\" CASCADE");
        await redis.DisposeAsync();
    }

    [RadarProgramacoesPostgresFact]
    public async Task CrudIsolaInstalacoesPreservaRevisaoEPausa()
    {
        var owner = await Register();
        var other = await Register();
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        Assert.Equal("ativa", p.Estado);
        Assert.Equal(DateTimeOffset.Parse("2026-11-16T11:00:00Z"), p.ProximaExecucaoUtc);
        Assert.Empty(await service.ListarAsync(Auth(other), default));
        Assert.Equal(404, (await Assert.ThrowsAsync<RadarException>(() => service.SalvarAsync(Auth(other), p.Id,
            Request() with { RevisaoEsperada = 1 }, default))).Status);
        Assert.Equal(409, (await Assert.ThrowsAsync<RadarException>(() => service.SalvarAsync(Auth(owner), p.Id,
            Request() with { RevisaoEsperada = 2 }, default))).Status);
        var paused = await service.SalvarAsync(Auth(owner), p.Id, Request() with { RevisaoEsperada = 1, Ativa = false }, default);
        Assert.Equal("pausada", paused.Estado);
        Assert.Null(paused.ProximaExecucaoUtc);
        Assert.Equal(2, paused.Revisao);
        await service.RemoverAsync(Auth(other), p.Id, 2, default);
        Assert.Single(await service.ListarAsync(Auth(owner), default));
        await service.RemoverAsync(Auth(owner), p.Id, 2, default);
        await service.RemoverAsync(Auth(owner), p.Id, 2, default);
        Assert.Empty(await service.ListarAsync(Auth(owner), default));
    }

    [RadarProgramacoesPostgresFact]
    public async Task DuasPrimeirasInclusoesConcorrentesNaoSobrepoem()
    {
        var owner = await Register();
        async Task<int> Save()
        {
            await using var db = Db();
            try { await Service(db).SalvarAsync(Auth(owner), null, Request(), default); return 201; }
            catch (RadarException e) { return e.Status; }
        }
        var results = await Task.WhenAll(Save(), Save());
        Assert.Equal(new[] { 201, 409 }, results.Order().ToArray());
        await using var verify = Db();
        Assert.Equal(1, await verify.RadarProgramacoes.CountAsync());
        await Service(verify).SalvarAsync(Auth(owner), null, Request(9), default);
        Assert.Equal(2, await verify.RadarProgramacoes.CountAsync());
    }

    [RadarProgramacoesPostgresFact]
    public async Task WorkerCriaSessaoRealUmaVezEAvancaRecorrencia()
    {
        var owner = await Register();
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        var occurrence = clock.Now.AddSeconds(-30);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, occurrence));
        db.ChangeTracker.Clear();
        await Task.WhenAll(Run(owner.InstalacaoId, p.Id), Run(owner.InstalacaoId, p.Id));
        var session = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.NotNull(session);
        Assert.Equal(RadarProgramacoesExecutor.SessaoId(p.Id, occurrence), session.SessaoId);
        Assert.Equal(occurrence.ToUnixTimeMilliseconds(), session.CriadaEm.ToUnixTimeMilliseconds());
        Assert.Equal(occurrence.AddHours(1).ToUnixTimeMilliseconds(), session.ExpiraEm.ToUnixTimeMilliseconds());
        Assert.Equal(RadarCatalog.Stop, session.ParadaId);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
        var saved = await db.RadarProgramacoes.SingleAsync();
        Assert.Equal("ativada_sem_push", saved.UltimoResultado);
        Assert.True(saved.ProximaExecucaoUtc > clock.Now);
        // Execucao nao incrementa a revisao da configuracao: editar com a
        // revisao que a lista ja tinha continua funcionando.
        Assert.Equal(p.Revisao, saved.Revisao);
    }

    private async Task Run(Guid owner, Guid id)
    {
        await using var db = Db();
        await Executor(db).ExecutarAsync(owner, id, default);
    }

    [RadarProgramacoesPostgresFact]
    public async Task FalhaDepoisDoRedisRecuperaMesmaSessaoSemRenovarPrazo()
    {
        var owner = await Register();
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        var occurrence = clock.Now.AddSeconds(-30);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, occurrence));
        db.ChangeTracker.Clear();
        await Assert.ThrowsAsync<IOException>(() => Executor(db, new FailAfterRedis(store)).ExecutarAsync(owner.InstalacaoId, p.Id, default));
        var first = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.NotNull(first);
        Assert.Empty(await db.RadarProgramacaoExecucoes.ToListAsync());
        await Run(owner.InstalacaoId, p.Id);
        var recovered = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(first.SessaoId, recovered!.SessaoId);
        Assert.Equal(first.ExpiraEm, recovered.ExpiraEm);
        Assert.Equal(first.Revisao, recovered.Revisao);
        Assert.Equal("ativada_sem_push", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
    }

    [RadarProgramacoesPostgresFact]
    public async Task SessaoManualConflitaSemSubstituirEDataUnicaFicaEmErro()
    {
        var owner = await Register();
        var manual = await Radar().ConfigurarAsync(Auth(owner), RadarCatalog.Request(), true, default);
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request() with { DataLocal = new(2026, 11, 16), Dias = [] }, default);
        clock.Now = DateTimeOffset.UtcNow;
        await db.RadarProgramacoes.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, clock.Now.AddSeconds(-1)));
        db.ChangeTracker.Clear();
        await Executor(db).ExecutarAsync(owner.InstalacaoId, p.Id, default);
        var current = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(manual.SessaoId, current!.SessaoId);
        Assert.Equal(manual.ExpiraEm, current.ExpiraEm);
        Assert.Equal("sessao_ja_ativa", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        // Data unica que nao ativou nao conclui: fica em erro visivel.
        Assert.Equal("erro", (await db.RadarProgramacoes.SingleAsync()).Estado);
    }

    [RadarProgramacoesPostgresFact]
    public async Task ExcluirEncerraSessaoDaPropriaOcorrenciaENaoAfetaOutra()
    {
        var owner = await Register();
        await using var db = Db();
        var service = Service(db);
        var a = await service.SalvarAsync(Auth(owner), null, Request(), default);
        var outra = await service.SalvarAsync(Auth(owner), null, Request(9), default);
        clock.Now = DateTimeOffset.UtcNow;
        var occurrence = clock.Now.AddSeconds(-30);
        await db.RadarProgramacoes.Where(x => x.Id == a.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, occurrence));
        db.ChangeTracker.Clear();
        await Run(owner.InstalacaoId, a.Id);
        var session = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal("ativa", session!.Estado);
        Assert.Equal(RadarProgramacoesExecutor.SessaoId(a.Id, occurrence), session.SessaoId);
        // Excluir outra programacao nao encerra a sessao desta ocorrencia.
        await service.RemoverAsync(Auth(owner), outra.Id, outra.Revisao, default);
        Assert.Equal("ativa", (await Radar().ConsultarAsync(Auth(owner), default))!.Estado);
        // Excluir a dona da ocorrencia encerra a sessao na hora, sem esperar expirar.
        var atual = await service.BuscarAsync(Auth(owner), a.Id, default);
        await service.RemoverAsync(Auth(owner), a.Id, atual.Revisao, default);
        var encerrada = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(session.SessaoId, encerrada!.SessaoId);
        Assert.Equal("encerrada", encerrada.Estado);
        Assert.Empty(await service.ListarAsync(Auth(owner), default));
    }

    [RadarProgramacoesPostgresFact]
    public async Task ExcluirNaoEncerraSessaoManual()
    {
        var owner = await Register();
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        var occurrence = clock.Now.AddSeconds(-30);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, occurrence));
        db.ChangeTracker.Clear();
        await Run(owner.InstalacaoId, p.Id);
        var daOcorrencia = await Radar().ConsultarAsync(Auth(owner), default);
        // Usuario encerra a sessao da ocorrencia e ativa uma manual no lugar.
        await Radar().EncerrarAsync(Auth(owner), daOcorrencia!.SessaoId, default);
        var manual = await Radar().ConfigurarAsync(Auth(owner), RadarCatalog.Request(), true, default);
        var atual = await service.BuscarAsync(Auth(owner), p.Id, default);
        await service.RemoverAsync(Auth(owner), p.Id, atual.Revisao, default);
        var corrente = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(manual.SessaoId, corrente!.SessaoId);
        Assert.Equal("ativa", corrente.Estado);
    }

    [RadarProgramacoesPostgresFact]
    public async Task PausarEncerraSessaoDaPropriaOcorrencia()
    {
        var owner = await Register();
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        var occurrence = clock.Now.AddSeconds(-30);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, occurrence));
        db.ChangeTracker.Clear();
        await Run(owner.InstalacaoId, p.Id);
        var session = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal("ativa", session!.Estado);
        var atual = await service.BuscarAsync(Auth(owner), p.Id, default);
        var pausada = await service.SalvarAsync(Auth(owner), p.Id,
            Request() with { RevisaoEsperada = atual.Revisao, Ativa = false }, default);
        Assert.Equal("pausada", pausada.Estado);
        var encerrada = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(session.SessaoId, encerrada!.SessaoId);
        Assert.Equal("encerrada", encerrada.Estado);
    }

    [RadarProgramacoesPostgresFact]
    public async Task RestAutenticaInstalacaoECobreCriacaoConsultaAtualizacaoERemocao()
    {
        var owner = await Register();
        var other = await Register();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Services.AddControllers().AddApplicationPart(typeof(RadarProgramacoesController).Assembly);
        builder.Services.AddRadar(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            { ["Radar:Enabled"] = "true" }).Build());
        builder.Services.AddDbContext<TransporteDbContext>(o => o.UseNpgsql(connection, x => x.UseNetTopologySuite()));
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddSingleton<IRadarStore>(store);
        builder.Services.AddSingleton<IEstruturaLeituraV2Repository>(catalog);
        await using var app = builder.Build();
        app.MapControllers();
        await app.StartAsync();
        var server = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>();
        using var client = new HttpClient { BaseAddress = new(server.Features
            .Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()!.Addresses.Single()) };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("radar/programacoes")).StatusCode);
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", Auth(owner));
        var created = await client.PostAsJsonAsync("radar/programacoes", Request());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(created.Headers.CacheControl!.NoStore);
        var location = created.Headers.Location!;
        var p = await created.Content.ReadFromJsonAsync<RadarProgramacaoResponse>();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(location)).StatusCode);
        client.DefaultRequestHeaders.Remove("Authorization");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", Auth(other));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(location)).StatusCode);
        Assert.Empty((await client.GetFromJsonAsync<RadarProgramacaoResponse[]>("radar/programacoes"))!);
        client.DefaultRequestHeaders.Remove("Authorization");
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", Auth(owner));
        var updated = await client.PutAsJsonAsync(location, Request() with { RevisaoEsperada = p!.Revisao, Ativa = false });
        Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        var paused = await updated.Content.ReadFromJsonAsync<RadarProgramacaoResponse>();
        Assert.Equal("pausada", paused!.Estado);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync(location + "?revisaoEsperada=" + paused.Revisao)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(location)).StatusCode);
    }

    [RadarProgramacoesPostgresFact]
    public async Task CredencialInvalidaNaoSuspendeProgramacaoEContextoInvalidoSuspende()
    {
        var revoked = await Register();
        var invalid = await Register();
        await using var db = Db();
        var a = await Service(db).SalvarAsync(Auth(revoked), null, Request(), default);
        var b = await Service(db).SalvarAsync(Auth(invalid), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        await db.RadarProgramacoes.ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, clock.Now.AddSeconds(-1)));
        db.ChangeTracker.Clear();
        await Radar().RevogarAsync(Auth(revoked), default);
        await Run(revoked.InstalacaoId, a.Id);
        catalog.Invalid = "parada";
        await Run(invalid.InstalacaoId, b.Id);
        var saved = await db.RadarProgramacoes.OrderBy(x => x.UltimoResultado).ToListAsync();
        // Credencial perdida (ex.: restart do Redis) e transitoria: segue ativa
        // e reagendada, sem criar sessao nesta ocorrencia.
        var semCredencial = Assert.Single(saved, p => p.UltimoResultado == "credencial_invalida");
        Assert.Equal("ativa", semCredencial.Estado);
        Assert.True(semCredencial.ProximaExecucaoUtc > clock.Now);
        // Contexto invalido continua suspendendo ate o usuario corrigir.
        var contextoInvalido = Assert.Single(saved, p => p.UltimoResultado == "parada_inexistente");
        Assert.Equal("erro", contextoInvalido.Estado);
        Assert.Null(contextoInvalido.ProximaExecucaoUtc);
        Assert.Null(await Radar().ConsultarAsync(Auth(invalid), default));
        Assert.Equal(2, await db.RadarProgramacaoExecucoes.CountAsync());
    }

    [RadarProgramacoesPostgresFact]
    public async Task OcorrenciaPerdidaNaoCriaBacklogEFalhaTransitoriaMantemPendente()
    {
        var owner = await Register();
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        await db.RadarProgramacoes.ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, clock.Now.AddHours(-2)));
        db.ChangeTracker.Clear();
        await Run(owner.InstalacaoId, p.Id);
        Assert.Equal("perdida", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        Assert.Null(await Radar().ConsultarAsync(Auth(owner), default));
        await db.RadarProgramacoes.ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, clock.Now.AddSeconds(-1)));
        db.ChangeTracker.Clear();
        var pending = await db.RadarProgramacoes.SingleAsync();
        await Assert.ThrowsAsync<RadarException>(() => Executor(db, new UnavailableStore()).ExecutarAsync(owner.InstalacaoId, p.Id, default));
        await using var verify = Db();
        Assert.Equal(pending.ProximaExecucaoUtc, (await verify.RadarProgramacoes.SingleAsync()).ProximaExecucaoUtc);
        Assert.Equal(1, await verify.RadarProgramacaoExecucoes.CountAsync());
        await Run(owner.InstalacaoId, p.Id);
        Assert.NotNull(await Radar().ConsultarAsync(Auth(owner), default));
        Assert.Equal(2, await verify.RadarProgramacaoExecucoes.CountAsync());
    }

    [RadarProgramacoesPostgresFact]
    public async Task PularOcorrenciaSilenciaSoUmaVezEExecutorReagenda()
    {
        var owner = await Register();
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        var ocorrencia = p.ProximaExecucaoUtc!.Value;
        // Ocorrencia diferente da proxima nao pula nada.
        var errada = await service.PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia.AddDays(1) }, default);
        Assert.False(errada.Pulada);
        var pulada = await service.PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia }, default);
        Assert.True(pulada.Pulada);
        Assert.Equal(ocorrencia, pulada.OcorrenciaUtc);
        // A proxima ja avanca na hora do pulo: a lista nao segue mostrando a
        // ocorrencia silenciada como proximo alerta.
        Assert.True(pulada.ProximaExecucaoUtc > ocorrencia);
        var aposPulo = await service.BuscarAsync(Auth(owner), p.Id, default);
        Assert.Equal(pulada.ProximaExecucaoUtc, aposPulo.ProximaExecucaoUtc);
        Assert.Equal(ocorrencia, aposPulo.UltimaOcorrenciaUtc);
        Assert.Equal("pulada", aposPulo.UltimoResultado);
        // Repetir com a mesma ocorrencia e idempotente: nao pula a seguinte.
        var repetida = await service.PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia }, default);
        Assert.True(repetida.Pulada);
        Assert.Equal(pulada.ProximaExecucaoUtc, repetida.ProximaExecucaoUtc);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
        // Na hora da ocorrencia silenciada o executor nao ativa sessao.
        clock.Now = ocorrencia.AddSeconds(30);
        await Run(owner.InstalacaoId, p.Id);
        Assert.Null(await Radar().ConsultarAsync(Auth(owner), default));
        var saved = await db.RadarProgramacoes.SingleAsync();
        Assert.Equal("ativa", saved.Estado);
        Assert.Equal("pulada", saved.UltimoResultado);
        Assert.Equal(pulada.ProximaExecucaoUtc, saved.ProximaExecucaoUtc);
        Assert.Equal("pulada", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        // Pausada: pular nao quebra e nao marca nada.
        var atual = await service.BuscarAsync(Auth(owner), p.Id, default);
        await service.SalvarAsync(Auth(owner), p.Id,
            Request() with { RevisaoEsperada = atual.Revisao, Ativa = false }, default);
        var pausada = await service.PularOcorrenciaAsync(Auth(owner), p.Id, null, default);
        Assert.False(pausada.Pulada);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
    }

    [RadarProgramacoesPostgresFact]
    public async Task PularDepoisDoInicioEncerraSessaoDaOcorrencia()
    {
        var owner = await Register();
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        var occurrence = clock.Now.AddSeconds(-30);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, occurrence));
        db.ChangeTracker.Clear();
        await Run(owner.InstalacaoId, p.Id);
        var session = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal("ativa", session!.Estado);
        Assert.Equal(RadarProgramacoesExecutor.SessaoId(p.Id, occurrence), session.SessaoId);
        var antes = await service.BuscarAsync(Auth(owner), p.Id, default);
        // Silenciar a ocorrencia ja ativada encerra a sessao dela na hora,
        // sem pular a seguinte nem reescrever o resultado registrado.
        var pulada = await service.PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = occurrence }, default);
        Assert.True(pulada.Pulada);
        Assert.Equal(antes.ProximaExecucaoUtc, pulada.ProximaExecucaoUtc);
        var encerrada = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(session.SessaoId, encerrada!.SessaoId);
        Assert.Equal("encerrada", encerrada.Estado);
        Assert.NotEqual("pulada", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
    }

    [RadarProgramacoesPostgresFact]
    public async Task PularNaoEncerraSessaoManual()
    {
        var owner = await Register();
        var manual = await Radar().ConfigurarAsync(Auth(owner), RadarCatalog.Request(), true, default);
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        var pulada = await service.PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = p.ProximaExecucaoUtc }, default);
        Assert.True(pulada.Pulada);
        Assert.True(pulada.ProximaExecucaoUtc > p.ProximaExecucaoUtc);
        var corrente = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(manual.SessaoId, corrente!.SessaoId);
        Assert.Equal("ativa", corrente.Estado);
    }

    private sealed class FakePush : IAvisosPushDispatcher
    {
        public List<(Guid InstalacaoId, string Titulo, string Mensagem, object Dados, DateTimeOffset ValidoAte, string? Categoria, string? Canal, bool PrioridadeAlta)> Avisos { get; } = [];
        public Task<AvisosPushResultado> EnviarAsync(string titulo, string mensagem, object dados,
            DateTimeOffset? validoAte, CancellationToken ct) => throw new NotSupportedException();
        public Task<AvisosPushResultado> EnviarParaInstalacoesAsync(IReadOnlyCollection<Guid> instalacoes,
            string titulo, string mensagem, object dados, CancellationToken ct) => throw new NotSupportedException();
        public Task<AvisosPushResultado> EnviarParaInstalacaoRadarAsync(Guid instalacaoId, string titulo,
            string mensagem, object dados, DateTimeOffset validoAte, string rotulo, CancellationToken ct,
            string? categoria = null, string? canal = null, bool prioridadeAlta = false)
        {
            Avisos.Add((instalacaoId, titulo, mensagem, dados, validoAte, categoria, canal, prioridadeAlta));
            return Task.FromResult(new AvisosPushResultado("enviado", 1, 1, 0));
        }
    }

    [RadarProgramacoesPostgresFact]
    public async Task AvisoPrevioMarcaOcorrenciaNaoDuplicaEExecucaoAtualizaResultado()
    {
        var owner = await Register();
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request(), default);
        var ocorrencia = p.ProximaExecucaoUtc!.Value;
        var push = new FakePush();
        // Fora da janela de 30 minutos nao avisa.
        clock.Now = ocorrencia.AddMinutes(-31);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        Assert.Empty(push.Avisos);
        // Dentro da janela avisa uma vez, mesmo repetindo (restart do worker).
        clock.Now = ocorrencia.AddMinutes(-30);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        var aviso = Assert.Single(push.Avisos);
        Assert.Equal(owner.InstalacaoId, aviso.InstalacaoId);
        Assert.Contains("Trabalho", aviso.Mensagem);
        Assert.Contains("08:00", aviso.Mensagem);
        Assert.Equal(ocorrencia, aviso.ValidoAte);
        Assert.Contains("radar-aviso-previo", JsonSerializer.Serialize(aviso.Dados));
        // Categoria sem hifen, canal proprio e prioridade alta: mesmo padrao
        // de entrega da notificacao do Radar ativo.
        Assert.Equal("radar_aviso_previo", aviso.Categoria);
        Assert.Equal("radar-aviso-previo-v1", aviso.Canal);
        Assert.True(aviso.PrioridadeAlta);
        Assert.Equal("aviso_previo", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        // Pular depois do aviso troca a marca e ja reagenda a seguinte;
        // na hora da ocorrencia o executor nao ativa sessao.
        var pulada = await Service(db).PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia }, default);
        Assert.True(pulada.Pulada);
        Assert.True(pulada.ProximaExecucaoUtc > ocorrencia);
        clock.Now = ocorrencia.AddSeconds(30);
        await Run(owner.InstalacaoId, p.Id);
        Assert.Null(await Radar().ConsultarAsync(Auth(owner), default));
        Assert.Equal("pulada", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        Assert.Equal("pulada", (await db.RadarProgramacoes.SingleAsync()).UltimoResultado);
    }

    private sealed class UnavailableStore : IRadarStore
    {
        public Task<RadarStoreResult> ExecutarAsync(RadarCommand command, CancellationToken ct)
            => Task.FromResult(new RadarStoreResult(503, "indisponivel"));
    }

    private sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.Parse("2026-11-16T00:00:00Z");
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FailAfterRedis(IRadarStore inner) : IRadarStore
    {
        public async Task<RadarStoreResult> ExecutarAsync(RadarCommand command, CancellationToken ct)
        {
            await inner.ExecutarAsync(command, ct);
            throw new IOException("Falha simulada após Redis, antes de commit PostgreSQL.");
        }
    }
}
