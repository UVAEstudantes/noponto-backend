namespace NoPonto.API.Middlewares;

// Cabecalhos de seguranca basicos em todas as respostas.
public sealed class CabecalhosSegurancaMiddleware
{
    private readonly RequestDelegate _next;

    public CabecalhosSegurancaMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var cabecalhos = context.Response.Headers;
            cabecalhos["X-Content-Type-Options"] = "nosniff";
            cabecalhos["X-Frame-Options"] = "DENY";
            cabecalhos["Referrer-Policy"] = "no-referrer";
            cabecalhos["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            return Task.CompletedTask;
        });
        await _next(context);
    }
}
