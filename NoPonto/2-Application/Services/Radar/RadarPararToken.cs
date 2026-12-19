using System.Globalization;
using System.Security.Cryptography;

namespace NoPonto.Application.Radar;

// Token de escopo minimo do botao Parar radar da notificacao: autoriza
// somente encerrar aquela sessao daquela instalacao, ate o fim da
// propria sessao. Viaja nos dados do push nativo para o receiver
// executar com o processo morto, sem expor a credencial da instalacao
// ao storage nativo nem ao payload: vazado, nao le nem altera nada alem
// de encerrar a sessao que ja vai expirar, e encerrar e idempotente.
// Mesmo padrao do RadarAvisoPrevioToken, com dominio HMAC proprio para
// um token de silenciar/antecipar nunca parar sessao e vice-versa.
public static class RadarPararToken
{
    private const string Dominio = "radar-parar-sessao-v1";

    public static string Criar(RadarTokenProtector protector, Guid instalacaoId,
        Guid sessaoId, DateTimeOffset expiraEm)
    {
        var expira = expiraEm.ToUnixTimeSeconds();
        var assinatura = Assinar(protector, instalacaoId, sessaoId, expira);
        return string.Create(CultureInfo.InvariantCulture,
            $"v1.{instalacaoId:N}.{expira}.{Base64Url(assinatura)}");
    }

    // Retorna a instalacao dona somente com assinatura valida para esta
    // sessao e dentro da validade; qualquer desvio retorna null sem
    // distinguir o motivo para o chamador.
    public static Guid? Validar(RadarTokenProtector protector, string? token,
        Guid sessaoId, DateTimeOffset agora)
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
        var esperada = Assinar(protector, instalacaoId, sessaoId, expira);
        return recebida.Length == esperada.Length
            && CryptographicOperations.FixedTimeEquals(recebida, esperada)
            ? instalacaoId
            : null;
    }

    private static byte[] Assinar(RadarTokenProtector protector, Guid instalacaoId,
        Guid sessaoId, long expiraUnix)
    {
        var valor = string.Create(CultureInfo.InvariantCulture,
            $"v1|{instalacaoId:N}|{sessaoId:N}|{expiraUnix}");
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
