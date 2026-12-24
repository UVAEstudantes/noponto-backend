namespace NoPonto.Domain.Entities;

// Reporte enviado pelo usuario pelo app: problema, sugestao, pergunta,
// linha faltando ou outro. Os campos guiados (categoria, quando,
// frequencia, impacto, nota) e o pacote de diagnostico sao opcionais:
// app antigo continua enviando so tipo, titulo e texto.
public sealed class Reporte
{
    public Guid Id { get; set; }
    public string Tipo { get; set; } = "problema";
    // Categoria guiada do formulario (horario_eta, mapa, melhoria...).
    public string? Categoria { get; set; }
    public string Titulo { get; set; } = "";
    // Descricao detalhada do reporte.
    public string Texto { get; set; } = "";
    // Respostas curtas do formulario guiado, em valores fechados.
    public string? Quando { get; set; }
    public string? Frequencia { get; set; }
    public string? Impacto { get; set; }
    // Nota de 1 a 5, quando o reporte e avaliacao geral.
    public int? Nota { get; set; }
    // Quando o problema aconteceu no aparelho; CriadoEm e quando o
    // servidor recebeu (reporte offline pode chegar horas depois).
    public DateTimeOffset? OcorridoEm { get; set; }
    public string? VersaoApp { get; set; }
    public string? Plataforma { get; set; }
    // Aparelho e sistema informados pelo app, para reproduzir problemas.
    public string? ModeloAparelho { get; set; }
    public string? VersaoSistema { get; set; }
    // Diagnostico opcional informado pelo app, em colunas separadas.
    public int? BateriaPercentual { get; set; }
    public bool? BateriaCarregando { get; set; }
    public bool? ModoEconomiaBateria { get; set; }
    public string? TipoRede { get; set; }
    public string? UltimaFuncionalidade { get; set; }
    public string? FluxoLogs { get; set; }
    public string? PermissaoNotificacao { get; set; }
    public string? Tema { get; set; }
    public double? EscalaFonte { get; set; }
    public string? TamanhoTela { get; set; }
    // Contexto automatico em texto livre: tela, linha, parada em uso.
    public string? Contexto { get; set; }
    // Contexto estruturado da origem (modal, linha, parada, sentido) em
    // jsonb, montado e validado no servidor. So vai com o diagnostico
    // ligado no app; desligado, fica nulo.
    public string? ContextoEstruturado { get; set; }
    // Modal e linha do contexto em coluna, para filtro, duplicados e
    // estatistica sem abrir o jsonb.
    public string? ModalContexto { get; set; }
    public string? LinhaCodigoContexto { get; set; }
    // Pacote de diagnostico versionado (versao 2) em jsonb: identidade da
    // build/OTA, aparelho, fontes e log detalhado com teto. Campo novo de
    // diagnostico entra aqui, sem migration nova.
    public string? Diagnostico { get; set; }
    // UUID de instalacao gerado pelo app; permite responder por push e
    // listar os reportes da propria instalacao.
    public Guid? InstalacaoId { get; set; }
    public string Estado { get; set; } = "novo";
    // Triagem da administracao: prioridade, tags e nota interna. Nao vai
    // para o usuario.
    public string Prioridade { get; set; } = "media";
    // Tags da triagem em jsonb (lista de textos curtos).
    public string? Tags { get; set; }
    public string? NotaInterna { get; set; }
    // Ultima resposta da administracao, mantida para compatibilidade; a
    // conversa completa fica em ReporteMensagem.
    public string? Resposta { get; set; }
    public DateTimeOffset? RespondidoEm { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}
