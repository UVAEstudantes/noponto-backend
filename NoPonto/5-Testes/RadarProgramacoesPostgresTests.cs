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
    private readonly RadarTokenProtector protector = new();
    private RadarService Radar(IRadarStore? target = null) => new(target ?? store, catalog, options);
    private RadarProgramacoesService Service(TransporteDbContext db)
        => new(Radar(), Radar(), new(db), clock, protector,
            executor: Executor(db));
    private RadarProgramacoesExecutor Executor(TransporteDbContext db, IRadarStore? target = null,
        IAvisosPushDispatcher? push = null)
        => new(db, new(db), Radar(), target ?? store, options, clock,
            NullLogger<RadarProgramacoesExecutor>.Instance, protector, push);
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
    public async Task SessaoManualConflitaSemSubstituirEOcorrenciaAguardaNaJanela()
    {
        var owner = await Register();
        var manual = await Radar().ConfigurarAsync(Auth(owner), RadarCatalog.Request(), true, default);
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request() with { DataLocal = new(2026, 11, 16), Dias = [] }, default);
        clock.Now = DateTimeOffset.UtcNow;
        var ocorrencia = clock.Now.AddSeconds(-1);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id).ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, ocorrencia));
        db.ChangeTracker.Clear();
        await Executor(db).ExecutarAsync(owner.InstalacaoId, p.Id, default);
        var current = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(manual.SessaoId, current!.SessaoId);
        Assert.Equal(manual.ExpiraEm, current.ExpiraEm);
        Assert.Equal("manual", current.Origem);
        // Aguarda dentro da janela: proxima continua sendo esta ocorrencia
        // e o card mostra aguardando com o fim original.
        Assert.StartsWith("aguardando_sessao:",
            (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        var aguardando = await Service(db).BuscarAsync(Auth(owner), p.Id, default);
        Assert.Equal("aguardando", aguardando.EstadoOcorrencia);
        Assert.NotNull(aguardando.MotivoOcorrencia);
        Assert.Equal(ocorrencia, aguardando.UltimaOcorrenciaUtc);
        Assert.Equal(ocorrencia.AddHours(1), aguardando.FimOcorrenciaUtc);
        Assert.Equal("ativa", (await db.RadarProgramacoes.SingleAsync()).Estado);
        // Janela vencida com a sessao ainda ativa: nao executada com
        // motivo, e data unica fica em erro visivel.
        clock.Now = ocorrencia.AddMinutes(16);
        await Run(owner.InstalacaoId, p.Id);
        db.ChangeTracker.Clear();
        Assert.Equal("nao_executada_sessao_ativa",
            (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        Assert.Equal("erro", (await db.RadarProgramacoes.SingleAsync()).Estado);
        var naoExecutada = await Service(db).BuscarAsync(Auth(owner), p.Id, default);
        Assert.Equal("nao_executada", naoExecutada.EstadoOcorrencia);
        Assert.Contains("outro monitoramento", naoExecutada.MotivoOcorrencia);
        Assert.Equal(manual.SessaoId,
            (await Radar().ConsultarAsync(Auth(owner), default))!.SessaoId);
    }

    [RadarProgramacoesPostgresFact]
    public async Task OcorrenciaAguardandoAtivaQuandoSessaoLiberaComFimOriginal()
    {
        var owner = await Register();
        var manual = await Radar().ConfigurarAsync(Auth(owner), RadarCatalog.Request(), true, default);
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        var ocorrencia = clock.Now.AddSeconds(-30);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, ocorrencia));
        db.ChangeTracker.Clear();
        await Executor(db).ExecutarAsync(owner.InstalacaoId, p.Id, default);
        Assert.StartsWith("aguardando_sessao:",
            (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        // Libera a sessao unica e passa o intervalo de espera: ativa com
        // o fim original, sem iniciar duas vezes ao repetir.
        await Radar().EncerrarAsync(Auth(owner), manual.SessaoId, default);
        clock.Now = clock.Now.AddSeconds(31);
        await Run(owner.InstalacaoId, p.Id);
        await Run(owner.InstalacaoId, p.Id);
        var session = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(RadarProgramacoesExecutor.SessaoId(p.Id, ocorrencia), session!.SessaoId);
        Assert.Equal("programada", session.Origem);
        Assert.Equal(p.Id, session.ProgramacaoId);
        Assert.Equal(ocorrencia.AddHours(1).ToUnixTimeMilliseconds(),
            session.FimUtc.ToUnixTimeMilliseconds());
        Assert.True(session.InicioUtc >= ocorrencia);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
        var executando = await Service(db).BuscarAsync(Auth(owner), p.Id, default);
        Assert.Equal("executando", executando.EstadoOcorrencia);
        Assert.Equal(session.FimUtc, executando.FimOcorrenciaUtc);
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
        // Credencial perdida (ex.: restart do Redis) repete com backoff
        // dentro da janela, sem consumir a ocorrencia.
        db.ChangeTracker.Clear();
        var aguardando = await db.RadarProgramacoes.SingleAsync(x => x.Id == a.Id);
        Assert.StartsWith("aguardando_retry:", aguardando.UltimoResultado);
        Assert.Contains("credencial_invalida", aguardando.UltimoResultado);
        Assert.Equal("ativa", aguardando.Estado);
        // Janela vencida: falha registrada, programacao segue ativa para
        // a proxima ocorrencia.
        clock.Now = clock.Now.AddMinutes(16);
        await Run(revoked.InstalacaoId, a.Id);
        db.ChangeTracker.Clear();
        var saved = await db.RadarProgramacoes.ToListAsync();
        var semCredencial = Assert.Single(saved, p => p.UltimoResultado == "falhou_credencial_invalida");
        Assert.Equal("ativa", semCredencial.Estado);
        Assert.True(semCredencial.ProximaExecucaoUtc > clock.Now);
        // Contexto invalido e definitivo: suspende ate o usuario corrigir.
        var contextoInvalido = Assert.Single(saved, p => p.UltimoResultado == "falhou_parada_inexistente");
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
        Assert.Equal("nao_executada_janela_expirada",
            (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        Assert.Null(await Radar().ConsultarAsync(Auth(owner), default));
        await db.RadarProgramacoes.ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, clock.Now.AddSeconds(-1)));
        db.ChangeTracker.Clear();
        var pending = await db.RadarProgramacoes.SingleAsync();
        // Falha transitoria agenda retry com backoff, sem lancar nem
        // consumir a ocorrencia.
        await Executor(db, new UnavailableStore()).ExecutarAsync(owner.InstalacaoId, p.Id, default);
        await using var verify = Db();
        Assert.Equal(pending.ProximaExecucaoUtc, (await verify.RadarProgramacoes.SingleAsync()).ProximaExecucaoUtc);
        Assert.Equal(2, await verify.RadarProgramacaoExecucoes.CountAsync());
        Assert.StartsWith("aguardando_retry:",
            (await verify.RadarProgramacaoExecucoes.OrderBy(x => x.OcorrenciaUtc).LastAsync()).Resultado);
        // Antes do backoff nao repete; depois, ativa a mesma ocorrencia.
        await Run(owner.InstalacaoId, p.Id);
        Assert.Null(await Radar().ConsultarAsync(Auth(owner), default));
        clock.Now = clock.Now.AddMinutes(2);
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
        // Repetir com a mesma ocorrencia e idempotente: nao pula a seguinte.
        var repetida = await service.PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia }, default);
        Assert.True(repetida.Pulada);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
        // Sem ocorrenciaUtc nao pula nada: era o caminho que, repetido,
        // pulava a ocorrencia seguinte sem o usuario pedir.
        var semOcorrencia = await Assert.ThrowsAsync<RadarException>(() =>
            service.PularOcorrenciaAsync(Auth(owner), p.Id, null, default));
        Assert.Equal(400, semOcorrencia.Status);
        Assert.Equal("ocorrencia_obrigatoria", semOcorrencia.Codigo);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
        // Na hora da ocorrencia o executor nao ativa sessao e reagenda.
        clock.Now = ocorrencia.AddSeconds(30);
        await Run(owner.InstalacaoId, p.Id);
        Assert.Null(await Radar().ConsultarAsync(Auth(owner), default));
        var saved = await db.RadarProgramacoes.SingleAsync();
        Assert.Equal("ativa", saved.Estado);
        Assert.Equal("pulada", saved.UltimoResultado);
        Assert.True(saved.ProximaExecucaoUtc > ocorrencia);
        Assert.Equal("pulada", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        // Pausada: pular nao quebra e nao marca nada.
        var atual = await service.BuscarAsync(Auth(owner), p.Id, default);
        await service.SalvarAsync(Auth(owner), p.Id,
            Request() with { RevisaoEsperada = atual.Revisao, Ativa = false }, default);
        var pausada = await service.PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia }, default);
        Assert.False(pausada.Pulada);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
    }

    private sealed class FakePush : IAvisosPushDispatcher
    {
        // Resultados enfileirados por tentativa; vazio repete o sucesso.
        public Queue<AvisosPushResultado> Resultados { get; } = [];
        public List<(Guid InstalacaoId, string Titulo, string Mensagem, object Dados, DateTimeOffset ValidoAte, bool SomenteDados, bool PrioridadeAlta)> Avisos { get; } = [];
        public Task<AvisosPushResultado> EnviarAsync(string titulo, string mensagem, object dados,
            DateTimeOffset? validoAte, CancellationToken ct) => throw new NotSupportedException();
        public Task<AvisosPushResultado> EnviarParaInstalacoesAsync(IReadOnlyCollection<Guid> instalacoes,
            string titulo, string mensagem, object dados, CancellationToken ct) => throw new NotSupportedException();
        public Task<AvisosPushResultado> EnviarParaInstalacaoRadarAsync(Guid instalacaoId, string titulo,
            string mensagem, object dados, DateTimeOffset validoAte, string rotulo, CancellationToken ct,
            bool somenteDados = false, bool prioridadeAlta = false)
        {
            Avisos.Add((instalacaoId, titulo, mensagem, dados, validoAte, somenteDados, prioridadeAlta));
            return Task.FromResult(Resultados.Count > 0
                ? Resultados.Dequeue()
                : new AvisosPushResultado("enviado", 1, 1, 0));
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
        // Titulo curto com nome e horario, corpo curto: sem instrucao de
        // toque, porque tocar na notificacao ja abre a lista e a unica
        // acao registrada no app e Silenciar dessa vez.
        Assert.Equal("Trabalho · 08:00", aviso.Titulo);
        Assert.Equal("Radar Programado começa em 30 min", aviso.Mensagem);
        Assert.Equal(ocorrencia, aviso.ValidoAte);
        var dados = JsonSerializer.Serialize(aviso.Dados);
        Assert.Contains("radar-aviso-previo", dados);
        // Somente dados com prioridade alta, como o Radar ativo: titulo,
        // mensagem, categoria sem hifen, canal e rotulo viajam nos dados
        // para o app montar a notificacao com o botao de silenciar.
        Assert.True(aviso.SomenteDados);
        Assert.True(aviso.PrioridadeAlta);
        Assert.Contains("\"titulo\":", dados);
        Assert.Contains("\"mensagem\":", dados);
        Assert.Contains("\"categoryId\":\"radar_aviso_previo\"", dados);
        Assert.Contains("\"channelId\":\"radar-aviso-previo-v1\"", dados);
        Assert.Contains("\"rotulo\":\"radar-aviso-", dados);
        Assert.Equal("aviso_previo", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        // Silenciar com processo morto: token assinado do payload pula sem
        // credencial, repetir nao pula a seguinte e token adulterado da 401.
        var token = JsonDocument.Parse(dados).RootElement
            .GetProperty("silenciarToken").GetString()!;
        // Payload tambem carrega o token proprio do Antecipar e o fim
        // normal da sessao, sem mudar categoria/canal do aviso.
        var anteciparToken = JsonDocument.Parse(dados).RootElement
            .GetProperty("anteciparToken").GetString()!;
        Assert.NotEqual(token, anteciparToken);
        Assert.Contains("\"fimUtc\":", dados);
        var adulterado = await Assert.ThrowsAsync<RadarException>(() =>
            Service(db).PularOcorrenciaAssinadoAsync(p.Id,
                new() { OcorrenciaUtc = ocorrencia, Token = token + "x" }, default));
        Assert.Equal(401, adulterado.Status);
        var pulada = await Service(db).PularOcorrenciaAssinadoAsync(p.Id,
            new() { OcorrenciaUtc = ocorrencia, Token = token }, default);
        Assert.True(pulada.Pulada);
        var repetida = await Service(db).PularOcorrenciaAssinadoAsync(p.Id,
            new() { OcorrenciaUtc = ocorrencia, Token = token }, default);
        Assert.True(repetida.Pulada);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
        clock.Now = ocorrencia.AddSeconds(30);
        await Run(owner.InstalacaoId, p.Id);
        Assert.Null(await Radar().ConsultarAsync(Auth(owner), default));
        Assert.Equal("pulada", (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        Assert.Equal("pulada", (await db.RadarProgramacoes.SingleAsync()).UltimoResultado);
    }

    [RadarProgramacoesPostgresFact]
    public async Task AvisoPrevioComFalhaDefinitivaRepeteNaJanelaSemDuplicar()
    {
        var owner = await Register();
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request(), default);
        var ocorrencia = p.ProximaExecucaoUtc!.Value;
        var push = new FakePush();
        push.Resultados.Enqueue(new("sem_destinatarios", 0, 0, 0));
        push.Resultados.Enqueue(new("falhou", 1, 0, 1));
        // Primeira tentativa falha sem token: agenda retry, nao marca entregue.
        clock.Now = ocorrencia.AddMinutes(-30);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        Assert.Single(push.Avisos);
        db.ChangeTracker.Clear();
        Assert.StartsWith("aviso_previo_falha:1:",
            (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        // Antes da espera nao repete, mesmo com o worker chamando de novo.
        clock.Now = ocorrencia.AddMinutes(-29).AddSeconds(-30);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        Assert.Single(push.Avisos);
        // Segunda tentativa tambem falha; a terceira entrega e para.
        clock.Now = ocorrencia.AddMinutes(-28);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        Assert.Equal(2, push.Avisos.Count);
        clock.Now = ocorrencia.AddMinutes(-24);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        Assert.Equal(3, push.Avisos.Count);
        db.ChangeTracker.Clear();
        Assert.Equal("aviso_previo",
            (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        Assert.Equal(3, push.Avisos.Count);
    }

    [RadarProgramacoesPostgresFact]
    public async Task AvisoPrevioComFalhaAmbiguaNaoRepete()
    {
        var owner = await Register();
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request(), default);
        var ocorrencia = p.ProximaExecucaoUtc!.Value;
        var push = new FakePush();
        // Provedor pode ter aceito antes da falha: repetir duplicaria.
        push.Resultados.Enqueue(new("falhou", 1, 0, 1, Ambiguo: true));
        clock.Now = ocorrencia.AddMinutes(-30);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        clock.Now = ocorrencia.AddMinutes(-20);
        await Executor(db, push: push).AvisarAsync(owner.InstalacaoId, p.Id, default);
        Assert.Single(push.Avisos);
        db.ChangeTracker.Clear();
        Assert.Equal("aviso_previo",
            (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);
    }

    [RadarProgramacoesPostgresFact]
    public async Task AnteciparAtivaAgoraAteOFimNormalEExecutorNaoReativa()
    {
        var owner = await Register();
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        var ocorrencia = clock.Now.AddMinutes(20);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, ocorrencia));
        db.ChangeTracker.Clear();

        // Token de silenciar nao antecipa; token de antecipar ativa sem
        // credencial, com sessao ate o fim normal (ocorrencia + 1h).
        var silenciar = RadarAvisoPrevioToken.Criar(protector, owner.InstalacaoId, p.Id, ocorrencia);
        Assert.Equal(401, (await Assert.ThrowsAsync<RadarException>(() =>
            service.AnteciparOcorrenciaAssinadoAsync(p.Id,
                new() { OcorrenciaUtc = ocorrencia, Token = silenciar }, default))).Status);
        var token = RadarAvisoPrevioToken.Criar(protector, owner.InstalacaoId, p.Id, ocorrencia,
            RadarAvisoPrevioToken.AcaoAntecipar);
        var antecipada = await service.AnteciparOcorrenciaAssinadoAsync(p.Id,
            new() { OcorrenciaUtc = ocorrencia, Token = token }, default);
        Assert.Equal("ativada", antecipada.Status);
        Assert.Equal(ocorrencia.AddHours(1), antecipada.FimUtc);
        Assert.True(antecipada.InicioUtc < ocorrencia);
        Assert.True(antecipada.ProximaExecucaoUtc > ocorrencia);
        var session = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(RadarProgramacoesExecutor.SessaoId(p.Id, ocorrencia), session!.SessaoId);
        Assert.Equal(ocorrencia.AddHours(1).ToUnixTimeMilliseconds(),
            session.ExpiraEm.ToUnixTimeMilliseconds());

        // Repetir e idempotente: mesma sessao, mesmo fim, sem duplicar.
        var repetida = await service.AnteciparOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia }, default);
        Assert.Equal("ja_ativada", repetida.Status);
        Assert.Equal(session.SessaoId, repetida.SessaoId);
        Assert.Equal(antecipada.FimUtc, repetida.FimUtc);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());
        Assert.StartsWith("antecipada",
            (await db.RadarProgramacaoExecucoes.SingleAsync()).Resultado);

        // No horario original o executor nao reativa nem estende.
        clock.Now = ocorrencia.AddMinutes(1);
        await Run(owner.InstalacaoId, p.Id);
        var depois = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(session.SessaoId, depois!.SessaoId);
        Assert.Equal(session.ExpiraEm, depois.ExpiraEm);
        Assert.Equal(1, await db.RadarProgramacaoExecucoes.CountAsync());

        // Silenciar depois de antecipar encerra a sessao da ocorrencia.
        var pulada = await service.PularOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia }, default);
        Assert.True(pulada.Pulada);
        Assert.Equal("encerrada",
            (await Radar().ConsultarAsync(Auth(owner), default))!.Estado);
    }

    [RadarProgramacoesPostgresFact]
    public async Task AnteciparCedoDemaisOuComSessaoManualNaoConsomeOcorrencia()
    {
        var owner = await Register();
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        var ocorrencia = p.ProximaExecucaoUtc!.Value;
        // Antes da janela de 30 min nao antecipa nem marca nada.
        clock.Now = ocorrencia.AddMinutes(-31);
        var cedo = await service.AnteciparOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = ocorrencia }, default);
        Assert.Equal("cedo_demais", cedo.Status);
        Assert.Empty(await db.RadarProgramacaoExecucoes.ToListAsync());
        // Sessao manual ativa nao e substituida e a ocorrencia segue
        // pendente para o executor no horario original.
        clock.Now = DateTimeOffset.UtcNow;
        var proxima = clock.Now.AddMinutes(10);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, proxima));
        db.ChangeTracker.Clear();
        var manual = await Radar().ConfigurarAsync(Auth(owner), RadarCatalog.Request(), true, default);
        var conflito = await service.AnteciparOcorrenciaAsync(Auth(owner), p.Id,
            new() { OcorrenciaUtc = proxima }, default);
        Assert.Equal("sessao_ja_ativa", conflito.Status);
        Assert.Equal(manual.SessaoId,
            (await Radar().ConsultarAsync(Auth(owner), default))!.SessaoId);
        Assert.Equal(proxima,
            (await db.RadarProgramacoes.SingleAsync()).ProximaExecucaoUtc);
        Assert.Empty(await db.RadarProgramacaoExecucoes.ToListAsync());
    }

    [RadarProgramacoesPostgresFact]
    public async Task PadraoRepublicadoRemapeiaNaExecucaoSemCairEmErro()
    {
        var owner = await Register();
        await using var db = Db();
        var p = await Service(db).SalvarAsync(Auth(owner), null, Request(), default);
        // Padrao operacional republica depois de salvar: a versao salva
        // deixa de ser a atual, mas linha/sentido/parada seguem iguais.
        var novaVersao = Guid.NewGuid();
        catalog.VersaoAtual = novaVersao;
        try
        {
            clock.Now = DateTimeOffset.UtcNow;
            await db.RadarProgramacoes.Where(x => x.Id == p.Id)
                .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc,
                    clock.Now.AddSeconds(-30)));
            db.ChangeTracker.Clear();
            await Run(owner.InstalacaoId, p.Id);
            var session = await Radar().ConsultarAsync(Auth(owner), default);
            Assert.NotNull(session);
            Assert.Equal(novaVersao, Assert.Single(session.Contextos).PadraoVersaoId);
            var saved = await db.RadarProgramacoes.SingleAsync();
            Assert.Equal("ativa", saved.Estado);
            Assert.StartsWith("ativada", saved.UltimoResultado);
            Assert.Contains(novaVersao.ToString(), saved.Configuracao);
            Assert.True(saved.ProximaExecucaoUtc > clock.Now);
        }
        finally { catalog.VersaoAtual = null; }
    }

    [RadarProgramacoesPostgresFact]
    public async Task EditarDuranteSessaoAplicaPreservandoFimEEstruturalPedeConfirmacao()
    {
        var owner = await Register();
        await using var db = Db();
        var service = Service(db);
        var p = await service.SalvarAsync(Auth(owner), null, Request(), default);
        clock.Now = DateTimeOffset.UtcNow;
        var ocorrencia = clock.Now.AddSeconds(-30);
        await db.RadarProgramacoes.Where(x => x.Id == p.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(y => y.ProximaExecucaoUtc, ocorrencia));
        db.ChangeTracker.Clear();
        await Run(owner.InstalacaoId, p.Id);
        var session = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal("programada", session!.Origem);
        // Compativel: antecedencia entra na sessao corrente, fim igual.
        var compativel = await service.SalvarAsync(Auth(owner), p.Id,
            Request() with
            {
                RevisaoEsperada = p.Revisao,
                Configuracao = RadarCatalog.Request() with { AntecedenciaMinutos = 5 }
            }, default);
        Assert.True(compativel.AplicouNaSessaoAtiva);
        Assert.False(compativel.Estrutural);
        var depois = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(5, depois!.AntecedenciaMinutos);
        Assert.Equal(session.FimUtc, depois.FimUtc);
        Assert.Equal(session.InicioUtc, depois.InicioUtc);
        // Estrutural sem confirmacao: salva para as proximas, sessao fica.
        var duasLinhas = RadarCatalog.Request() with
        {
            AntecedenciaMinutos = 5,
            Contextos =
            [
                RadarCatalog.Request().Contextos[0],
                new(RadarCatalog.Line2, RadarCatalog.Direction2,
                    RadarCatalog.Pattern2, RadarCatalog.Version2)
            ],
            LinhasSelecionadas = [RadarCatalog.Line, RadarCatalog.Line2]
        };
        var estrutural = await service.SalvarAsync(Auth(owner), p.Id,
            Request() with { RevisaoEsperada = compativel.Revisao, Configuracao = duasLinhas },
            default);
        Assert.True(estrutural.Estrutural);
        Assert.False(estrutural.AplicouNaSessaoAtiva);
        Assert.Single((await Radar().ConsultarAsync(Auth(owner), default))!.LinhasSelecionadas);
        // Confirmando, a mesma edicao entra na sessao preservando o fim.
        var confirmada = await service.SalvarAsync(Auth(owner), p.Id,
            Request() with
            {
                RevisaoEsperada = estrutural.Revisao,
                Configuracao = duasLinhas,
                ConfirmarEstrutural = true
            }, default);
        Assert.True(confirmada.AplicouNaSessaoAtiva);
        var aplicada = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(2, aplicada!.LinhasSelecionadas.Length);
        Assert.Equal(session.FimUtc, aplicada.FimUtc);
        Assert.Equal("programada", aplicada.Origem);
        // Sessao manual de outra origem nao e tocada pela edicao.
        await Radar().EncerrarAsync(Auth(owner), aplicada.SessaoId, default);
        var manual = await Radar().ConfigurarAsync(Auth(owner), RadarCatalog.Request(), true, default);
        var outraOrigem = await service.SalvarAsync(Auth(owner), p.Id,
            Request() with
            {
                RevisaoEsperada = confirmada.Revisao,
                Configuracao = duasLinhas with { AntecedenciaMinutos = 7 }
            }, default);
        Assert.False(outraOrigem.AplicouNaSessaoAtiva);
        var manualDepois = await Radar().ConsultarAsync(Auth(owner), default);
        Assert.Equal(manual.SessaoId, manualDepois!.SessaoId);
        Assert.Equal(10, manualDepois.AntecedenciaMinutos);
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
