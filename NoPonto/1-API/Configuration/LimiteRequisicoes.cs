using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using NoPonto.API.Middlewares;

namespace NoPonto.API.Configuration;

// Rate limiting por IP, com limite apertado nas rotas administrativas para
// inviabilizar brute force da chave. Limites configuraveis em Seguranca:*;
// health fica sem limite para nao derrubar os checks de infraestrutura.
public static class LimiteRequisicoes
{
    public static IServiceCollection AdicionarLimiteRequisicoes(
        this IServiceCollection services, IConfiguration configuration)
    {
        var limiteAdmin = Positivo(configuration["Seguranca:LIMITE_ADMIN_POR_MINUTO"] ?? configuration["Seguranca:LimiteAdminPorMinuto"], 30);
        var limitePublico = Positivo(configuration["Seguranca:LIMITE_PUBLICO_POR_MINUTO"] ?? configuration["Seguranca:LimitePublicoPorMinuto"], 600);
        var limiteAdminGlobal = Positivo(configuration["Seguranca:LIMITE_ADMIN_GLOBAL_POR_MINUTO"] ?? configuration["Seguranca:LimiteAdminGlobalPorMinuto"], 60);
        // Reporte e escrita publica que dispara Discord: limite proprio
        // bem abaixo do publico geral. A fila do app envia em sequencia e
        // retenta com atraso, entao 10/min nao trava uso legitimo nem
        // retry; segura script rotacionando instalacao do mesmo IP.
        var limiteReportes = Positivo(configuration["Seguranca:LIMITE_REPORTES_POR_MINUTO"] ?? configuration["Seguranca:LimiteReportesPorMinuto"], 10);
        // Rotas do app (/rotas): calculo e a consulta mais pesada da
        // API publica (PostGIS, ate duas baldeacoes) e a busca de
        // lugares chama o Nominatim; os dois ficam bem abaixo do
        // limite publico geral, em tetos separados para o
        // autocomplete digitando nao consumir o teto do calculo.
        // 30 calculos/min por IP cobre recalculo ao trocar filtro
        // sem abrir script; 120 buscas/min cobre digitacao com
        // debounce nos dois campos. O adm segue nos tetos de admin.
        var limiteRotasCalculo = Positivo(configuration["Seguranca:LIMITE_ROTAS_CALCULO_POR_MINUTO"] ?? configuration["Seguranca:LimiteRotasCalculoPorMinuto"], 30);
        var limiteRotasLugares = Positivo(configuration["Seguranca:LIMITE_ROTAS_LUGARES_POR_MINUTO"] ?? configuration["Seguranca:LimiteRotasLugaresPorMinuto"], 120);
        // Clima (/clima): leitura publica com cache por regiao e
        // hora atras de fonte externa gratuita. 60/min por IP
        // cobre abrir rotina e trocar destino sem virar proxy.
        var limiteClima = Positivo(configuration["Seguranca:LIMITE_CLIMA_POR_MINUTO"] ?? configuration["Seguranca:LimiteClimaPorMinuto"], 60);

        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = async (contexto, ct) =>
            {
                if (contexto.Lease.TryGetMetadata(MetadataName.RetryAfter, out var espera))
                    contexto.HttpContext.Response.Headers.RetryAfter =
                        ((int)espera.TotalSeconds).ToString();
                contexto.HttpContext.Response.ContentType = "application/problem+json";
                var reportes = EhEnvioReporte(contexto.HttpContext.Request);
                var rotas = TipoLimiteRotas(contexto.HttpContext.Request) is not null;
                var clima = EhLeituraClima(contexto.HttpContext.Request);
                await contexto.HttpContext.Response.WriteAsJsonAsync(
                    new
                    {
                        status = 429,
                        code = reportes ? "limite_reportes"
                            : rotas ? "limite_rotas"
                            : clima ? "limite_clima"
                            : "limite_de_requisicoes",
                        title = "Muitas requisicoes. Tente novamente em instantes.",
                    }, ct);
            };
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(contexto =>
            {
                var rota = contexto.Request.Path.Value ?? string.Empty;
                if (rota.StartsWith("/health", StringComparison.OrdinalIgnoreCase))
                    return RateLimitPartition.GetNoLimiter("health");

                var ip = contexto.Connection.RemoteIpAddress?.ToString() ?? "desconhecido";
                var administrativa = RotasAdministrativas.ExigeChaveAdmin(contexto.Request.Method, rota);
                return RateLimitPartition.GetFixedWindowLimiter(
                    $"{(administrativa ? "admin" : "publico")}:{ip}",
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = administrativa ? limiteAdmin : limitePublico,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    });
            }),
                // Teto global das rotas administrativas, independente do IP:
                // cobre origem rotacionando atras de tunel ou ataque distribuido.
                PartitionedRateLimiter.Create<HttpContext, string>(contexto =>
                    RotasAdministrativas.ExigeChaveAdmin(contexto.Request.Method, contexto.Request.Path.Value ?? string.Empty)
                        ? RateLimitPartition.GetFixedWindowLimiter("admin-global",
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = limiteAdminGlobal,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                            })
                        : RateLimitPartition.GetNoLimiter("publico")),
                // Envio de reporte: teto por IP somado ao limite publico
                // geral, ao limite por instalacao e ao teto global de
                // notificacao no servico de reportes.
                PartitionedRateLimiter.Create<HttpContext, string>(contexto =>
                    EhEnvioReporte(contexto.Request)
                        ? RateLimitPartition.GetFixedWindowLimiter(
                            $"reportes:{contexto.Connection.RemoteIpAddress?.ToString() ?? "desconhecido"}",
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = limiteReportes,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                            })
                        : RateLimitPartition.GetNoLimiter("sem-reporte")),
                // Rotas do app: teto por IP somado ao limite publico
                // geral, separado entre calculo e busca de lugares.
                PartitionedRateLimiter.Create<HttpContext, string>(contexto =>
                {
                    var tipo = TipoLimiteRotas(contexto.Request);
                    if (tipo is null)
                        return RateLimitPartition.GetNoLimiter("sem-rotas");
                    var ip = contexto.Connection.RemoteIpAddress?.ToString()
                        ?? "desconhecido";
                    return RateLimitPartition.GetFixedWindowLimiter(
                        $"rotas-{tipo}:{ip}",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = tipo == "lugares"
                                ? limiteRotasLugares : limiteRotasCalculo,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0,
                        });
                }),
                // Clima: teto por IP somado ao limite publico geral.
                PartitionedRateLimiter.Create<HttpContext, string>(contexto =>
                    EhLeituraClima(contexto.Request)
                        ? RateLimitPartition.GetFixedWindowLimiter(
                            $"clima:{contexto.Connection.RemoteIpAddress?.ToString() ?? "desconhecido"}",
                            _ => new FixedWindowRateLimiterOptions
                            {
                                PermitLimit = limiteClima,
                                Window = TimeSpan.FromMinutes(1),
                                QueueLimit = 0,
                            })
                        : RateLimitPartition.GetNoLimiter("sem-clima")));
        });
        return services;
    }

    // Atras de tunel/proxy, o IP real vem em X-Forwarded-For. So confiar no
    // header com Seguranca:ConfiarProxy=true, porque exposto direto ele pode
    // ser forjado para furar o limite por IP.
    public static IApplicationBuilder UsarProxyConfiavelSeConfigurado(
        this IApplicationBuilder app, IConfiguration configuration)
    {
        if (!bool.TryParse(configuration["Seguranca:CONFIAR_PROXY"] ?? configuration["Seguranca:ConfiarProxy"], out var confiar) || !confiar)
            return app;

        var opcoes = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
        };
        opcoes.KnownNetworks.Clear();
        opcoes.KnownProxies.Clear();
        return app.UseForwardedHeaders(opcoes);
    }

    // Escrita publica de reporte: criacao, complemento e "tambem
    // aconteceu" dividem o mesmo teto por IP.
    private static bool EhEnvioReporte(HttpRequest request)
    {
        if (!HttpMethods.IsPost(request.Method))
            return false;
        var rota = request.Path.Value?.TrimEnd('/') ?? string.Empty;
        return string.Equals(rota, "/reportes", StringComparison.OrdinalIgnoreCase)
            || (rota.StartsWith("/reportes/", StringComparison.OrdinalIgnoreCase)
                && (rota.EndsWith("/complemento", StringComparison.OrdinalIgnoreCase)
                    || rota.EndsWith("/tambem-aconteceu",
                        StringComparison.OrdinalIgnoreCase)));
    }

    // Classifica as rotas publicas do app para o teto proprio:
    // "lugares" na busca de autocomplete, "calculo" no calculo
    // comum e no progressivo, null fora de /rotas (o adm usa os
    // tetos de admin). Metodo errado nao entra: cai no 404/405 do
    // roteamento, ainda sob o limite publico geral.
    internal static string? TipoLimiteRotas(HttpRequest request)
    {
        var rota = request.Path.Value?.TrimEnd('/') ?? string.Empty;
        if (HttpMethods.IsGet(request.Method)
            && string.Equals(rota, "/rotas/lugares",
                StringComparison.OrdinalIgnoreCase))
            return "lugares";
        if (HttpMethods.IsPost(request.Method)
            && (string.Equals(rota, "/rotas/direta",
                    StringComparison.OrdinalIgnoreCase)
                || string.Equals(rota, "/rotas/direta/progressivo",
                    StringComparison.OrdinalIgnoreCase)))
            return "calculo";
        return null;
    }

    // Leitura publica do clima; metodo errado cai no 404/405 do
    // roteamento, ainda sob o limite publico geral.
    internal static bool EhLeituraClima(HttpRequest request) =>
        HttpMethods.IsGet(request.Method)
        && string.Equals(request.Path.Value?.TrimEnd('/'), "/clima",
            StringComparison.OrdinalIgnoreCase);

    private static int Positivo(string? valor, int padrao) =>
        int.TryParse(valor, out var numero) && numero > 0 ? numero : padrao;
}
