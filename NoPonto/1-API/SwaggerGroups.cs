using Microsoft.AspNetCore.Mvc.ApiExplorer;

namespace NoPonto.API;

internal static class SwaggerGroups
{
    internal static IList<string> Tags(ApiDescription api)
    {
        api.ActionDescriptor.RouteValues.TryGetValue("controller", out var controller);
        controller ??= "";
        if (string.Equals(api.GroupName, "admin", StringComparison.OrdinalIgnoreCase))
        {
            return controller switch
            {
                "AdminEtaShadow" or "AdminFusaoFontes" => ["Admin · ETA Shadow"],
                "AdminFrequencia" => ["Admin · Frequência"],
                "AdminLogin" => ["Admin · Login"],
                "AdminAvisos" => ["Admin · Avisos"],
                "AdminReportes" => ["Admin · Reportes"],
                "AdminServidor" => ["Admin · Servidor"],
                "AdminPainel" => ["Admin · Painel"],
                "AdminTarifas" => ["Admin · Tarifas"],
                "AdminRotas" => ["Admin · Rotas"],
                "AdminEstrutura" or "AdminAuditoriaTracado" or "AdminImportacaoGtfs" => ["Admin · Estrutura"],
                "AdminPoisCuradoria" => ["Admin · POIs"],
                _ => ["Administração"]
            };
        }
        if (controller.StartsWith("Radar", StringComparison.Ordinal)) return ["Radar"];
        return controller switch
        {
            "Modais" or "EstruturaLinhas" or "EstruturaSentidos" or "PadroesVersoes" => ["Catálogo"],
            "EstruturaParadas" or "EventosParada" => ["Paradas e Estações"],
            "Veiculos" or "UnifiedLocation" => ["Veículos"],
            "RailVehicles" or "TrensRjRefresh" => ["Trens"],
            "Tarifas" or "FormasPagamento" => ["Tarifas e Pagamentos"],
            "PoisPublicos" => ["Pontos de Interesse"],
            "Frequencia" => ["Frequência"],
            _ => ["Sistema e Compatibilidade"]
        };
    }
}
