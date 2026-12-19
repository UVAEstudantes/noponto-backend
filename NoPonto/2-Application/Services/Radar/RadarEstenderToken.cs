using System.Globalization;
using System.Security.Cryptography;

namespace NoPonto.Application.Radar;

// Token de escopo minimo do botao Estender do aviso de fim proximo:
// autoriza somente estender aquela sessao daquela instalacao a partir
// daquele fim (a janela do aviso), ate o proprio fim. Viaja nos dados
// do push para o receiver executar com o processo morto, sem expor a
// credencial da instalacao. O fim base assinado e o que torna a acao
// idempotente por janela: repetir o mesmo aviso nao soma de novo.
// Mesmo padrao do RadarPararToken, com dominio HMAC proprio para um
// token de parar nunca estender e vice-versa.
public static class RadarEstenderToken
{
    private const string Dominio = "radar-estender-sessao-v1";

    public static string Criar(RadarTokenProtector protector, Guid instalacaoId,
        Guid sessaoId, DateTimeOffset fimBase)
    {
        var expira = fimBase.ToUnixTimeSeconds();
        var baseMs = fimBase.ToUnixTimeMilliseconds();
        var assinatura = Assinar(protector, instalacaoId, sessaoId, baseMs, expira);
        return string.Create(CultureInfo.InvariantCulture,
            $"v1.{instalacaoId:N}.{expira}.{baseMs}.{Base64Url(assinatura)}");
    }

    // Retorna a instalacao dona e o fim base somente com assinatura
    // valida para esta sessao e dentro da validade; qualquer desvio
    // retorna null sem distinguir o motivo para o chamador.
    public static (Guid InstalacaoId, long BaseFimMs)? Validar(
        RadarTokenProtector protector, string? token, Guid sessaoId,
        DateTimeOffset agora)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 220) return null;
        var partes = token.Split('.');
        if (partes.Length != 5 || partes[0] != "v1"
            || !Guid.TryParseExact(partes[1], "N", out var instalacaoId)
            || instalacaoId == Guid.Empty
            || !long.TryParse(partes[2], NumberStyles.None, CultureInfo.InvariantCulture, out var expira)
            || !long.TryParse(partes[3], NumberStyles.None, CultureInfo.InvariantCulture, out var baseMs)
            || expira <= agora.ToUnixTimeSeconds())
            return null;
        byte[] recebida;
        try { recebida = DeBase64Url(partes[4]); }
        catch (FormatException) { return null; }
        var esperada = Assinar(protector, instalacaoId, sessaoId, baseMs, expira);
        return recebida.Length == esperada.Length
            && CryptographicOperations.FixedTimeEquals(recebida, esperada)
            ? (instalacaoId, baseMs)
            : null;
    }

    private static byte[] Assinar(RadarTokenProtector protector, Guid instalacaoId,
        Guid sessaoId, long baseFimMs, long expiraUnix)
    {
        var valor = string.Create(CultureInfo.InvariantCulture,
            $"v1|{instalacaoId:N}|{sessaoId:N}|{baseFimMs}|{expiraUnix}");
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
