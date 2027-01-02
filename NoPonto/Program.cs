using DotNetEnv;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;
using Npgsql;
using NoPonto.API.Configuration;
using NoPonto.API.Hubs;
using NoPonto.API.Middlewares;
using NoPonto.Application.GPS;
using NoPonto.Application.PhysicalPresence;
using NoPonto.Application.DTOs.EstruturaV2;
using NoPonto.Application.Interfaces;
using NoPonto.Application.Services;
using NoPonto.Application.Services.BackgroundServices;
using NoPonto.Data.Interfaces;
using NoPonto.Data.Configuration;
using NoPonto.Data.Repositories;
using StackExchange.Redis;
using System.Net.Sockets;
using NoPonto.Application.GTFS;
using System.Reflection;
using NoPonto.Application.TremV2;
using NoPonto.Application.TremRealtime.Normalization;
using NoPonto.Application.TremRealtime.Options;
using NoPonto.Application.TremRealtime.Provider;
using NoPonto.Application.TremRealtime.Structural;
using NoPonto.Application.TremRealtime.Scheduling;
using NoPonto.Application.TremRealtime.Canary;
using NoPonto.Application.TremRealtime.Tracking;
using NoPonto.Application.TremRealtime.Topology;
using NoPonto.Application.TremRealtime.Correlation;
using NoPonto.Application.TremRealtime.RailRuntime;
using NoPonto.Application.TremSchedule;

if (args is ["--canonical-redis-self-test"])
{
    var host = Environment.GetEnvironmentVariable("REDIS_HOST") ?? throw new InvalidOperationException("Redis host required.");
    var port = int.Parse(Environment.GetEnvironmentVariable("REDIS_PORT") ?? throw new InvalidOperationException("Redis port required."));
    using var connection = await ConnectionMultiplexer.ConnectAsync(new ConfigurationOptions { EndPoints = { { host, port } } });
    await CanonicalRedisProbe.RunAsync(connection);
    return;
}

// Gera o hash da senha do painel para o .env, lendo a senha do terminal
// sem ela passar por chat nem ficar salva: dotnet NoPonto.dll --hash-senha-admin
if (args.Contains("--hash-senha-admin"))
{
    Console.Write("Senha do painel admin: ");
    var senha = Console.ReadLine();
    if (string.IsNullOrWhiteSpace(senha) || senha.Length < 12)
    {
        Console.Error.WriteLine("Senha com pelo menos 12 caracteres.");
        return;
    }
    Console.WriteLine("SEGURANCA__SENHA_ADMIN_HASH="
        + NoPonto.API.Seguranca.SessaoAdmin.GerarHash(senha));
    return;
}

// Deploy: verificar/aplicar migrations pendentes na imagem candidata,
// antes da troca da API. Nao sobe servidor nem hosted service e roda
// antes do Env.Load: o ambiente vem do docker run, sem procurar .env.
if (NoPonto.API.Configuration.DeployMigrationsCommand.IsRequested(args))
{
    Environment.ExitCode = await NoPonto.API.Configuration.DeployMigrationsCommand.ExecuteAsync(args);
    return;
}

Env.NoClobber().Load();

if (NoPonto.Application.Tarifas.TarifasImportCommand.IsRequested(args))
{
    Environment.ExitCode = await NoPonto.Application.Tarifas.TarifasImportCommand.ExecuteAsync(args);
    return;
}

if (StructuralImportCommand.IsRequested(args))
{
    Environment.ExitCode = await StructuralImportCommand.ExecuteAsync(args);
    return;
}

if (TremStructuralImportCommand.IsRequested(args))
{
    Environment.ExitCode = await TremStructuralImportCommand.ExecuteAsync(args);
    return;
}

if (RailScheduleImportCommand.IsRequested(args))
{
    Environment.ExitCode = await RailScheduleImportCommand.ExecuteAsync(args);
    return;
}

static int GetOptionalPositiveInt(string? value, int defaultValue, string key)
{
    if (string.IsNullOrWhiteSpace(value))
        return defaultValue;

    if (int.TryParse(value, out var parsed) && parsed > 0)
        return parsed;

    throw new Exception($"Configuração {key} inválida: '{value}'. Use inteiro positivo.");
}

var builder = WebApplication.CreateBuilder(args);
var externalApiEndpoints = new ExternalApiEndpoints(builder.Configuration);
builder.Services.AddSingleton(externalApiEndpoints);

var gpsHttpTimeoutSeconds = GetOptionalPositiveInt(
    builder.Configuration["GPS:HTTP_TIMEOUT_SECONDS"],
    defaultValue: 15,
    key: "GPS__HTTP_TIMEOUT_SECONDS");

var gpsHubRoute = builder.Configuration["GPS:HUB:ROUTE"] ?? "/hub/gps";
if (!gpsHubRoute.StartsWith('/'))
    gpsHubRoute = $"/{gpsHubRoute}";

builder.Services.AddControllers();
builder.Services.AddSingleton<NoPonto.API.Seguranca.SessaoAdmin>();
builder.Services.AddSingleton<NoPonto.API.Seguranca.LimiteLoginAdmin>();
builder.Services.AddSingleton<NoPonto.Application.Conta.SenhaConta>();
builder.Services.AddSingleton<NoPonto.Application.Conta.LimiteConta>();
builder.Services.AddScoped<NoPonto.Application.Conta.ContaService>();
builder.Services.AddScoped<NoPonto.Application.Conta.AvaliacoesConta>();
builder.Services.AddScoped<NoPonto.Application.Conta.DenunciasConta>();
builder.Services.AdicionarLimiteRequisicoes(builder.Configuration);
NoPonto.API.Extensions.RadarRegistration.AddRadar(builder.Services, builder.Configuration);
builder.Services.AddScoped<NoPonto.Data.Tarifas.TarifasStore>();
builder.Services.AddScoped<NoPonto.Application.Tarifas.TarifaService>();
builder.Services.AddScoped<NoPonto.Application.AdminEstrutura.AdminEstruturaService>();
builder.Services.AddScoped<NoPonto.Application.Rotas.CaminhadaRealService>();
builder.Services.AddHttpClient(
    NoPonto.Application.Rotas.CaminhadaRealService.NomeClienteHttp,
    cliente => cliente.Timeout = TimeSpan.FromSeconds(3));
