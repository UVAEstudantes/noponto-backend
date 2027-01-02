using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.OpenApi.Models;
using Microsoft.OpenApi.Writers;
using NoPonto.API;
using NoPonto.API.Controllers;
using Swashbuckle.AspNetCore.Swagger;
using Xunit;
using Xunit.Abstractions;

namespace NoPonto.Tests;

public sealed class SwaggerGroupsTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData("EstruturaParadas", null, "Paradas e Estações")]
    [InlineData("EventosParada", null, "Paradas e Estações")]
    [InlineData("TrensRjRefresh", null, "Trens")]
    [InlineData("RadarPushEnrollment", null, "Radar")]
    [InlineData("FormasPagamento", null, "Tarifas e Pagamentos")]
    [InlineData("FutureController", null, "Sistema e Compatibilidade")]
    [InlineData("AdminSistema", "admin", "Administração")]
    [InlineData("AdminEtaShadow", "admin", "Admin · ETA Shadow")]
    [InlineData("AdminLogin", "admin", "Admin · Login")]
    [InlineData("AdminAvisos", "admin", "Admin · Avisos")]
    [InlineData("AdminReportes", "admin", "Admin · Reportes")]
    [InlineData("AdminServidor", "admin", "Admin · Servidor")]
    [InlineData("AdminPainel", "admin", "Admin · Painel")]
    [InlineData("AdminTarifas", "admin", "Admin · Tarifas")]
    [InlineData("AdminEstrutura", "admin", "Admin · Estrutura")]
    [InlineData("AdminAuditoriaTracado", "admin", "Admin · Estrutura")]
    [InlineData("AdminPoisCuradoria", "admin", "Admin · POIs")]
    [InlineData("PoisPublicos", null, "Pontos de Interesse")]
    [InlineData("Frequencia", null, "Frequência e Movimento")]
    [InlineData("AdminFrequencia", "admin", "Admin · Frequência e Movimento")]
    [InlineData("AdminRotas", "admin", "Admin · Rotas")]
    [InlineData("Rotas", null, "Rotas")]
    [InlineData("Barcas", null, "Barcas")]
    [InlineData("Trem", null, "Trens")]
    [InlineData("Sentidos", null, "Catálogo")]
    [InlineData("Jae", null, "Frequência e Movimento")]
    [InlineData("Jae", "admin", "Admin · Frequência e Movimento")]
    [InlineData("Conta", null, "Conta e Perfil")]
    [InlineData("PerfilPublico", null, "Conta e Perfil")]
    [InlineData("Conquistas", null, "Conta e Perfil")]
    [InlineData("Avaliacoes", null, "Avaliações e Denúncias")]
    [InlineData("Denuncias", null, "Avaliações e Denúncias")]
    [InlineData("Avisos", null, "Avisos e Reportes")]
    [InlineData("Reportes", null, "Avisos e Reportes")]
    [InlineData("Clima", null, "Clima")]
    [InlineData("Health", null, "Sistema e Compatibilidade")]
    [InlineData("AdminApelidosLinhas", "admin", "Admin · Estrutura")]
    [InlineData("AdminImportacaoGtfs", "admin", "Admin · Estrutura")]
    [InlineData("AdminFusaoFontes", "admin", "Admin · ETA Shadow")]
    [InlineData("AdminAvaliacoes", "admin", "Admin · Avaliações e Denúncias")]
    [InlineData("AdminDenuncias", "admin", "Admin · Avaliações e Denúncias")]
    [InlineData("AdminContas", "admin", "Admin · Contas")]
    public void TagsCentralizadasIncluemFallbackSemMudarDocumento(string controller, string? document, string expected)
    {
        var api = new ApiDescription { GroupName = document,
            ActionDescriptor = new ActionDescriptor { RouteValues = new Dictionary<string, string?> { ["controller"] = controller } } };
        Assert.Equal(expected, Assert.Single(SwaggerGroups.Tags(api)));
        Assert.Equal(document, api.GroupName);
    }

    [Fact]
    public async Task OpenApiAntesDepoisMantemTodasOperacoesEContratosMudandoSomenteTags()
    {
        var before = await Generate(grouped: false);
        var after = await Generate(grouped: true);
        foreach (var name in new[] { "v1", "admin" })
        {
            var original = before[name]; var grouped = after[name];
            var operationsBefore = Operations(original); var operationsAfter = Operations(grouped);
            Assert.Equal(operationsBefore, operationsAfter);
            Assert.True(JsonNode.DeepEquals(WithoutTags(original), WithoutTags(grouped)),
                $"Document {name} changed beyond tags.");
            output.WriteLine($"{name}: {operationsBefore.Length} operations before / {operationsAfter.Length} after");
        }
        var doc = after["v1"];
        Assert.Equal("Paradas e Estações", Tag(doc, "/paradas", OperationType.Get));
        Assert.Equal("Paradas e Estações", Tag(doc, "/paradas/{paradaId}", OperationType.Get));
        Assert.Equal("Paradas e Estações", Tag(doc, "/paradas/{paradaId}/eventos", OperationType.Get));
        Assert.Equal("Trens", Tag(doc, "/paradas/{paradaId}/trens/refresh", OperationType.Post));
        Assert.Equal("Sistema e Compatibilidade", Tag(doc, "/", OperationType.Get));
        var expected = new[] { "Catálogo", "Paradas e Estações", "Veículos", "Rotas", "Trens",
            "Barcas", "Radar", "Frequência e Movimento", "Tarifas e Pagamentos",
            "Pontos de Interesse", "Conta e Perfil", "Avaliações e Denúncias",
            "Avisos e Reportes", "Clima", "Sistema e Compatibilidade" }.Order().ToArray();
        Assert.All(doc.Tags, tag => Assert.Contains(tag.Name, expected));
        Assert.Equal(expected, doc.Paths.Values.SelectMany(x => x.Operations.Values).SelectMany(x => x.Tags)
            .Select(x => x.Name).Distinct().Order().ToArray());
        Assert.Equal("Pontos de Interesse", Tag(doc, "/pois/por-padrao-versao/{padraoVersaoId}", OperationType.Get));
        Assert.Equal("Frequência e Movimento", Tag(doc, "/frequencia/por-padrao-versao/{padraoVersaoId}", OperationType.Get));
        Assert.Equal("Rotas", Tag(doc, "/rotas/direta", OperationType.Post));
        Assert.Equal("Conta e Perfil", Tag(doc, "/conta/eu", OperationType.Get));
        Assert.Equal("Avisos e Reportes", Tag(doc, "/avisos", OperationType.Get));
        Assert.Equal("Avaliações e Denúncias", Tag(doc, "/avaliacoes", OperationType.Get));
        Assert.Equal("Barcas", Tag(doc, "/barcas/grade", OperationType.Get));
        Assert.Equal("Clima", Tag(doc, "/clima", OperationType.Get));
        Assert.Equal("Sistema e Compatibilidade", Tag(doc, "/health/live", OperationType.Get));
        // Secoes publicadas na ordem definida, todas com descricao.
        Assert.Equal(SwaggerGroups.SecoesComum.Select(secao => secao.Nome), doc.Tags.Select(tag => tag.Name));
        Assert.All(doc.Tags, tag => Assert.False(string.IsNullOrWhiteSpace(tag.Description)));
        var admin = after["admin"];
        Assert.Equal("Admin · ETA Shadow", Tag(admin, "/admin/eta-shadow", OperationType.Get));
        Assert.Equal("Admin · ETA Shadow", Tag(admin, "/admin/eta-shadow/resumo", OperationType.Get));
        Assert.Equal("Admin · Avisos", Tag(admin, "/admin/avisos", OperationType.Get));
        Assert.Equal("Admin · Reportes", Tag(admin, "/admin/reportes", OperationType.Get));
        Assert.Equal("Admin · Login", Tag(admin, "/admin/login", OperationType.Post));
        Assert.Equal("Admin · Servidor", Tag(admin, "/admin/servidor", OperationType.Get));
        Assert.Equal("Admin · Painel", Tag(admin, "/admin/fontes/historico", OperationType.Get));
        Assert.Equal("Admin · Painel", Tag(admin, "/admin/painel/instalacoes", OperationType.Get));
        Assert.Equal("Admin · Painel", Tag(admin, "/admin/painel/versoes", OperationType.Get));
        Assert.Equal("Admin · Painel", Tag(admin, "/admin/reportes/estatisticas", OperationType.Get));
        Assert.Equal("Admin · Painel", Tag(admin, "/admin/eta-shadow/linhas-disponiveis", OperationType.Get));
        Assert.Equal("Admin · Tarifas", Tag(admin, "/admin/tarifas", OperationType.Get));
        Assert.Equal("Admin · Tarifas", Tag(admin, "/admin/tarifas/modais/{modalId}", OperationType.Put));
        Assert.Equal("Admin · Tarifas", Tag(admin, "/admin/tarifas/formas-pagamento", OperationType.Post));
        Assert.Equal("Admin · Tarifas", Tag(admin, "/admin/tarifas/excecoes", OperationType.Get));
        Assert.Equal("Admin · Tarifas", Tag(admin, "/admin/tarifas/icones", OperationType.Get));
        Assert.Equal("Admin · Tarifas", Tag(admin, "/admin/tarifas/linhas/formas-pagamento/lote", OperationType.Post));
        Assert.Equal("Admin · Estrutura", Tag(admin, "/admin/estrutura/linhas", OperationType.Get));
        Assert.Equal("Admin · Estrutura", Tag(admin, "/admin/estrutura/versoes/{versaoId}", OperationType.Get));
        Assert.Equal("Admin · Estrutura", Tag(admin, "/admin/estrutura/paradas/{paradaId}/localizacao", OperationType.Put));
        Assert.Equal("Admin · Estrutura", Tag(admin, "/admin/estrutura/padroes/{padraoOperacionalId}/versoes", OperationType.Post));
        Assert.Equal("Admin · Estrutura", Tag(admin, "/admin/estrutura/auditoria", OperationType.Get));
        Assert.Equal("Admin · Estrutura", Tag(admin, "/admin/estrutura/auditoria-tracado/resumo", OperationType.Get));
        Assert.Equal("Admin · POIs", Tag(admin, "/admin/pois", OperationType.Get));
        Assert.All(admin.Paths.Values.SelectMany(x => x.Operations.Values), op =>
            Assert.Contains(Assert.Single(op.Tags).Name,
                new[] { "Administração", "Admin · ETA Shadow", "Admin · Login",
                    "Admin · Avisos", "Admin · Reportes", "Admin · Servidor",
                    "Admin · Painel", "Admin · Tarifas", "Admin · Estrutura", "Admin · POIs",
                    "Admin · Frequência e Movimento", "Admin · Rotas",
                    "Admin · Avaliações e Denúncias", "Admin · Contas" }));
        Assert.Equal("Admin · Frequência e Movimento", Tag(admin, "/admin/frequencia", OperationType.Get));
        Assert.Equal("Admin · Rotas", Tag(admin, "/admin/rotas/direta", OperationType.Post));
        Assert.Equal("Admin · Estrutura", Tag(admin, "/admin/estrutura/apelidos/sincronizar", OperationType.Post));
        Assert.Equal("Admin · Contas", Tag(admin, "/admin/contas", OperationType.Get));
        Assert.Equal("Admin · Avaliações e Denúncias", Tag(admin, "/admin/avaliacoes", OperationType.Get));
        Assert.Equal("Admin · Frequência e Movimento", Tag(admin, "/admin/jae/cobertura", OperationType.Get));
        Assert.All(admin.Tags, tag => Assert.False(string.IsNullOrWhiteSpace(tag.Description)));
        Assert.Equal(admin.Tags.Select(tag => tag.Name).OrderBy(nome =>
                Array.FindIndex(SwaggerGroups.SecoesAdmin, secao => secao.Nome == nome)),
            admin.Tags.Select(tag => tag.Name));
    }

    private static string Tag(OpenApiDocument doc, string path, OperationType method) =>
        Assert.Single(doc.Paths[path].Operations[method].Tags).Name;

    private static string[] Operations(OpenApiDocument doc) => doc.Paths
        .SelectMany(path => path.Value.Operations.Select(op => $"{op.Key} {path.Key}")).Order().ToArray();

    private static JsonNode WithoutTags(OpenApiDocument doc)
    {
        using var text = new StringWriter();
        doc.SerializeAsV3(new OpenApiJsonWriter(text));
        var node = JsonNode.Parse(text.ToString())!;
        node.AsObject().Remove("tags");
        foreach (var path in node["paths"]!.AsObject())
            foreach (var operation in path.Value!.AsObject())
                if (operation.Value is JsonObject body) body.Remove("tags");
        return node;
    }

    private static async Task<Dictionary<string, OpenApiDocument>> Generate(bool grouped)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Testing" });
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddControllers().AddApplicationPart(typeof(EstruturaParadasController).Assembly);
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen(options =>
        {
            options.SwaggerDoc("v1", new() { Title = "NoPonto API", Version = "v1" });
            options.SwaggerDoc("admin", new() { Title = "NoPonto Admin API", Version = "v1" });
            var xml = Path.Combine(AppContext.BaseDirectory, typeof(EstruturaParadasController).Assembly.GetName().Name + ".xml");
            if (File.Exists(xml)) options.IncludeXmlComments(xml, includeControllerXmlComments: true);
            options.DocInclusionPredicate((document, api) => string.IsNullOrWhiteSpace(api.GroupName)
                ? document == "v1" : string.Equals(api.GroupName, document, StringComparison.OrdinalIgnoreCase));
            if (grouped)
            {
                options.TagActionsBy(SwaggerGroups.Tags);
                options.DocumentFilter<SwaggerTagDescriptionsFilter>();
            }
            else options.TagActionsBy(api =>
            {
                var controller = api.ActionDescriptor.RouteValues["controller"];
                return [string.IsNullOrWhiteSpace(controller) ? "Outros" : controller];
            });
        });
        await using var app = builder.Build();
        app.MapControllers();
        app.MapGet("/", () => "Hello World!");
        await app.StartAsync();
        try
        {
            var generator = app.Services.GetRequiredService<ISwaggerProvider>();
            return new() { ["v1"] = generator.GetSwagger("v1"), ["admin"] = generator.GetSwagger("admin") };
        }
        finally { await app.StopAsync(); }
    }
}
