using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace NoPonto.API;

// Organizacao das secoes do Swagger. Isto muda somente a tag, a ordem e a
// descricao das secoes nos documentos "v1" (comum) e "admin": nenhuma rota,
// contrato, autenticacao ou comportamento da API passa por aqui. O documento
// de cada operacao continua definido pelo GroupName dos controllers e pelo
// DocInclusionPredicate do Program.cs.
internal static class SwaggerGroups
{
    // Ordem e descricao das secoes do documento comum (v1).
    internal static readonly (string Nome, string Descricao)[] SecoesComum =
    [
        ("Catálogo", "Modais, linhas, sentidos e versões de padrão do catálogo de transporte."),
        ("Paradas e Estações", "Consulta de paradas e estações e os eventos previstos nelas."),
        ("Veículos", "Posições de ônibus e BRT em tempo real e localização unificada."),
        ("Rotas", "Busca de lugares e cálculo de rotas multimodais com baldeações."),
        ("Trens", "Grade de trens, snapshot de veículos ferroviários e atualização por estação."),
        ("Barcas", "Grade, próximas saídas e posição estimada das barcas."),
        ("Radar", "Sessões de espera, programações recorrentes e notificações push do Radar."),
        ("Frequência e Movimento", "Frequência das linhas e movimento de embarques do Jaé. Movimento não é lotação medida."),
        ("Tarifas e Pagamentos", "Tarifas por modal e linha e formas de pagamento aceitas."),
        ("Pontos de Interesse", "Pontos de interesse associados às paradas de um padrão."),
        ("Conta e Perfil", "Conta opcional, perfil público, favoritos sincronizados e conquistas."),
        ("Avaliações e Denúncias", "Avaliações de linhas e paradas e denúncias de conteúdo."),
        ("Avisos e Reportes", "Avisos do aplicativo, versão anunciada e reportes dos usuários."),
        ("Clima", "Condições do tempo para o contexto da viagem."),
        ("Sistema e Compatibilidade", "Saúde da API e das fontes e endpoints de compatibilidade."),
    ];

    // Ordem e descricao das secoes do documento administrativo (admin).
    internal static readonly (string Nome, string Descricao)[] SecoesAdmin =
    [
        ("Admin · Login", "Sessão do painel administrativo."),
        ("Admin · Painel", "Resumo do painel: fontes, instalações, versões e estatísticas."),
        ("Admin · Servidor", "Estado do servidor que hospeda a API."),
        ("Admin · Estrutura", "Catálogo estrutural: linhas, paradas, apelidos, importação GTFS e auditoria de traçado."),
        ("Admin · Tarifas", "Tarifas, exceções e formas de pagamento por linha e modal."),
        ("Admin · Frequência e Movimento", "Frequência observada e importação e cobertura do movimento Jaé."),
        ("Admin · ETA Shadow", "Medições em sombra de ETA e fusão de fontes, sem efeito no ETA exibido."),
        ("Admin · Rotas", "Diagnóstico administrativo do cálculo de rotas."),
        ("Admin · POIs", "Curadoria dos pontos de interesse."),
        ("Admin · Avisos", "Criação e anúncio de avisos e de atualização do aplicativo."),
        ("Admin · Reportes", "Triagem e resposta aos reportes dos usuários."),
        ("Admin · Avaliações e Denúncias", "Moderação de avaliações, denúncias e contas denunciadas."),
        ("Admin · Contas", "Aprovação e recusa de contas pendentes."),
        ("Administração", "Operações administrativas sem seção própria."),
    ];

    internal static IList<string> Tags(ApiDescription api)
    {
        api.ActionDescriptor.RouteValues.TryGetValue("controller", out var controller);
        controller ??= "";
        if (string.Equals(api.GroupName, "admin", StringComparison.OrdinalIgnoreCase))
        {
            return controller switch
            {
                "AdminLogin" => ["Admin · Login"],
                "AdminPainel" => ["Admin · Painel"],
                "AdminServidor" => ["Admin · Servidor"],
                "AdminEstrutura" or "AdminAuditoriaTracado" or "AdminImportacaoGtfs"
                    or "AdminApelidosLinhas" => ["Admin · Estrutura"],
                "AdminTarifas" => ["Admin · Tarifas"],
                "AdminFrequencia" or "Jae" => ["Admin · Frequência e Movimento"],
                "AdminEtaShadow" or "AdminFusaoFontes" => ["Admin · ETA Shadow"],
                "AdminRotas" => ["Admin · Rotas"],
                "AdminPoisCuradoria" => ["Admin · POIs"],
                "AdminAvisos" => ["Admin · Avisos"],
                "AdminReportes" => ["Admin · Reportes"],
                "AdminAvaliacoes" or "AdminDenuncias" => ["Admin · Avaliações e Denúncias"],
                "AdminContas" => ["Admin · Contas"],
                _ => ["Administração"]
            };
        }
        if (controller.StartsWith("Radar", StringComparison.Ordinal)) return ["Radar"];
        return controller switch
        {
            "Modais" or "EstruturaLinhas" or "EstruturaSentidos" or "Sentidos"
                or "PadroesVersoes" => ["Catálogo"],
            "EstruturaParadas" or "EventosParada" => ["Paradas e Estações"],
            "Veiculos" or "UnifiedLocation" => ["Veículos"],
            "Rotas" => ["Rotas"],
            "RailVehicles" or "TrensRjRefresh" or "Trem" => ["Trens"],
            "Barcas" => ["Barcas"],
            "Frequencia" or "Jae" => ["Frequência e Movimento"],
            "Tarifas" or "FormasPagamento" => ["Tarifas e Pagamentos"],
            "PoisPublicos" => ["Pontos de Interesse"],
            "Conta" or "PerfilPublico" or "Conquistas" => ["Conta e Perfil"],
            "Avaliacoes" or "Denuncias" => ["Avaliações e Denúncias"],
            "Avisos" or "Reportes" => ["Avisos e Reportes"],
            "Clima" => ["Clima"],
            _ => ["Sistema e Compatibilidade"]
        };
    }
}

// Publica as secoes na ordem definida acima, com descricao, listando somente
// as que tem operacoes no documento. Tag desconhecida continua aparecendo no
// fim, sem descricao, em vez de sumir da documentacao.
internal sealed class SwaggerTagDescriptionsFilter : IDocumentFilter
{
    public void Apply(OpenApiDocument swaggerDoc, DocumentFilterContext context)
    {
        var secoes = string.Equals(context.DocumentName, "admin", StringComparison.OrdinalIgnoreCase)
            ? SwaggerGroups.SecoesAdmin
            : SwaggerGroups.SecoesComum;
        var usadas = swaggerDoc.Paths.Values
            .SelectMany(path => path.Operations.Values)
            .SelectMany(operation => operation.Tags)
            .Select(tag => tag.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var ordenadas = secoes
            .Where(secao => usadas.Contains(secao.Nome, StringComparer.Ordinal))
            .Select(secao => new OpenApiTag { Name = secao.Nome, Description = secao.Descricao })
            .ToList();
        ordenadas.AddRange(usadas
            .Where(nome => secoes.All(secao => secao.Nome != nome))
            .Order(StringComparer.Ordinal)
            .Select(nome => new OpenApiTag { Name = nome }));
        swaggerDoc.Tags = ordenadas;
    }
}