builder.Services.AddScoped<NoPonto.Application.Clima.ClimaService>();
builder.Services.AddHttpClient(
    NoPonto.Application.Clima.ClimaService.NomeClienteHttp, cliente =>
    {
        cliente.Timeout = TimeSpan.FromSeconds(4);
        cliente.DefaultRequestHeaders.UserAgent.ParseAdd(
            "NoPonto/1.0 (clima das rotinas; cache por regiao e hora)");
    });
builder.Services.AddScoped<NoPonto.Application.Rotas.RotaDiretaService>();
builder.Services.AddScoped<NoPonto.Application.Rotas.BuscaLugaresService>();
builder.Services.AddHttpClient("nominatim-lugares", cliente =>
{
    cliente.Timeout = TimeSpan.FromSeconds(6);
    cliente.DefaultRequestHeaders.UserAgent.ParseAdd(
        "NoPonto/1.0 (painel admin; busca de lugares das rotas)");
});
builder.Services.AddScoped<NoPonto.Application.EstruturaCurada.EstruturaCuradaImportService>();
builder.Services.AddSingleton<NoPonto.Application.Barcas.BarcasGradeService>();
builder.Services.AddScoped<NoPonto.Application.Barcas.BarcasVeiculosService>();
builder.Services.AddHostedService<NoPonto.Application.Barcas.BarcasMapaWorker>();
builder.Services.AddOptions<NoPonto.Application.Pois.PoisOptions>()
    .Bind(builder.Configuration.GetSection("Pois"));
builder.Services.AddScoped<NoPonto.Application.Pois.PoisPublicosService>();

builder.Services.AddEndpointsApiExplorer();

builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "NoPonto API",
        Version = "v1",
        Description = "API do aplicativo NoPonto: catálogo de linhas e paradas, veículos em tempo real, rotas multimodais, Radar, conta, avaliações, avisos e reportes. As operações administrativas ficam no documento admin."
    });

    options.SwaggerDoc("admin", new OpenApiInfo
    {
        Title = "NoPonto Admin API",
        Version = "v1",
        Description = "Operações administrativas do NoPonto, usadas pelo painel. Exigem a chave de admin no header X-Admin-Key, exceto o login do painel."
    });

    var xmlFile = $"{Assembly.GetExecutingAssembly().GetName().Name}.xml";
    var xmlPath = Path.Combine(AppContext.BaseDirectory, xmlFile);

    if (File.Exists(xmlPath))
    {
        options.IncludeXmlComments(xmlPath, includeControllerXmlComments: true);
    }

    options.AddSecurityDefinition("ChaveAdmin", new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = NoPonto.API.Middlewares.ChaveAdminMiddleware.HeaderChave,
        Description = "Chave de admin (variavel SEGURANCA__CHAVE_ADMIN no servidor)."
    });
    options.OperationFilter<NoPonto.API.SwaggerChaveAdminFilter>();

    options.TagActionsBy(NoPonto.API.SwaggerGroups.Tags);
    options.DocumentFilter<NoPonto.API.SwaggerTagDescriptionsFilter>();

    options.DocInclusionPredicate((docName, apiDesc) =>
    {
        var groupName = apiDesc.GroupName;

        if (string.IsNullOrWhiteSpace(groupName))
            return docName == "v1";

        return string.Equals(groupName, docName, StringComparison.OrdinalIgnoreCase);
    });
});

var corsOrigins = builder.Configuration
    .GetSection("CORS:ORIGINS")
    .Get<string[]>() ?? [];

builder.Services.AddCors(options =>
{
    options.AddPolicy("CorsPadrao", policy =>
    {
        var origensExplicitas = corsOrigins.Where(origem => origem != "*").ToArray();
        if (origensExplicitas.Length > 0)
        {
            policy
                .WithOrigins(origensExplicitas)
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials();

            return;
        }

        if (corsOrigins.Contains("*"))
        {
            // Origem curinga nunca com credenciais.
            policy
                .AllowAnyOrigin()
                .AllowAnyHeader()
                .AllowAnyMethod();
        }
        // Sem origens configuradas, nenhum CORS: o app mobile nao usa CORS e
        // o website deve declarar a propria origem em CORS__ORIGINS__0.
    });
});

var infrastructure = EnvironmentIsolationConfiguration.Resolve(
    builder.Environment.EnvironmentName,
    key => builder.Configuration[key]);

// --------------------------------------------------------------------
// DATABASE
// --------------------------------------------------------------------

var connectionString = new NpgsqlConnectionStringBuilder
{
    Host = infrastructure.PostgresHost,
    Port = infrastructure.PostgresPort,
    Database = infrastructure.PostgresDatabase,
    Username = infrastructure.PostgresUser,
    Password = infrastructure.PostgresPassword,
    ApplicationName = infrastructure.PostgresApplicationName
}.ConnectionString;

builder.Services.AdicionarPostgresCompartilhado(connectionString);

builder.Services.AddSingleton<IValidateOptions<TremRealtimeOptions>, TremRealtimeOptionsValidator>();
builder.Services.AddOptions<TremRealtimeOptions>()
    .Bind(builder.Configuration.GetSection(TremRealtimeOptions.SectionName))
    .ValidateOnStart();
builder.Services.AddOptions<TremRealtimeCanaryOptions>()
    .Bind(builder.Configuration.GetSection(TremRealtimeCanaryOptions.SectionName))
    .PostConfigure(options => new TremRealtimeCanaryOptionsDefaults().PostConfigure(null, options))
    .Validate(options => options.IsValid(out _), "Trem realtime canary options are invalid.")
    .ValidateOnStart();
builder.Services.AddOptions<TremRealtimeTrackerOptions>()
    .Bind(builder.Configuration.GetSection(TremRealtimeTrackerOptions.SectionName));
builder.Services.AddOptions<TremCrossSentinelOptions>()
    .Bind(builder.Configuration.GetSection(TremCrossSentinelOptions.SectionName));
