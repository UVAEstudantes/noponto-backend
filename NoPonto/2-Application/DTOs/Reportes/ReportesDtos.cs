using System.Text.Json;

namespace NoPonto.Application.DTOs.Reportes;

// Contexto estruturado da origem do reporte: o que estava na tela quando
// o usuario reportou. So e persistido com o diagnostico ligado no app.
public sealed record ContextoEstruturadoDto(
    string? Origem = null,
    string? Modal = null,
    string? LinhaCodigo = null,
    string? LinhaNome = null,
    string? ParadaId = null,
    string? ParadaNome = null,
    string? Sentido = null);

// Item do log detalhado do aparelho: hora, categoria fechada e mensagem
// curta. Nunca texto digitado, busca, localizacao ou token.
public sealed record DiagnosticoLogDto(
    DateTimeOffset? Em = null,
    string? Categoria = null,
    string? Mensagem = null);

// Pacote de diagnostico versao 2: identidade da build/OTA, aparelho,
// saude das fontes e log. O servidor monta o jsonb a partir destes
// campos validados, nunca guarda o JSON cru do cliente.
public sealed record DiagnosticoDto(
    int? Versao = null,
    string? RuntimeVersion = null,
    string? CanalOta = null,
    string? UpdateIdOta = null,
    string? BuildNativo = null,
    string? Fabricante = null,
    int? ApiAndroid = null,
    string? PermissaoLocalizacao = null,
    JsonElement? Fontes = null,
    IReadOnlyList<DiagnosticoLogDto>? Log = null);

// Envio de reporte pelo app; contexto e automatico (tela/linha/parada).
// Tipo ausente assume "problema". Titulo vazio e gerado da categoria e do
// contexto. Sem campo de contato: dado sensivel que o projeto decidiu
// nao coletar. Campos novos sao opcionais: app antigo envia o mesmo
// payload de antes.
public sealed record CriarReporteRequest(
    string? Tipo,
    string? Titulo,
    string? Texto,
    string? VersaoApp,
    string? Plataforma,
    string? Contexto,
    // UUID de instalacao gerado pelo app, para resposta por push.
    string? InstalacaoId = null,
    string? ModeloAparelho = null,
    string? VersaoSistema = null,
    int? BateriaPercentual = null,
    bool? BateriaCarregando = null,
    bool? ModoEconomiaBateria = null,
    string? TipoRede = null,
    string? UltimaFuncionalidade = null,
    string? FluxoLogs = null,
    string? PermissaoNotificacao = null,
    string? Tema = null,
    double? EscalaFonte = null,
    string? TamanhoTela = null,
    // UUID gerado pelo app uma vez por reporte guardado na fila e repetido
    // igual em cada nova tentativa: retry nao duplica reporte nem disparo
    // no Discord. Ausente (app antigo) cai no dedupe por conteudo.
    string? ChaveIdempotencia = null,
    // Formulario guiado: categoria e respostas curtas em valores fechados.
    string? Categoria = null,
    string? Quando = null,
    string? Frequencia = null,
    string? Impacto = null,
    int? Nota = null,
    // Hora em que aconteceu no aparelho (ISO 8601), congelada ao enfileirar.
    DateTimeOffset? OcorridoEm = null,
    // Interruptor do usuario: falso nao persiste contexto estruturado,
    // diagnostico nem log detalhado. Ausente assume ligado (app antigo).
    bool? IncluirDiagnostico = null,
    ContextoEstruturadoDto? ContextoEstruturado = null,
    DiagnosticoDto? Diagnostico = null);

// Confirmacao de recebimento devolvida ao app. Duplicado=true quando a
// tentativa repetiu um reporte ja recebido (mesma chave de idempotencia
// ou mesmo conteudo da mesma instalacao na janela de dedupe): e sucesso,
// o app remove o item da fila; nao houve novo disparo de notificacao.
public sealed record ReporteCriadoDto(string Id, bool Duplicado = false);

// Mensagem da conversa do reporte, para o usuario e para a administracao.
public sealed record MensagemReporteDto(
    string Autor, string Texto, DateTimeOffset CriadoEm);

// Reporte da propria instalacao, como o app lista em "meus reportes".
// Resposta/RespostaEm guardam a ultima resposta da equipe por
// compatibilidade; a conversa completa vem em Mensagens.
public sealed record MeuReporteDto(
    string Id,
    string Tipo,
    string? Categoria,
    string Titulo,
    string Texto,
    string Estado,
    DateTimeOffset CriadoEm,
    DateTimeOffset? OcorridoEm,
    string? Resposta,
    DateTimeOffset? RespostaEm,
    DateTimeOffset? RespondidoEm,
    IReadOnlyList<MensagemReporteDto> Mensagens,
    int TambemAconteceu);

