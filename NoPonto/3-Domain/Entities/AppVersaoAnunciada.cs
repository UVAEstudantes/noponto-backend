namespace NoPonto.Domain.Entities;

// Versao do app anunciada aos usuarios, registrada pelo CI de APK
// (POST /admin/app-versao) ou pelo painel. Uma linha por versao: e o
// registro que torna o anuncio idempotente e guarda onde o app baixa
// o APK e como confere a integridade antes de abrir o instalador.
public sealed class AppVersaoAnunciada
{
    public Guid Id { get; set; }
    public string Versao { get; set; } = "";
    // Pagina da release ou endereco de atualizacao exibido ao usuario.
    public string Url { get; set; } = "";
    // Link direto do APK para download dentro do app, quando houver.
    public string? UrlApk { get; set; }
    public long? TamanhoBytes { get; set; }
    // SHA-256 do APK em hexadecimal minusculo (64 caracteres).
    public string? Sha256 { get; set; }
    public DateTimeOffset CriadoEmUtc { get; set; }
    public DateTimeOffset AtualizadoEmUtc { get; set; }
    // Carimbo do push de anuncio. Nulo = ainda nao disparado (ou a
    // ultima tentativa nao saiu); preenchido = nao disparar de novo.
    public DateTimeOffset? PushEnviadoEmUtc { get; set; }
}
