using NoPonto.Application.Radar;

namespace NoPonto.Application.Avisos;

// Enrollment proprio de avisos: o app registra o token de push sem depender
// do Radar. O token e guardado protegido, chaveado pelo fingerprint.
public sealed class AvisosDispositivoService(
    IAvisosPushTokenStore tokens, RadarTokenProtector protector)
{
    public async Task<bool> RegistrarAsync(
        string? token, string? plataforma, string? versaoApp, CancellationToken ct,
        string? instalacaoId = null)
    {
        if (!RadarPushTokens.TokenValido(token))
            return false;
        var fingerprint = RadarTokenProtector.Fingerprint(token!);
        await tokens.RegistrarProprioAsync(
            protector.Protect(token!),
            fingerprint,
            Limitar(plataforma, 20),
            Limitar(versaoApp, 40),
            ct);
        // Vinculo opcional: permite push direcionado a esta instalacao.
        if (Guid.TryParse(instalacaoId?.Trim(), out var instalacao))
            await tokens.VincularInstalacaoAsync(instalacao, fingerprint, ct);
        return true;
    }

    public async Task<bool> RemoverAsync(string? token, CancellationToken ct)
    {
        if (!RadarPushTokens.TokenValido(token))
            return false;
        await tokens.RemoverProprioAsync(RadarTokenProtector.Fingerprint(token!), ct);
        return true;
    }

    private static string Limitar(string? valor, int maximo) =>
        string.IsNullOrWhiteSpace(valor) ? string.Empty
        : valor.Trim()[..Math.Min(valor.Trim().Length, maximo)];
}
