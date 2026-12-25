using System.Security.Cryptography;
using System.Text;

namespace NoPonto.Application.Conta;

// Codigo de recuperacao longo, de uso unico: 16 caracteres em 4 blocos
// (XXXX-XXXX-XXXX-XXXX), alfabeto de 31 sem ambiguos (sem 0, 1, I, L,
// O), cerca de 79 bits. O servidor guarda so o SHA-256 do codigo
// normalizado; como ele e aleatorio e longo, hash rapido basta e nao
// consome o Argon2 da senha.
public static class CodigoRecuperacaoConta
{
    public const string Alfabeto = "ABCDEFGHJKMNPQRSTUVWXYZ23456789";
    public const int Tamanho = 16;

    public static string Gerar()
    {
        var caracteres = new char[Tamanho];
        for (var i = 0; i < Tamanho; i++)
            caracteres[i] = Alfabeto[RandomNumberGenerator.GetInt32(Alfabeto.Length)];
        return Formatar(new string(caracteres));
    }

    public static string Formatar(string normalizado) => string.Join(
        "-", Enumerable.Range(0, 4).Select(i => normalizado.Substring(i * 4, 4)));

    // Aceita com ou sem hifens/espacos e em minusculas. Devolve nulo
    // para qualquer formato fora do alfabeto e do tamanho.
    public static string? Normalizar(string? codigo)
    {
        if (string.IsNullOrWhiteSpace(codigo) || codigo.Length > 64) return null;
        var limpo = new string(codigo
            .Where(c => c is not ('-' or ' ' or '\t'))
            .Select(char.ToUpperInvariant)
            .ToArray());
        return limpo.Length == Tamanho && limpo.All(Alfabeto.Contains)
            ? limpo
            : null;
    }

    public static string Hash(string codigoFormatadoOuNormalizado)
    {
        var normalizado = Normalizar(codigoFormatadoOuNormalizado)
            ?? throw new ArgumentException("Codigo de recuperacao invalido.");
        return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(normalizado)))
            .ToLowerInvariant();
    }

    // Comparacao em tempo constante. Codigo malformado tambem passa
    // pelo hash e pela comparacao para nao responder mais rapido.
    public static bool Conferir(string? codigoDigitado, string? hashSalvo)
    {
        var normalizado = Normalizar(codigoDigitado);
        var calculado = SHA256.HashData(
            Encoding.UTF8.GetBytes(normalizado ?? ""));
        var esperado = new byte[32];
        var valido = false;
        try
        {
            var bytes = Convert.FromHexString(hashSalvo ?? "");
            if (bytes.Length == 32)
            {
                esperado = bytes;
                valido = true;
            }
        }
        catch (FormatException) { valido = false; }
        return normalizado is not null && valido &&
               CryptographicOperations.FixedTimeEquals(calculado, esperado);
    }
}
