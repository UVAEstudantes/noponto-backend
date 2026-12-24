namespace NoPonto.Domain.Entities;

// Mensagem da conversa de um reporte: complemento do usuario ou resposta
// da equipe. Substitui a resposta unica sobrescrita; o campo Resposta do
// reporte continua guardando a ultima resposta da equipe.
public sealed class ReporteMensagem
{
    public Guid Id { get; set; }
    public Guid ReporteId { get; set; }
    // "usuario" ou "equipe".
    public string Autor { get; set; } = "usuario";
    public string Texto { get; set; } = "";
    // Chave gerada pelo app por complemento guardado na fila: retry com a
    // mesma chave nao duplica a mensagem. Nula nas respostas da equipe.
    public Guid? ChaveIdempotencia { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}

// "Tambem aconteceu comigo": um registro por instalacao e reporte, sem
// expor quem marcou. So a contagem aparece.
public sealed class ReporteTambemAconteceu
{
    public Guid ReporteId { get; set; }
    public Guid InstalacaoId { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}

// Historico de triagem do reporte: mudanca de estado, resposta, triagem
// e complemento, sem repetir o texto das mensagens.
public sealed class ReporteHistorico
{
    public Guid Id { get; set; }
    public Guid ReporteId { get; set; }
    // criacao, estado, resposta, triagem ou complemento.
    public string TipoEvento { get; set; } = "estado";
    // Resumo curto do evento, ex.: "novo -> lido" ou "prioridade=alta".
    public string? Detalhe { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}
