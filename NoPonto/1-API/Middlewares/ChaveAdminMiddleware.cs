using System.Security.Cryptography;
using System.Text;
using NoPonto.API.Seguranca;

namespace NoPonto.API.Middlewares;

// Classifica as rotas que exigem a chave de admin: tudo em /admin e as
// escritas fora dele (tarifas, formas de pagamento e importacao de POIs).
// Leitura publica e escrita do app (Radar, com token proprio) ficam fora.
public static class RotasAdministrativas
{
    public static bool ExigeChaveAdmin(string metodo, string caminho)
    {
        var rota = caminho.TrimEnd('/').ToLowerInvariant();
        if (rota == "/admin" || rota.StartsWith("/admin/"))
            return true;

        if (HttpMethods.IsGet(metodo) || HttpMethods.IsHead(metodo) || HttpMethods.IsOptions(metodo))
            return false;

        return rota.StartsWith("/tarifas/")
            || rota == "/tarifas"
            || rota.Contains("/formas-pagamento")
            || rota.StartsWith("/pois/");
    }
}

// Exige o header X-Admin-Key nas rotas administrativas. A chave vem da
// configuracao Seguranca:ChaveAdmin (variavel SEGURANCA__CHAVE_ADMIN) e a
// comparacao e em tempo constante. Sem chave configurada, ou curta demais,
// a rota responde 503: falha fechada, nunca aberta.
public sealed class ChaveAdminMiddleware
{
    public const string HeaderChave = "X-Admin-Key";
    public const int TamanhoMinimoChave = 32;

    private static readonly object TravaFalhas = new();
    private static int _falhasNaJanela;
    private static DateTimeOffset _inicioJanela = DateTimeOffset.MinValue;

    private readonly RequestDelegate _next;
    private readonly byte[]? _chaveEsperada;
    private readonly SessaoAdmin? _sessao;
    private readonly ILogger<ChaveAdminMiddleware> _logger;

    public ChaveAdminMiddleware(
        RequestDelegate next,
        IConfiguration configuration,
        ILogger<ChaveAdminMiddleware> logger,
        SessaoAdmin? sessao = null)
    {
        _next = next;
        _logger = logger;
        _sessao = sessao;
        // A variavel SEGURANCA__CHAVE_ADMIN vira a chave Seguranca:CHAVE_ADMIN.
        var chave = configuration["Seguranca:CHAVE_ADMIN"] ?? configuration["Seguranca:ChaveAdmin"];
        _chaveEsperada = !string.IsNullOrWhiteSpace(chave) && chave.Length >= TamanhoMinimoChave
            ? Encoding.UTF8.GetBytes(chave)
            : null;
        if (_chaveEsperada is null && _sessao?.Configurado != true)
            _logger.LogError(
                "Seguranca:ChaveAdmin ausente ou com menos de {minimo} caracteres; rotas administrativas respondem 503.",
                TamanhoMinimoChave);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var rota = (context.Request.Path.Value ?? string.Empty).TrimEnd('/');
        // Login e a porta de entrada do painel: isento da chave aqui, mas
        // continua classificado como administrativo para o rate limiting.
        var ehLogin = HttpMethods.IsPost(context.Request.Method)
            && string.Equals(rota, "/admin/login", StringComparison.OrdinalIgnoreCase);
        if (ehLogin
            || !RotasAdministrativas.ExigeChaveAdmin(context.Request.Method, context.Request.Path.Value ?? string.Empty))
        {
            await _next(context);
            return;
        }

        if (_chaveEsperada is null && _sessao?.Configurado != true)
        {
            await Responder(context, StatusCodes.Status503ServiceUnavailable,
                "Rotas administrativas indisponiveis: chave de admin nao configurada.");
            return;
        }

        var chaveRecebida = context.Request.Headers[HeaderChave].ToString();
        var valida = _chaveEsperada is not null && chaveRecebida.Length > 0
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(chaveRecebida), _chaveEsperada);
        // Painel entra com cookie de sessao; Swagger e scripts, com a chave.
        var viaSessao = !valida && _sessao is not null
            && _sessao.TokenValido(
                context.Request.Cookies[SessaoAdmin.NomeCookie], DateTimeOffset.UtcNow);
        if (!valida && !viaSessao)
        {
            RegistrarFalha();
            _logger.LogWarning(
                "Tentativa administrativa sem chave valida: {metodo} {rota} de {ip}",
                context.Request.Method, context.Request.Path,
                context.Connection.RemoteIpAddress);
            await Responder(context, StatusCodes.Status401Unauthorized,
                "Chave de admin ausente ou invalida.");
            return;
        }

        // Via de acesso para a auditoria das escritas administrativas;
        // nao ha identidade de usuario, o ator e sessao ou chave.
        context.Items["AdminAtor"] = viaSessao ? "sessao" : "chave";
        _logger.LogInformation(
            "Acesso administrativo via {via}: {metodo} {rota} de {ip}",
            viaSessao ? "sessao" : "chave",
            context.Request.Method, context.Request.Path,
            context.Connection.RemoteIpAddress);
        await _next(context);
    }

    // Alerta em nivel de erro ao passar de 10 falhas por minuto, para o log
    // deixar de ser so registro e virar sinal de possivel ataque.
    private void RegistrarFalha()
    {
        lock (TravaFalhas)
        {
            var agora = DateTimeOffset.UtcNow;
            if (agora - _inicioJanela > TimeSpan.FromMinutes(1))
            {
                _inicioJanela = agora;
                _falhasNaJanela = 0;
            }
            if (++_falhasNaJanela == 11)
                _logger.LogError("Alerta: mais de 10 tentativas administrativas sem chave valida em um minuto.");
        }
    }

    private static async Task Responder(HttpContext context, int status, string titulo)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "application/problem+json";
        await context.Response.WriteAsJsonAsync(new { status, title = titulo });
    }
}
