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
                await contexto.HttpContext.Response.WriteAsJsonAsync(
                    new
                    {
                        status = 429,
                        code = reportes ? "limite_reportes" : "limite_de_requisicoes",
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
                        : RateLimitPartition.GetNoLimiter("sem-reporte")));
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

    private static int Positivo(string? valor, int padrao) =>
        int.TryParse(valor, out var numero) && numero > 0 ? numero : padrao;
}