builder.Services.AddOptions<RailRealtimeOptions>()
    .Bind(builder.Configuration.GetSection(RailRealtimeOptions.SectionName));
builder.Services.AddOptions<NoPonto.Application.Avisos.AppVersaoOptions>()
    .Bind(builder.Configuration.GetSection(NoPonto.Application.Avisos.AppVersaoOptions.Section));
builder.Services.AddOptions<List<NoPonto.Application.Avisos.AvisoOptions>>()
    .Bind(builder.Configuration.GetSection(NoPonto.Application.Avisos.AvisoOptions.Section));
builder.Services.AddScoped<NoPonto.Application.Avisos.IAvisosPushTokenStore,
    NoPonto.Data.Repositories.AvisosPushRedisStore>();
builder.Services.AddScoped<NoPonto.Application.Avisos.IAvisosPushDispatcher,
    NoPonto.Application.Avisos.AvisosPushService>();
builder.Services.AddScoped<NoPonto.Application.Avisos.AvisosService>();
builder.Services.AddScoped<NoPonto.Application.Avisos.AvisosDispositivoService>();
builder.Services.AddOptions<NoPonto.Application.Reportes.ReportesOptions>()
    .Bind(builder.Configuration.GetSection(NoPonto.Application.Reportes.ReportesOptions.Section));
builder.Services.AddScoped<NoPonto.Application.Reportes.ReportesService>();
builder.Services.AddScoped<NoPonto.Application.Reportes.IReportesIdempotencia,
    NoPonto.Application.Reportes.ReportesIdempotenciaRedis>();
builder.Services.AddSingleton<NoPonto.Application.Reportes.NotificadorReportesLog>();
// RemoveAllLoggers: a URL do webhook e segredo e nao pode cair em log HTTP.
builder.Services.AddHttpClient(
        NoPonto.Application.Reportes.NotificadorReportesDiscord.ClientName,
        client => client.Timeout = TimeSpan.FromSeconds(10))
    .RemoveAllLoggers();
builder.Services.AddScoped<NoPonto.Application.Reportes.NotificadorReportesDiscord>();
builder.Services.AddScoped<NoPonto.Application.Reportes.INotificadorReportes,
    NoPonto.Application.Reportes.NotificadorReportesPush>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddOptions<NoPonto.Application.Health.HealthStatusOptions>()
    .Bind(builder.Configuration.GetSection(NoPonto.Application.Health.HealthStatusOptions.Section))
    .Validate(o => o.IsValid(), "Invalid health status limits.").ValidateOnStart();
builder.Services.AddSingleton<NoPonto.Application.Health.TransportSourceHealth>();
builder.Services.AddSingleton<NoPonto.Application.Health.FontesHistoricoService>();
builder.Services.AddHostedService<NoPonto.Application.Services.BackgroundServices.FontesHistoricoWorker>();
builder.Services.AddHostedService<NoPonto.Application.Services.BackgroundServices.ReportesRetencaoWorker>();
builder.Services.AddHostedService<NoPonto.Application.Services.BackgroundServices.TestePadraoExpiracaoWorker>();
builder.Services.AddSingleton<NoPonto.Application.Health.BackendReadiness>();
builder.Services.AddHealthChecks()
    .AddCheck<NoPonto.Data.Health.PostgresReadinessCheck>("postgres", tags: ["ready"])
    .AddCheck<NoPonto.Data.Health.RedisReadinessCheck>("redis", tags: ["ready"]);
builder.Services.AddSingleton<ProcessLocalTrensRjRequestBudget>();
builder.Services.AddSingleton<ITrensRjRequestBudget, NoPonto.Data.Repositories.TrensRjRedisRequestBudget>();
builder.Services.AddSingleton<NoPonto.Application.TremRealtime.ITrensRjRefreshStore, NoPonto.Data.Repositories.TrensRjRefreshRedisStore>();
builder.Services.AddSingleton<TremRealtimeMetrics>();
builder.Services.AddSingleton<ITremPairSingleFlight, TremPairSingleFlight>();
builder.Services.AddSingleton<ITremStructuralLookupSource, EfTremStructuralLookupSource>();
builder.Services.AddSingleton<ITremStructuralLookup, TremStructuralLookup>();
builder.Services.AddScoped<ITremRealtimeNormalizer, TremRealtimeNormalizer>();
builder.Services.AddSingleton<ITremDemandRegistry, TremDemandRegistry>();
builder.Services.AddSingleton<ITremScheduleCache, TremScheduleCache>();
builder.Services.AddSingleton<ITremSentinelCatalog, TremSentinelCatalog>();
builder.Services.AddSingleton<IRailAdaptiveTrackingCoordinator, RailAdaptiveTrackingCoordinator>();
builder.Services.AddSingleton<ITremSentinelSchedulerEngine, TremSentinelSchedulerEngine>();
builder.Services.AddScoped<IRailScheduleGate, RailScheduleGate>();
builder.Services.AddSingleton<TremRealtimeCanaryState>();
builder.Services.AddSingleton<TremRealtimeCanaryMetrics>();
builder.Services.AddSingleton<TremRealtimeTrackerMetrics>();
builder.Services.AddSingleton<ITremRealtimeTracker, TremRealtimeTracker>();
builder.Services.AddSingleton<TremTopologyMetrics>();
builder.Services.AddSingleton<ITremPublishedTopologySource, EfTremPublishedTopologySource>();
builder.Services.AddSingleton<ITremPublishedTopologyCache, TremPublishedTopologyCache>();
builder.Services.AddSingleton<TremCrossSentinelMetrics>();
builder.Services.AddSingleton<ITremCrossSentinelObserver, TremCrossSentinelObserver>();
builder.Services.AddSingleton<IRailRealtimeEngine, RailRealtimeEngine>();
builder.Services.AddScoped<TremRealtimeCanaryCycle>();
builder.Services.AddScoped<ITremRealtimeCanaryCycle>(services => services.GetRequiredService<TremRealtimeCanaryCycle>());
builder.Services.AddScoped<NoPonto.Application.TremRealtime.TrensRjManualRefreshService>();
builder.Services.AddHostedService<TremRealtimeCanaryWorker>();
builder.Services.AddHttpClient<ITrensRjRealtimeClient, TrensRjRealtimeClient>((services, client) =>
{
    var options = services.GetRequiredService<IOptions<TremRealtimeOptions>>().Value;
    client.BaseAddress = new Uri(options.BaseUrl);
    client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("NoPonto-TremRealtime/1.0");
});
builder.Services.AddHttpClient<ITrensRjPlanClient, TrensRjPlanClient>((services, client) =>
{
    var options = services.GetRequiredService<IOptions<TremRealtimeOptions>>().Value;
    client.BaseAddress = new Uri(options.BaseUrl);
    client.Timeout = TimeSpan.FromSeconds(options.RequestTimeoutSeconds);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("NoPonto-TremRealtime/1.0");
});

