using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace NoPonto.Application.Radar;

/// <summary>Somente sandbox local. Um token não comprova posse do dispositivo.</summary>
public sealed record RadarPushTokenRequest
{
    [Required, MaxLength(200)] public string ExpoPushToken { get; init; } = "";
    [Required, RegularExpression("^android$")] public string Platform { get; init; } = "android";
    public override string ToString() => "RadarPushTokenRequest(redacted)";
}
/// <summary>Metadados sem token ou hash; não confirma posse nem habilita produção.</summary>
public sealed record RadarPushTokenResponse(bool Registered, long Revision,
    string Mode = "controlled_test_only", bool PossessionConfirmed = false);

public sealed class RadarPushOptions
{
    public bool ControlledTestsEnabled { get; set; }
    public bool ExperimentalEnabled { get; set; }
    public bool PublicEnabled { get; set; }
    public bool ExternalTransportEnabled { get; set; }
    public string EncryptionKeyFile { get; set; } = "";
    public string ExpoAccessTokenFile { get; set; } = "";
    public Guid ProjectId { get; set; }
    public Guid[] AllowedInstallationIds { get; set; } = [];
    public int MaxRequestsPerMinute { get; set; } = 60;
    // Receipt so vence 15 min apos o envio; 1024 pendentes sustentam a cota
    // de 60/min sem o teto virar o limite de vazao do push.
    public int MaxPendingReceipts { get; set; } = 1024;
    public int MaxAttempts { get; set; } = 3;
    public int MaxConcurrency { get; set; } = 2;
    public int MinIntervalSeconds { get; set; } = 30;
}

// Internos ao backend; nunca devolver snapshots ou resultados do provedor em endpoints.
public sealed record RadarPushSnapshot(RadarConteudoCandidato Candidate, RadarSessaoResponse Session,
    string RawCandidate, string EncryptedToken, string Fingerprint, long TokenRevision,
    RadarConteudoCandidato? Previous, long PreviousTokenRevision, string RawPrevious = "", bool NativeV1 = false,
    long PredictionVersion = 0)
{
    public override string ToString() => "RadarPushSnapshot(redacted)";
}
public sealed record RadarPushReceipt(string Id, Guid Owner, string Fingerprint, long TokenRevision);
public sealed record ExpoResult(string Status, string? TicketId = null);
public sealed record ExpoReceiptResult(string Id, string Status);

/// <summary>Mensagem Expo compacta. O destinatário é sensível e não deve aparecer em logs.</summary>
public sealed record ExpoRadarMessage(
    [property: JsonPropertyName("to")] string To,
    [property: JsonPropertyName("title"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Title,
    [property: JsonPropertyName("body"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Body,
    [property: JsonPropertyName("ttl")] int Ttl,
    [property: JsonPropertyName("expiration")] long Expiration,
    [property: JsonPropertyName("data")] object Data,
    [property: JsonIgnore] bool NativeV1 = false,
    // Sobrescritas opcionais para outros usos (avisos): null mantem o padrao
    // do Radar, texto vazio omite o campo.
    [property: JsonIgnore] string? Canal = null,
    [property: JsonIgnore] string? Rotulo = null,
    // Categoria de acoes registrada no app (expo-notifications); null omite.
    // O identificador nao pode ter '-' nem ':': com esses caracteres o
    // expo-notifications nao casa a categoria e os botoes nao aparecem.
    [property: JsonPropertyName("categoryId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Categoria = null,
    // Prioridade alta sem ser o Radar nativo (ex.: aviso previo, que precisa
    // acordar o aparelho como a notificacao do Radar ativo).
    [property: JsonIgnore] bool PrioridadeAlta = false)
{
    [JsonPropertyName("priority")] public string Priority => NativeV1 || PrioridadeAlta ? "high" : "normal";
    [JsonPropertyName("channelId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ChannelId => Canal is null
        ? NativeV1 ? null : "radar-espera-updates-v1"
        : Canal.Length == 0 ? null : Canal;
    [JsonPropertyName("tag"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Tag => Rotulo is null
        ? NativeV1 ? null : "noponto-radar-espera"
        : Rotulo.Length == 0 ? null : Rotulo;
    [JsonPropertyName("collapseId"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? CollapseId => Tag;
    public override string ToString() => "ExpoRadarMessage(redacted)";
}

public interface IRadarPushTokens
{
    Task<RadarPushTokenResponse> AssociarAsync(string authorization, RadarPushTokenRequest request, CancellationToken ct);
    Task RemoverAsync(string authorization, CancellationToken ct);
}
public interface IRadarPushStore
{
    Task<RadarPushSnapshot?> CarregarAsync(Guid owner, CancellationToken ct);
    Task<bool> ClaimAsync(RadarPushSnapshot snapshot, string claim, CancellationToken ct);
    Task<bool> AutorizarAsync(RadarPushSnapshot snapshot, string claim, CancellationToken ct);
    Task FinalizarAsync(RadarPushSnapshot snapshot, string claim, ExpoResult result, CancellationToken ct);
    Task<IReadOnlyList<RadarPushReceipt>> ReceiptsAsync(string claim, CancellationToken ct);
    Task ResolverReceiptAsync(RadarPushReceipt receipt, string status, CancellationToken ct);
}
public interface IExpoPushGateway
{
    Task<ExpoResult> EnviarAsync(ExpoRadarMessage message, Func<CancellationToken, Task<bool>> authorize, CancellationToken ct);
    Task<IReadOnlyList<ExpoReceiptResult>> ReceiptsAsync(IReadOnlyList<string> ids, CancellationToken ct);
}
