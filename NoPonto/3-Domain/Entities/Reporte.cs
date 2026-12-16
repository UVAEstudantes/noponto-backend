namespace NoPonto.Domain.Entities;

// Reporte enviado pelo usuario pelo app: problema, sugestao ou outro.
public sealed class Reporte
{
    public Guid Id { get; set; }
    public string Tipo { get; set; } = "problema";
    public string Titulo { get; set; } = "";
    // Descricao detalhada do reporte.
    public string Texto { get; set; } = "";
    public string? VersaoApp { get; set; }
    public string? Plataforma { get; set; }
    // Contexto automatico em texto livre: tela, linha, parada em uso.
    public string? Contexto { get; set; }
    public string Estado { get; set; } = "novo";
    public DateTimeOffset CriadoEm { get; set; }
}