// --------------------------------------------------------------------
// HTTP CLIENTS
// --------------------------------------------------------------------

// Shared Data.Rio contract. ITS_CURRENT opts into bounded acquisition; DATARIO keeps its legacy path.
builder.Services.AddHttpClient<GpsDatarioClient>(client =>
{
    client.BaseAddress = externalApiEndpoints.ItsBaseUrl;
    client.Timeout = TimeSpan.FromSeconds(gpsHttpTimeoutSeconds);
})
.ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
{
    AutomaticDecompression =
        System.Net.DecompressionMethods.GZip |
        System.Net.DecompressionMethods.Deflate |
        System.Net.DecompressionMethods.Brotli
});

builder.Services
    .AddOptions<GpsSourcesOptions>()
    .Bind(builder.Configuration.GetSection(GpsSourcesOptions.Section))
    .Validate(options => !string.IsNullOrWhiteSpace(options.BusPrimarySource),
        "GpsSources:BusPrimarySource é obrigatório.")
    .Validate(options => !string.IsNullOrWhiteSpace(options.BrtPrimarySource),
        "GpsSources:BrtPrimarySource é obrigatório.")
    .ValidateOnStart();
builder.Services.AddSingleton<DatarioGpsSource>();
builder.Services.AddOptions<ItsCurrentOptions>()
    .Bind(builder.Configuration.GetSection(ItsCurrentOptions.Section))
    .Validate(o => o.IsValid(), "Invalid ITS acquisition limits.")
    .ValidateOnStart();
builder.Services.AddSingleton<ItsCurrentGpsSource>();
builder.Services.AddSingleton<IGpsSource>(sp => sp.GetRequiredService<ItsCurrentGpsSource>());
builder.Services.AddSingleton<VltItsGpsSource>();
builder.Services.AddSingleton<IGpsSource>(sp => sp.GetRequiredService<VltItsGpsSource>());
builder.Services.AddSingleton<IGpsSource>(sp => sp.GetRequiredService<DatarioGpsSource>());
builder.Services.AddSingleton<IGpsSourceResolver, GpsSourceResolver>();

// GTFS-RT opt-in only. Existing primary defaults and operational configuration remain unchanged.
builder.Services.AddOptions<GtfsRealtimeGpsOptions>()
    .Bind(builder.Configuration.GetSection(GtfsRealtimeGpsOptions.Section))
    .Validate(o => o.LimitsValid(), "Invalid GTFS-RT acquisition limits.")
    .ValidateOnStart();
builder.Services.AddSingleton<IGtfsRealtimeRouteLookup, GtfsRealtimeRouteLookup>();
builder.Services.AddHttpClient("GpsGtfsRealtime", c => c.Timeout = Timeout.InfiniteTimeSpan)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.GZip
            | System.Net.DecompressionMethods.Deflate | System.Net.DecompressionMethods.Brotli,
    });
foreach (var modal in new[] { GpsModalNames.Bus, GpsModalNames.Brt })
{
    builder.Services.AddSingleton<IGpsSource>(sp =>
    {
        var options = sp.GetRequiredService<IOptions<GtfsRealtimeGpsOptions>>().Value;
        var client = new GtfsRealtimeGpsClient(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("GpsGtfsRealtime"),
            modal == GpsModalNames.Bus ? externalApiEndpoints.BusVehiclePositionsUrl
                : externalApiEndpoints.BrtVehiclePositionsUrl, options,
            diagnostics: modal == GpsModalNames.Bus ? sp.GetRequiredService<PhysicalDiagnostics>() : null);
        return new GtfsRealtimeGpsSource(modal, client,
            sp.GetRequiredService<IGtfsRealtimeRouteLookup>(), options,
            sp.GetRequiredService<ILogger<GtfsRealtimeGpsSource>>(),
            sp.GetRequiredService<PhysicalLocationShadow>(), sp.GetRequiredService<UnifiedLocation>(),
            sp.GetRequiredService<PhysicalDiagnostics>(), sp.GetRequiredService<PhysicalNetworkEvaluation>(),
            sp.GetRequiredService<NoPonto.Application.Health.TransportSourceHealth>());
    });
}

// ML ETA
var mlBaseUrl =
    builder.Configuration["ML:ETA:BASE_URL"]
    ?? "http://localhost:5200";

builder.Services.AddSingleton(Options.Create(GpsEtaOptions.FromConfiguration(builder.Configuration)));
builder.Services.AddHttpClient<GpsEtaClient>(client =>
{
    client.BaseAddress = new Uri(mlBaseUrl);

    // não pode travar polling GPS
    client.Timeout = TimeSpan.FromSeconds(3);
});

