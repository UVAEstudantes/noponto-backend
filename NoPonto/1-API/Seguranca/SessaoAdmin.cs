using System.Security.Cryptography;
using System.Text;

namespace NoPonto.API.Seguranca;

// Login do painel admin: senha conferida contra hash PBKDF2 no ambiente
// (SEGURANCA__SENHA_ADMIN_HASH) e sessao em cookie httpOnly assinado com
// segredo proprio (SEGURANCA__SESSAO_ADMIN_SEGREDO). A chave de admin nunca
// vai para o navegador; ela continua valendo para Swagger e scripts.
// Formato do hash sem "$" nem "#", porque o merge do .env no deploy recusa
// valor com "$": pbkdf2-sha256.<iteracoes>.<salt-b64url>.<hash-b64url>
public sealed class SessaoAdmin
{
    public const string NomeCookie = "noponto_admin";
    public const int IteracoesPadrao = 210_000;

    private readonly string? _hashConfigurado;
    private readonly byte[]? _segredo;
    private readonly TimeSpan _duracao;

    public SessaoAdmin(IConfiguration configuration)
    {
        _hashConfigurado = configuration["Seguranca:SENHA_ADMIN_HASH"]
            ?? configuration["Seguranca:SenhaAdminHash"];
        var segredo = configuration["Seguranca:SESSAO_ADMIN_SEGREDO"]
            ?? configuration["Seguranca:SessaoAdminSegredo"];
        _segredo = !string.IsNullOrWhiteSpace(segredo) && segredo.Length >= 32
            ? Encoding.UTF8.GetBytes(segredo)
            : null;
        var horas = int.TryParse(
            configuration["Seguranca:SESSAO_ADMIN_HORAS"]
            ?? configuration["Seguranca:SessaoAdminHoras"], out var valor)
            ? Math.Clamp(valor, 1, 168)
            : 12;
        _duracao = TimeSpan.FromHours(horas);
    }

    // Login so existe com hash e segredo configurados; meio configurado
    // responde indisponivel sem abrir nada.
    public bool Configurado => _segredo is not null
        && !string.IsNullOrWhiteSpace(_hashConfigurado)
        && TentarLerHash(_hashConfigurado, out _, out _, out _);

    public TimeSpan Duracao => _duracao;

    public bool SenhaConfere(string? senha)
    {
        if (!Configurado || string.IsNullOrEmpty(senha)) return false;
        if (!TentarLerHash(_hashConfigurado!, out var iteracoes, out var salt, out var esperado))
            return false;
        var calculado = Rfc2898DeriveBytes.Pbkdf2(
            senha, salt, iteracoes, HashAlgorithmName.SHA256, esperado.Length);
        return CryptographicOperations.FixedTimeEquals(calculado, esperado);
    }

    // Token: v1.<expira-unix>.<impressao-do-hash>.<assinatura-b64url>. A
    // impressao do hash faz trocar a senha invalidar as sessoes abertas.
    public string EmitirToken(DateTimeOffset agora)
    {
        var expira = agora.Add(_duracao).ToUnixTimeSeconds();
        var payload = $"v1.{expira}.{ImpressaoDoHash()}";
        return $"{payload}.{Assinar(payload)}";
    }

    public bool TokenValido(string? token, DateTimeOffset agora)
    {
        if (_segredo is null || string.IsNullOrWhiteSpace(token)) return false;
        var partes = token.Split('.');
        if (partes.Length != 4 || partes[0] != "v1") return false;
        if (!long.TryParse(partes[1], out var expira)) return false;
        if (expira <= agora.ToUnixTimeSeconds()) return false;
        if (!string.Equals(partes[2], ImpressaoDoHash(), StringComparison.Ordinal))
            return false;
        var payload = string.Join('.', partes.Take(3));
        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(partes[3]), Encoding.UTF8.GetBytes(Assinar(payload)));
    }

    public CookieOptions OpcoesCookie(bool https) => new()
    {
        HttpOnly = true,
        Secure = https,
        SameSite = SameSiteMode.Lax,
        Path = "/admin",
        MaxAge = _duracao,
        IsEssential = true,
    };

    // Gera o hash para colar no .env do servidor. A senha nao passa por chat
    // nem fica salva: quem gera e o proprio servidor, lendo do terminal.
    public static string GerarHash(string senha, int iteracoes = IteracoesPadrao)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(
            senha, salt, iteracoes, HashAlgorithmName.SHA256, 32);
        return $"pbkdf2-sha256.{iteracoes}.{Base64Url(salt)}.{Base64Url(hash)}";
    }

    private string ImpressaoDoHash()
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(_hashConfigurado ?? ""));
        return Base64Url(bytes[..9]);
    }

    private string Assinar(string payload)
    {
        using var hmac = new HMACSHA256(_segredo!);
        return Base64Url(hmac.ComputeHash(Encoding.UTF8.GetBytes(payload)));
    }

    private static bool TentarLerHash(string valor, out int iteracoes,
        out byte[] salt, out byte[] hash)
    {
        iteracoes = 0;
        salt = [];
        hash = [];
        var partes = valor.Split('.');
        if (partes.Length != 4 || partes[0] != "pbkdf2-sha256") return false;
        if (!int.TryParse(partes[1], out iteracoes) || iteracoes is < 10_000 or > 2_000_000)
            return false;
        try
        {
            salt = DeBase64Url(partes[2]);
            hash = DeBase64Url(partes[3]);
        }
        catch (FormatException)
        {
            return false;
        }
        return salt.Length >= 8 && hash.Length >= 16;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] DeBase64Url(string valor)
    {
        var texto = valor.Replace('-', '+').Replace('_', '/');
        texto = texto.PadRight(texto.Length + (4 - texto.Length % 4) % 4, '=');
        return Convert.FromBase64String(texto);
    }
}
