namespace NoPonto.Domain.Entities;

// Reporte de problema enviado pelo usuario pelo app.
public sealed class Reporte
{
    public Guid Id { get; set; }
    public string Texto { get; set; } = "";
    public string? Contato { get; set; }
    public string? VersaoApp { get; set; }
    public string? Plataforma { get; set; }
    // Contexto automatico em texto livre: tela, linha, parada em uso.
    public string? Contexto { get; set; }
    public string Estado { get; set; } = "novo";
    public DateTimeOffset CriadoEm { get; set; }
}