// Complemento do dono do reporte. ChaveIdempotencia repetida em retry da
// fila nao duplica a mensagem.
public sealed record ComplementoReporteRequest(
    string? InstalacaoId,
    string? Texto,
    string? ChaveIdempotencia = null);

public sealed record ComplementoReporteDto(
    string Id,
    string ReporteId,
    string Estado,
    bool Duplicado,
    MensagemReporteDto Mensagem);

// "Tambem aconteceu comigo" de qualquer instalacao, uma vez por reporte.
public sealed record TambemAconteceuRequest(string? InstalacaoId);

public sealed record TambemAconteceuDto(
    string ReporteId, int TambemAconteceu, bool Registrado);

// Reporte como a administracao o ve na listagem. Diagnostico completo so
// no detalhe, para a lista nao carregar o pacote inteiro.
public sealed record ReporteAdminDto(
    string Id,
    string Tipo,
    string Titulo,
    string Texto,
    string? VersaoApp,
    string? Plataforma,
    string? Contexto,
    string? ModeloAparelho,
    string? VersaoSistema,
    int? BateriaPercentual,
    bool? BateriaCarregando,
    bool? ModoEconomiaBateria,
    string? TipoRede,
    string? UltimaFuncionalidade,
    string? FluxoLogs,
    string? PermissaoNotificacao,
    string? Tema,
    double? EscalaFonte,
    string? TamanhoTela,
    string? InstalacaoId,
    string Estado,
    string? Resposta,
    DateTimeOffset? RespondidoEm,
    DateTimeOffset CriadoEm,
    string? Categoria = null,
    string? Quando = null,
    string? Frequencia = null,
    string? Impacto = null,
    int? Nota = null,
    DateTimeOffset? OcorridoEm = null,
    JsonElement? ContextoEstruturado = null,
    string? ModalContexto = null,
    string? LinhaCodigoContexto = null,
    JsonElement? Diagnostico = null,
    string Prioridade = "media",
    IReadOnlyList<string>? Tags = null,
    string? NotaInterna = null,
    int TambemAconteceu = 0);

// Evento do historico de triagem, sem o texto das mensagens.
public sealed record HistoricoReporteDto(
    string TipoEvento, string? Detalhe, DateTimeOffset CriadoEm);

// Reporte parecido ja aberto, para a administracao julgar duplicidade.
public sealed record DuplicadoSugeridoDto(
    string Id,
    string Titulo,
    string Tipo,
    string? Categoria,
    string Estado,
    DateTimeOffset CriadoEm,
    string? VersaoApp,
    string? LinhaCodigoContexto,
    int TambemAconteceu);

// Detalhe administrativo: os mesmos campos da listagem (com o
// diagnostico completo) mais conversa, historico e duplicados sugeridos.
public sealed record ReporteAdminDetalheDto(
    string Id,
    string Tipo,
    string Titulo,
    string Texto,
    string? VersaoApp,
    string? Plataforma,
    string? Contexto,
    string? ModeloAparelho,
    string? VersaoSistema,
    int? BateriaPercentual,
    bool? BateriaCarregando,
    bool? ModoEconomiaBateria,
    string? TipoRede,
    string? UltimaFuncionalidade,
    string? FluxoLogs,
    string? PermissaoNotificacao,
    string? Tema,
    double? EscalaFonte,
    string? TamanhoTela,
    string? InstalacaoId,
    string Estado,
    string? Resposta,
    DateTimeOffset? RespondidoEm,
    DateTimeOffset CriadoEm,
    string? Categoria,
    string? Quando,
    string? Frequencia,
    string? Impacto,
    int? Nota,
    DateTimeOffset? OcorridoEm,
    JsonElement? ContextoEstruturado,
    string? ModalContexto,
    string? LinhaCodigoContexto,
    JsonElement? Diagnostico,
    string Prioridade,
    IReadOnlyList<string>? Tags,
    string? NotaInterna,
    int TambemAconteceu,
    IReadOnlyList<MensagemReporteDto> Mensagens,
    IReadOnlyList<HistoricoReporteDto> Historico,
    IReadOnlyList<DuplicadoSugeridoDto> DuplicadosSugeridos);

// Mudanca de estado pela administracao: novo, lido ou resolvido.
public sealed record AtualizarEstadoReporteRequest(string? Estado);

// Resposta da administracao, enviada por push a instalacao do reporte e
// guardada na conversa para o usuario reler no app.
public sealed record ResponderReporteRequest(string? Mensagem);

// Triagem da administracao. Campo nulo mantem o valor atual; tags vazia
// limpa as tags e notaInterna vazia limpa a nota.
public sealed record TriagemReporteRequest(
    string? Prioridade = null,
    IReadOnlyList<string>? Tags = null,
    string? NotaInterna = null);