builder.Services.AddHttpClient("arcgis-trem", client =>
{
    client.Timeout = TimeSpan.FromSeconds(30);

    client.DefaultRequestHeaders.Add("User-Agent",
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/148.0.0.0 Safari/537.36");
});

builder.Services.AddScoped<ISentidoRepository, SentidoRepository>();
builder.Services.AddScoped<IModalRepository, ModalRepository>();

builder.Services.AddScoped<IModalService, ModalService>();

builder.Services.AddSingleton<GtfsFeedParser>();
builder.Services.AddSingleton<GtfsProjecaoService>();
builder.Services.AddScoped<IGtfsDatarioPlanPersister, GtfsDatarioPlanPersister>();
builder.Services.AddScoped<GtfsDatarioImportService>();
builder.Services.AddScoped<GtfsDatarioPublicationService>();
builder.Services.AddScoped<NoPonto.Application.GTFS.ImportacaoGtfsEscopadaService>();
builder.Services.AddHttpClient<ArcGisSppoSnapshotClient>();
builder.Services.AddScoped<ArcGisEstruturalV23Service>();
builder.Services.AddScoped<EstruturaFinalRebuildService>();
builder.Services.AddScoped<ArcGisEstruturalRegularService>();
builder.Services.AddSingleton<ArcGisParadasReconciliador>();
builder.Services.AddScoped<ArcGisParadasPersistenciaService>();

// --------------------------------------------------------------------
// OPTIONS
// --------------------------------------------------------------------

// Optional bounded diagnostic logging only; absent/false never activates capture.
builder.Services.AddOptions<PhysicalEtaOptions>().Bind(builder.Configuration.GetSection("PhysicalEta"))
    .Validate(x => x.Valid(), "PhysicalEta bounds");
builder.Services.AddOptions<GpsCorrelatedDiagnosticsOptions>()
    .Bind(builder.Configuration.GetSection(GpsCorrelatedDiagnosticsOptions.Section));
builder.Services.AddSingleton<GpsCorrelatedDiagnostics>();

builder.Services
    .AddOptions<GpsPollingOptions>()
    .Bind(builder.Configuration.GetSection(GpsPollingOptions.Secao))
    .Validate(
        o => o.IntervaloSegundos > 0,
        "GpsPolling:IntervaloSegundos deve ser > 0")
    .Validate(
        o => o.IntervaloBrtSegundos > 0,
        "GpsPolling:IntervaloBrtSegundos deve ser > 0")
    .Validate(
        o => o.TtlAtivoSegundos > 0,
        "GpsPolling:TtlAtivoSegundos deve ser > 0")
    .Validate(
        o => o.TtlRecenteSegundos >= o.TtlAtivoSegundos,
        "GpsPolling:TtlRecenteSegundos deve ser ≥ TtlAtivoSegundos")
    .Validate(
        o => o.VelocidadeMaximaKmh > 0,
        "GpsPolling:VelocidadeMaximaKmh deve ser > 0")
    .Validate(
        o => double.IsFinite(o.ToleranciaProjecaoMetros) && o.ToleranciaProjecaoMetros > 0,
        "GpsPolling:ToleranciaProjecaoMetros deve ser finita e > 0")
    .Validate(
        o => o.JanelaVelocidadeLeituras > 0,
        "GpsPolling:JanelaVelocidadeLeituras deve ser > 0")
    .Validate(
        o => o.DistanciaMaximaRotaMetros > 0,
        "GpsPolling:DistanciaMaximaRotaMetros deve ser > 0")
    .Validate(o => o.GrauParalelismoViagemObservada > 0,
        "GpsPolling:GrauParalelismoViagemObservada deve ser > 0")
    .ValidateOnStart();

builder.Services
    .AddOptions<CorrecaoTemporalPosicaoOptions>()
    .Bind(builder.Configuration.GetSection(CorrecaoTemporalPosicaoOptions.Secao))
    .Validate(o => o.Valida(),
        "PositionCorrection contém valores inválidos")
    .ValidateOnStart();

builder.Services
    .AddOptions<PositionCorrectionShadowPipelineOptions>()
    .Bind(builder.Configuration.GetSection(PositionCorrectionShadowPipelineOptions.Section))
    .Validate(o => o.Valid(), "PositionCorrectionShadowPipeline contains invalid values")
    .ValidateOnStart();
builder.Services.AddSingleton(sp =>
    sp.GetRequiredService<IOptions<PositionCorrectionShadowPipelineOptions>>().Value);
// Tabela do shadow dropada (migration 20261230020000): o registro nasce
// NoOp e nenhuma flag do ambiente religa a persistencia do experimento.
builder.Services.AddPositionCorrectionShadowPipeline();

builder.Services.AddSingleton(Options.Create(
    GpsMatchingBatchOptions.FromConfiguration(
        builder.Configuration["GPS_MATCHING_BATCH_ENABLED"],
        builder.Configuration["GpsMatching:CombinadoSetBasedEnabled"])));

builder.Services
    .AddOptions<GpsSppoCollectorOptions>()
    .Bind(builder.Configuration.GetSection(GpsSppoCollectorOptions.Secao))
    .Validate(o => o.TimeoutSegundos > 0,
        "GpsSppoCollector:TimeoutSegundos deve ser > 0")
    .Validate(o => o.JanelaInicialSegundos > 0,
        "GpsSppoCollector:JanelaInicialSegundos deve ser > 0")
    .Validate(o => o.OverlapSegundos >= 0,
        "GpsSppoCollector:OverlapSegundos deve ser >= 0")
    .Validate(o => o.CatchupChunkSegundos > 0,
        "GpsSppoCollector:CatchupChunkSegundos deve ser > 0")
    .Validate(o => o.MaxLagRecuperavelSegundos >= o.CatchupChunkSegundos,
        "GpsSppoCollector:MaxLagRecuperavelSegundos deve ser >= CatchupChunkSegundos")
    .Validate(o => o.IntervaloEntreColetasSegundos > 0,
        "GpsSppoCollector:IntervaloEntreColetasSegundos deve ser > 0")
    .ValidateOnStart();

builder.Services
    .AddOptions<TelemetriaMlRetentionOptions>()
    .Bind(builder.Configuration.GetSection(TelemetriaMlRetentionOptions.Secao))
    .Validate(o => o.IntervalMinutes > 0, "TelemetriaMlRetention:IntervalMinutes deve ser > 0")
    .Validate(o => o.MainStreamSafetyMarginMinutes > 0, "TelemetriaMlRetention:MainStreamSafetyMarginMinutes deve ser > 0")
    .Validate(o => o.DeadLetterRetentionDays > 0, "TelemetriaMlRetention:DeadLetterRetentionDays deve ser > 0")
    .Validate(o => o.TrimLimit > 0, "TelemetriaMlRetention:TrimLimit deve ser > 0")
    .Validate(o => o.MaxStreamEntries is > 0 and <= 10_000_000,
        "TelemetriaMlRetention:MaxStreamEntries inválido")
    .Validate(o => o.MaxDeadLetterEntries is > 0 and <= 1_000_000,
        "TelemetriaMlRetention:MaxDeadLetterEntries inválido")
    .ValidateOnStart();

// --------------------------------------------------------------------
// REDIS
// --------------------------------------------------------------------

var redisConnection =
    $"{infrastructure.RedisHost}:{infrastructure.RedisPort},allowAdmin=true";

builder.Services.AddStackExchangeRedisCache(options =>
{
    options.Configuration = redisConnection;
});

builder.Services.AddSingleton<IConnectionMultiplexer>(
    _ => ConnectionMultiplexer.Connect(redisConnection));

builder.Services.AddSingleton<IPosicaoVeiculoCacheRepository, PosicaoVeiculoCacheRepository>();
builder.Services.AddSingleton<IVeiculosLinhaRuntimeReader, VeiculosLinhaRuntimeReader>();
builder.Services.AddSingleton<IViagemObservadaRepository, ViagemOperacionalRepository>();
builder.Services.AddSingleton<IOcorrenciaParadaRepository, OcorrenciaParadaRepository>();
builder.Services.AddSingleton<ViagemObservadaService>();
builder.Services.AddOptions<RetryOperacionalGpsOptions>()
    .Bind(builder.Configuration.GetSection("RetryOperacionalGps"))
    .Validate(x => x.Valido(), "Configuração de retry operacional inválida.").ValidateOnStart();
builder.Services.AddSingleton<IPendenciaOperacionalGpsStore, PendenciaOperacionalGpsRepository>();
builder.Services.AddSingleton<IEnriquecimentoRetryOperacionalGps>(sp => sp.GetRequiredService<GpsEnriquecimentoService>());
builder.Services.AddSingleton<IRetryOperacionalGps, RetryOperacionalGpsService>();
builder.Services.AddSingleton<IPosicaoVeiculoPayloadWriter, PosicaoVeiculoPayloadWriter>();
builder.Services.AddSingleton<PosicaoVeiculoTsBootstrapper>();
builder.Services.AddSingleton<EstadoCausalPosicaoCodec>();
builder.Services.AddSingleton<EstadoCausalPosicaoMetrics>();
builder.Services.AddSingleton<IEstadoCausalPosicaoRepository, EstadoCausalPosicaoRepository>();
builder.Services.AddSingleton<CorrecaoTemporalPosicaoCoordinator>();
builder.Services.AddHostedService<EstadoCausalPosicaoMetricsReporter>();

// --------------------------------------------------------------------
// SERVICES
// --------------------------------------------------------------------

// GPS enriquecimento
builder.Services.AddSingleton<
    IGpsPadraoRepository,
    GpsPadraoRepository>();

builder.Services.AddSingleton<IGpsStructuralHintLookup, GpsStructuralHintLookup>();
builder.Services.AddSingleton<IGpsStructuralHintResolver, GpsStructuralHintResolver>();
builder.Services.AddSingleton<GpsStructuralHintMetrics>();
builder.Services.AddHostedService<GpsStructuralHintMetricsReporter>();

builder.Services.AddSingleton<GpsEnriquecimentoService>();
builder.Services.AddScoped<IEstruturaLeituraV2Repository, EstruturaLeituraV2Repository>();
builder.Services.AddScoped<NoPonto.Application.Services.EventosParada.IRoadEtaDistances,
    NoPonto.Application.Services.EventosParada.RoadEtaDistances>();
builder.Services.AddScoped<NoPonto.Application.EventosParada.IEventosParadaService,
    NoPonto.Application.Services.EventosParada.EventosParadaService>();
builder.Services.AddScoped<RailScheduleRepository>();
builder.Services.AddSingleton<ExpectedRunCache>();
builder.Services.AddScoped<IExpectedRunService, ExpectedRunService>();
builder.Services.AddScoped<ITremGradeService, TremGradeService>();
builder.Services.AddSingleton<ExpectedRunBindingState>();
builder.Services.AddSingleton<ExpectedRunBindingMetrics>();
builder.Services.AddScoped<IExpectedRunBindingService, ExpectedRunBindingService>();
builder.Services.AddOptions<RailScheduleRuntimeOptions>()
    .Bind(builder.Configuration.GetSection(RailScheduleRuntimeOptions.SectionName))
    .Validate(x => x.IsValid(), "RailScheduleRuntime contains invalid values.")
    .ValidateOnStart();
builder.Services.AddSingleton<RailScheduleRuntimeMetrics>();
builder.Services.AddSingleton<RailScheduleEstimateState>();
builder.Services.AddSingleton<RailSchedulePublicationState>();
builder.Services.AddSingleton<RailSchedulePublicationMetrics>();
builder.Services.AddSingleton<RailScheduleFirstMetrics>();
builder.Services.AddSingleton<RailScheduleFirstRuntimeState>();
builder.Services.AddSingleton<IRailScheduleEstimator, RailScheduleEstimator>();
builder.Services.AddScoped<IRailScheduleProbePlanner, RailScheduleProbePlanner>();
builder.Services.AddSingleton<IRailPublishedSnapshotProvider, RailPublishedSnapshotProvider>();
// TEMPORARY FRONTEND COMPATIBILITY: removable adapter for the current APK.
builder.Services.AddScoped<NoPonto.Application.LegacyCompatibility.Services.IFrontendLegacyMapaService,
    NoPonto.Application.LegacyCompatibility.Services.FrontendLegacyMapaService>();

builder.Services.AddOptions<ViagemOutboxOptions>()
    .Bind(builder.Configuration.GetSection("ViagemOutbox"))
    .Validate(x => x.Valid(), "Configuracao ViagemOutbox invalida.")
    .ValidateOnStart();
builder.Services.AddSingleton<OutboxCleanupMetrics>();
builder.Services.AddOptions<EtaV2Options>().Bind(builder.Configuration.GetSection("EtaV2"))
    .Validate(x => !x.Enabled || x.Valid(), "Configuração EtaV2 inválida.")
    .ValidateOnStart();
builder.Services.AddSingleton<EtaV2Metrics>();
builder.Services.AddSingleton<IEtaV2Repository, EtaV2Repository>();
builder.Services.AddSingleton<EtaV2Channel>();
builder.Services.AddSingleton<IEtaV2Ingress>(sp => sp.GetRequiredService<EtaV2Channel>());
builder.Services.AddHistoricalEtaShadow(builder.Configuration,builder.Environment.IsProduction());
builder.Services.AddSingleton<EtaV2ShadowService>();
builder.Services.AddHostedService<EtaV2BatchWorker>();
builder.Services.AddHostedService<EtaV2MaintenanceWorker>();
builder.Services.AddSingleton<IHistoricoEventoRepository, HistoricoEventoRepository>();
// Shadow do ETA atual: configuracao invalida desliga a coleta, nunca a API.
var etaShadowOptions = builder.Configuration.GetSection("EtaShadow").Get<EtaShadowOptions>() ?? new();
if (etaShadowOptions.Enabled && !etaShadowOptions.Valid())
{
    Console.Error.WriteLine("EtaShadow disabled: invalid limits/configuration.");
    etaShadowOptions.ConfiguracaoInvalida = true;
    etaShadowOptions.Enabled = false;
}
builder.Services.AddSingleton(etaShadowOptions);
builder.Services.AddSingleton<TrechosEtaService>();
builder.Services.AddSingleton<EtaShadowService>();
// Memoria do veiculo em sombra: mesma regra do shadow, configuracao
// invalida desliga a observacao, nunca a API. Desligada por padrao.
var memoriaVeiculoOptions = builder.Configuration.GetSection("MemoriaVeiculo").Get<MemoriaVeiculoOptions>() ?? new();
if (memoriaVeiculoOptions.Enabled && !memoriaVeiculoOptions.Valid())
{
    Console.Error.WriteLine("MemoriaVeiculo disabled: invalid limits/configuration.");
    memoriaVeiculoOptions.ConfiguracaoInvalida = true;
    memoriaVeiculoOptions.Enabled = false;
}
builder.Services.AddSingleton(memoriaVeiculoOptions);
builder.Services.AddSingleton<MemoriaVeiculoShadowService>();
// ITS direcionada em sombra: mesma regra, configuracao invalida desliga a
// medicao, nunca a API. Desligada por padrao (ItsDirecionadaShadow:Enabled).
var itsDirecionadaOptions = builder.Configuration.GetSection("ItsDirecionadaShadow").Get<ItsDirecionadaShadowOptions>() ?? new();
if (itsDirecionadaOptions.Enabled && !itsDirecionadaOptions.Valid())
{
    Console.Error.WriteLine("ItsDirecionadaShadow disabled: invalid limits/configuration.");
    itsDirecionadaOptions.ConfiguracaoInvalida = true;
    itsDirecionadaOptions.Enabled = false;
}
builder.Services.AddSingleton(itsDirecionadaOptions);
builder.Services.AddSingleton<IItsDirecionadaClient, ItsDirecionadaClient>();
builder.Services.AddSingleton<ItsDirecionadaShadowService>();
builder.Services.AddHostedService<ItsDirecionadaShadowWorker>();
// Fusao de fontes em sombra (continuidade fatia 1): compara atual GTFS x
// fusao GTFS/Zirix/Conecta por campo, sem publicar nada. Mesma regra das
// outras sombras: configuracao invalida desliga a medicao, nunca a API.
// Ligada por padrao no appsettings (cadencia 60s); rollback sem novo
// deploy e FusaoFontesShadow__Enabled=false no ambiente.
var fusaoFontesOptions = builder.Configuration.GetSection("FusaoFontesShadow").Get<FusaoFontesShadowOptions>() ?? new();
if (fusaoFontesOptions.Enabled && !fusaoFontesOptions.Valid())
{
    Console.Error.WriteLine("FusaoFontesShadow disabled: invalid limits/configuration.");
    fusaoFontesOptions.ConfiguracaoInvalida = true;
    fusaoFontesOptions.Enabled = false;
}
builder.Services.AddSingleton(fusaoFontesOptions);
builder.Services.AddSingleton<FusaoFontesShadowService>();
builder.Services.AddHostedService<FusaoFontesShadowWorker>();
// Agregados da coleta de continuidade/ITS shadow no Postgres: flush de
// 1 minuto, uma linha por hora/fonte, retencao enxuta. So grava com a
// coleta de origem ativa; configuracao invalida desliga a persistencia,
// nunca a API nem as coletas.
var coletaAgregadosOptions = builder.Configuration.GetSection("ColetaAgregados").Get<ColetaAgregadosOptions>() ?? new();
if (coletaAgregadosOptions.Enabled && !coletaAgregadosOptions.Valid())
{
    Console.Error.WriteLine("ColetaAgregados disabled: invalid limits/configuration.");
    coletaAgregadosOptions.ConfiguracaoInvalida = true;
    coletaAgregadosOptions.Enabled = false;
}
builder.Services.AddSingleton(coletaAgregadosOptions);
builder.Services.AddSingleton<ColetaAgregadosService>();
builder.Services.AddSingleton<ColetaAgregadosRepository>();
builder.Services.AddHostedService<ColetaAgregadosWorker>();
builder.Services.AddSingleton<EtaShadowRepository>();
// Frequencia observada em sombra: coleta ligada por padrao, so agregado
// de passagens/intervalos; configuracao invalida desliga a coleta, nunca
// a API. Desligar e Frequencia:Enabled=false.
var frequenciaOptions = builder.Configuration.GetSection("Frequencia").Get<FrequenciaOptions>() ?? new();
if (frequenciaOptions.Enabled && !frequenciaOptions.Valid())
{
    Console.Error.WriteLine("Frequencia disabled: invalid limits/configuration.");
    frequenciaOptions.ConfiguracaoInvalida = true;
    frequenciaOptions.Enabled = false;
}
builder.Services.AddSingleton(frequenciaOptions);
builder.Services.AddSingleton<FrequenciaService>();
builder.Services.AddSingleton<FrequenciaRepository>();
// Perfil Jaé importado (agregado de 8 semanas): leitura publica de
// lotacao inferida, estacao BRT e pagamento inferido; importacao so
// pela rota admin. Sem importacao, as rotas respondem 404.
builder.Services.AddSingleton<JaeRepository>();
builder.Services.AddHostedService<FrequenciaWorker>();
builder.Services.AddHostedService<EtaShadowWorker>();
builder.Services.AddHostedService<EtaShadowColetaWorker>();
builder.Services.AddHostedService<ViagemOutboxWorker>();
// Emergencia de disco: foto periodica + alerta em log/admin, fail-open.
var monitoramentoDiscoOptions = builder.Configuration
    .GetSection(MonitoramentoDiscoOptions.Section).Get<MonitoramentoDiscoOptions>() ?? new();
builder.Services.AddSingleton(monitoramentoDiscoOptions);
builder.Services.AddSingleton<MonitoramentoDiscoState>();
builder.Services.AddHostedService<MonitoramentoDiscoWorker>();

builder.Services.AddTelemetriaMlCollection(builder.Configuration);

builder.Services.AddSignalR();
builder.Services.AddGpsSignalRTraffic(builder.Configuration);

// Physical acquisition and publication are independently gated. Disabled by default.
var physicalOptions = builder.Configuration.GetSection("PhysicalPresence")
    .Get<PhysicalPresenceMvpOptions>() ?? new PhysicalPresenceMvpOptions();
if (physicalOptions.Enabled && !physicalOptions.IsValid())
    throw new InvalidOperationException("PhysicalPresence requires bounded acquisition and reviewed facility anchors.");
builder.Services.AddSingleton(physicalOptions);
builder.Services.AddSingleton<PhysicalDiagnostics>();
builder.Services.AddSingleton<PhysicalNetworkEvaluation>();
if ((physicalOptions.ShadowSelectionEnabled || physicalOptions.UnifiedLocationEnabled) && (!physicalOptions.AllowOfficialSppoIds || physicalOptions.ServiceCode != "838"))
    throw new InvalidOperationException("Physical shadow requires the approved SPPO 838 pilot namespace.");
builder.Services.AddSingleton<IPhysicalLineResolver, ConfiguredPhysicalLineResolver>();
builder.Services.AddSingleton<IUnifiedLocationStore, RedisUnifiedLocationStore>();
builder.Services.AddSingleton<MulticohortPhysicalShadow>();
builder.Services.AddSingleton<ICanonicalPhysicalStore, RedisCanonicalPhysicalStore>();
builder.Services.AddSingleton<CanonicalPhysicalLocation>();
builder.Services.AddSingleton<UnifiedLocation>();
builder.Services.AddSingleton(sp => new PhysicalLocationShadow(
    sp.GetRequiredService<IPhysicalLineResolver>(), sp.GetRequiredService<TimeProvider>(),
    physicalOptions.ShadowSelectionEnabled));
builder.Services.AddSingleton<PhysicalPresenceStore>();
builder.Services.AddSingleton<PhysicalPresenceMvp>();
if (physicalOptions.Enabled) builder.Services.AddHostedService<PhysicalPresenceWorker>();

builder.Services.AddSingleton<NoPonto.Application.Services.EventosParada.OperationalRoadEta>();
builder.Services.AddSingleton<AdaptiveEtaShadow>();
builder.Services.AddSingleton<AdaptiveEtaShadowWorker>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AdaptiveEtaShadowWorker>());
builder.Services.AddSingleton<GpsSppoSnapshotStore>();
builder.Services.AddOptions<GpsPipelineTraceOptions>().Bind(builder.Configuration.GetSection("GpsPipelineTrace"));
builder.Services.AddSingleton<GpsPipelineTrace>();
builder.Services.AddSingleton<GpsSppoCollectorMetrics>();
builder.Services.AddHostedService<GpsSppoCollectorService>();
builder.Services.AddHostedService<GpsPollingService>();



