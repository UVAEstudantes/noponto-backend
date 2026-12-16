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
    // Aparelho e sistema informados pelo app, para reproduzir problemas.
    public string? ModeloAparelho { get; set; }
    public string? VersaoSistema { get; set; }
    // Contexto automatico em texto livre: tela, linha, parada em uso.
    public string? Contexto { get; set; }
    // UUID de instalacao gerado pelo app; permite responder por push.
    public Guid? InstalacaoId { get; set; }
    public string Estado { get; set; } = "novo";
    // Resposta da administracao enviada por push, quando houver.
    public string? Resposta { get; set; }
    public DateTimeOffset? RespondidoEm { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}
