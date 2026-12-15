namespace NoPonto.Domain.Entities;

// Aviso criado pela administracao para exibicao no app.
public sealed class Aviso
{
    public Guid Id { get; set; }
    public string Tipo { get; set; } = "novidade";
    public string Titulo { get; set; } = "";
    public string Mensagem { get; set; } = "";
    public string? Url { get; set; }
    public string Nivel { get; set; } = "informativo";
    public DateTimeOffset? Inicio { get; set; }
    public DateTimeOffset? Fim { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}