// --------------------------------------------------------------------
// BUILD
// --------------------------------------------------------------------

builder.Services.AdicionarCompressaoPublica();

var app = builder.Build();

var gpsMatchingBatch = app.Services
    .GetRequiredService<IOptions<GpsMatchingBatchOptions>>().Value;
app.Logger.LogInformation("GPS matching batch: {estado}",
    gpsMatchingBatch.Enabled ? "enabled" : "disabled");

// Política de schema separada do bootstrap Redis, antes dos HostedServices.
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider
        .GetRequiredService<TransporteDbContext>();

    // Bootstrap idempotente de "veiculo:{ordem}:ts" a partir de "veiculo:{ordem}:ativo"
    // já existentes. DEVE rodar antes do GpsPollingService começar a escrever,
    // para que o CAS nunca encontre um :ativo sem :ts correspondente.
    await DatabaseStartupPolicy.ExecuteAsync(
        app.Environment.EnvironmentName,
        ct => db.Database.GetPendingMigrationsAsync(ct),
        ct => db.Database.MigrateAsync(ct),
        async ct =>
        {
            var bootstrapper = scope.ServiceProvider.GetRequiredService<PosicaoVeiculoTsBootstrapper>();
            await bootstrapper.ExecutarAsync(ct);
        },
        app.Logger,
        CancellationToken.None);
}

// --------------------------------------------------------------------
// MIDDLEWARES
// --------------------------------------------------------------------

app.UsarCompressaoPublica();
app.UsarProxyConfiavelSeConfigurado(builder.Configuration);
app.UseMiddleware<ExceptionMiddleware>();
app.UseCors("CorsPadrao");
app.UseRateLimiter();
app.UseMiddleware<CabecalhosSegurancaMiddleware>();
app.UseMiddleware<ChaveAdminMiddleware>();

app.UseSwagger();

app.UseSwaggerUI(options =>
{
    options.SwaggerEndpoint(
        "/swagger/v1/swagger.json",
        "NoPonto API v1");

    options.SwaggerEndpoint(
        "/swagger/admin/swagger.json",
        "NoPonto Admin API v1");

    options.DocumentTitle = "NoPonto API - Documentação";
});

app.MapHub<GpsHub>(gpsHubRoute);

app.MapControllers();

app.MapGet("/", () => "Hello World!");

app.Run();
