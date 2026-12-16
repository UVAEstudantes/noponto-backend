using System.Globalization;
using System.Security.Cryptography;

namespace NoPonto.Application.Radar;

// Token de uso unico de escopo minimo para o botao Silenciar do aviso
// previo: autoriza somente pular aquela ocorrencia daquela programacao da
// instalacao dona, ate uma hora depois do inicio (janela da sessao). Viaja
// nos dados do push para o receiver nativo executar com o processo morto,
// sem expor a credencial da instalacao ao storage nativo nem ao payload:
// vazado, ele nao le nem altera nada alem de pular essa ocorrencia, e o
// pulo e idempotente. Assinatura HMAC com subchave derivada da chave do
// RadarTokenProtector (mesmo arquivo protegido do push em producao), com
// separacao de dominio para nao reusar a chave de criptografia dos tokens.
public static class RadarAvisoPrevioToken
{
    private const string Dominio = "radar-aviso-previo-silenciar-v1";

    public static string Criar(RadarTokenProtector protector, Guid instalacaoId,
        Guid programacaoId, DateTimeOffset ocorrenciaUtc)
    {
        var expira = ocorrenciaUtc.AddHours(1).ToUnixTimeSeconds();
        var assinatura = Assinar(protector, instalacaoId, programacaoId, ocorrenciaUtc, expira);
        return string.Create(CultureInfo.InvariantCulture,
            $"v1.{instalacaoId:N}.{expira}.{Base64Url(assinatura)}");
    }

    // Retorna a instalacao dona somente com assinatura valida e dentro da
    // validade; qualquer desvio (programacao, ocorrencia, expiracao ou
    // formato) retorna null sem distinguir o motivo para o chamador.
    public static Guid? Validar(RadarTokenProtector protector, string? token,
        Guid programacaoId, DateTimeOffset ocorrenciaUtc, DateTimeOffset agora)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 200) return null;
        var partes = token.Split('.');
        if (partes.Length != 4 || partes[0] != "v1"
            || !Guid.TryParseExact(partes[1], "N", out var instalacaoId)
            || instalacaoId == Guid.Empty
            || !long.TryParse(partes[2], NumberStyles.None, CultureInfo.InvariantCulture, out var expira)
            || expira <= agora.ToUnixTimeSeconds())
            return null;
        byte[] recebida;
        try { recebida = DeBase64Url(partes[3]); }
        catch (FormatException) { return null; }
        var esperada = Assinar(protector, instalacaoId, programacaoId, ocorrenciaUtc, expira);
        return recebida.Length == esperada.Length
            && CryptographicOperations.FixedTimeEquals(recebida, esperada)
            ? instalacaoId
            : null;
    }

    private static byte[] Assinar(RadarTokenProtector protector, Guid instalacaoId,
        Guid programacaoId, DateTimeOffset ocorrenciaUtc, long expiraUnix)
    {
        var valor = string.Create(CultureInfo.InvariantCulture,
            $"v1|{instalacaoId:N}|{programacaoId:N}|{ocorrenciaUtc.ToUnixTimeMilliseconds()}|{expiraUnix}");
        return protector.AssinarDominio(Dominio, valor);
    }

    private static string Base64Url(byte[] bytes)
        => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] DeBase64Url(string valor)
    {
        var texto = valor.Replace('-', '+').Replace('_', '/');
        texto = texto.PadRight(texto.Length + (4 - texto.Length % 4) % 4, '=');
        return Convert.FromBase64String(texto);
    }
}
