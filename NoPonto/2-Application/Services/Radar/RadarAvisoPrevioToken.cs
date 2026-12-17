using System.Globalization;
using System.Security.Cryptography;

namespace NoPonto.Application.Radar;

// Tokens de uso unico de escopo minimo para os botoes do aviso previo:
// cada acao (silenciar, antecipar) tem token proprio, com dominio HMAC
// separado, autorizando somente aquela acao naquela ocorrencia daquela
// programacao da instalacao dona, ate uma hora depois do inicio (janela
// da sessao). Viajam nos dados do push para o receiver nativo executar
// com o processo morto, sem expor a credencial da instalacao ao storage
// nativo nem ao payload: vazado, um token nao le nem altera nada alem da
// propria acao nessa ocorrencia, e as duas acoes sao idempotentes.
// Assinatura HMAC com subchave derivada da chave do RadarTokenProtector
// (mesmo arquivo protegido do push em producao), com separacao de
// dominio para nao reusar a chave de criptografia dos tokens. O dominio
// do silenciar e o original: token emitido antes do Antecipar continua
// silenciando, e app antigo ignora o campo novo do payload.
public static class RadarAvisoPrevioToken
{
    public const string AcaoSilenciar = "silenciar";
    public const string AcaoAntecipar = "antecipar";

    private static string Dominio(string acao) => acao switch
    {
        AcaoSilenciar => "radar-aviso-previo-silenciar-v1",
        AcaoAntecipar => "radar-aviso-previo-antecipar-v1",
        _ => throw new ArgumentOutOfRangeException(nameof(acao), acao, "Acao desconhecida."),
    };

    public static string Criar(RadarTokenProtector protector, Guid instalacaoId,
        Guid programacaoId, DateTimeOffset ocorrenciaUtc, string acao = AcaoSilenciar)
    {
        var expira = ocorrenciaUtc.AddHours(1).ToUnixTimeSeconds();
        var assinatura = Assinar(protector, acao, instalacaoId, programacaoId, ocorrenciaUtc, expira);
        return string.Create(CultureInfo.InvariantCulture,
            $"v1.{instalacaoId:N}.{expira}.{Base64Url(assinatura)}");
    }

    // Retorna a instalacao dona somente com assinatura valida e dentro da
    // validade; qualquer desvio (programacao, ocorrencia, expiracao ou
    // formato) retorna null sem distinguir o motivo para o chamador.
    public static Guid? Validar(RadarTokenProtector protector, string? token,
        Guid programacaoId, DateTimeOffset ocorrenciaUtc, DateTimeOffset agora,
        string acao = AcaoSilenciar)
    {
        try { _ = Dominio(acao); }
        catch (ArgumentOutOfRangeException) { return null; }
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
        var esperada = Assinar(protector, acao, instalacaoId, programacaoId, ocorrenciaUtc, expira);
        return recebida.Length == esperada.Length
            && CryptographicOperations.FixedTimeEquals(recebida, esperada)
            ? instalacaoId
            : null;
    }

    private static byte[] Assinar(RadarTokenProtector protector, string acao, Guid instalacaoId,
        Guid programacaoId, DateTimeOffset ocorrenciaUtc, long expiraUnix)
    {
        var valor = string.Create(CultureInfo.InvariantCulture,
            $"v1|{instalacaoId:N}|{programacaoId:N}|{ocorrenciaUtc.ToUnixTimeMilliseconds()}|{expiraUnix}");
        return protector.AssinarDominio(Dominio(acao), valor);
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
