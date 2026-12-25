using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace NoPonto.Application.Conta;

// Hash de senha com Argon2id medido no servidor: 64 MiB, 3 voltas,
// paralelismo 1. Formato versionado para aumentar parametros depois
// sem trocar a senha de ninguem. No maximo 2 verificacoes ao mesmo
// tempo e fila curta: fila cheia recusa rapido em vez de travar o
// login de todo mundo atras de tentativa abusiva.
public sealed class SenhaConta
{
    public const int MemoriaKiB = 65536;
    public const int Voltas = 3;
    private readonly SemaphoreSlim _portao = new(2, 2);
    private int _esperando;

    public async Task<string?> GerarHashAsync(string senha, CancellationToken ct)
    {
        if (!await EntrarAsync(ct)) return null;
        try
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = await Task.Run(() => Derivar(senha, salt, MemoriaKiB, Voltas), ct);
            return $"argon2id$v1$m={MemoriaKiB},t={Voltas},p=1$" +
                   $"{Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
        }
        finally { _portao.Release(); }
    }

    // Retorna null quando a fila esta cheia (limite temporario).
    public async Task<bool?> ConferirAsync(string senha, string? hashSalvo, CancellationToken ct)
    {
        if (!await EntrarAsync(ct)) return null;
        try
        {
            return await Task.Run(() => Conferir(senha, hashSalvo), ct);
        }
        finally { _portao.Release(); }
    }

    private async Task<bool> EntrarAsync(CancellationToken ct)
    {
        if (Interlocked.Increment(ref _esperando) > 6)
        {
            Interlocked.Decrement(ref _esperando);
            return false;
        }
        try
        {
            return await _portao.WaitAsync(TimeSpan.FromSeconds(3), ct);
        }
        finally { Interlocked.Decrement(ref _esperando); }
    }

    private static byte[] Derivar(string senha, byte[] salt, int memoriaKiB, int voltas)
    {
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(senha))
        {
            Salt = salt,
            MemorySize = memoriaKiB,
            Iterations = voltas,
            DegreeOfParallelism = 1,
        };
        return argon.GetBytes(32);
    }

    private static bool Conferir(string senha, string? hashSalvo)
    {
        // Sem conta ou hash invalido, deriva contra um salt fixo para o
        // tempo de resposta nao entregar se o nick existe.
        var salt = new byte[16];
        var esperado = new byte[32];
        var memoria = MemoriaKiB;
        var voltas = Voltas;
        var valido = false;
        try
        {
            var partes = (hashSalvo ?? "").Split('$');
            if (partes.Length == 5 && partes[0] == "argon2id" && partes[1] == "v1")
            {
                foreach (var parametro in partes[2].Split(','))
                {
                    var kv = parametro.Split('=');
                    if (kv.Length != 2 || !int.TryParse(kv[1], out var valor)) continue;
                    if (kv[0] == "m") memoria = Math.Clamp(valor, 8192, 262144);
                    if (kv[0] == "t") voltas = Math.Clamp(valor, 1, 10);
                }
                salt = Convert.FromBase64String(partes[3]);
                esperado = Convert.FromBase64String(partes[4]);
                valido = salt.Length >= 8 && esperado.Length == 32;
            }
        }
        catch (FormatException) { valido = false; }
        var calculado = Derivar(senha, salt, memoria, voltas);
        return valido && CryptographicOperations.FixedTimeEquals(calculado, esperado);
    }
}
