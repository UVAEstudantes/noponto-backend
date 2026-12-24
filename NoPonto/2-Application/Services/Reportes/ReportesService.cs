using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NoPonto.Application.DTOs.Reportes;
using NoPonto.Application.Avisos;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Reportes;

// Ponto de extensao para avisar os desenvolvedores de reporte novo.
// Hoje a implementacao registrada so escreve log estruturado; trocar por
// e-mail/push/issue nao muda o fluxo de criacao.
public interface INotificadorReportes
{
    Task NotificarNovoAsync(Reporte reporte, CancellationToken ct = default);
}

public sealed class NotificadorReportesLog(ILogger<NotificadorReportesLog> logger)
    : INotificadorReportes
{
    public Task NotificarNovoAsync(Reporte reporte, CancellationToken ct = default)
    {
        // Sem titulo, texto nem contexto livre no log: so identificacao e
        // classificacao. O conteudo fica no banco e no painel.
        logger.LogWarning(
            "Reporte novo {ReporteId} tipo={Tipo} categoria={Categoria} estado={Estado} versaoApp={VersaoApp} plataforma={Plataforma} modal={Modal} linha={Linha}",
            reporte.Id, reporte.Tipo, reporte.Categoria, reporte.Estado,
            reporte.VersaoApp, reporte.Plataforma, reporte.ModalContexto,
            reporte.LinhaCodigoContexto);
        return Task.CompletedTask;
    }
}

// Resultado da criacao: sucesso (novo ou duplicado de retry), erros de
// validacao, ou limite temporario com espera sugerida. Limite e sempre
// temporario para a fila do app: ela agenda nova tentativa em vez de
// descartar o reporte ou retentar sem parar.
public sealed record ResultadoCriacaoReporte(
    ReporteCriadoDto? Criado,
    IReadOnlyList<string> Erros,
    int? RetryAfterSegundos = null,
    string? CodigoLimite = null);

// Filtros da listagem administrativa. Busca procura em titulo e texto;
// contexto procura no resumo, no modal e na linha do contexto.
public sealed record FiltroReportesAdmin(
    string? Estado = null,
    string? Tipo = null,
    string? Busca = null,
    string? Categoria = null,
    string? Versao = null,
    string? Contexto = null,
    string? Prioridade = null);

// Reportes do usuario: escrita publica validada, leitura/gestao administrativa.
public sealed partial class ReportesService(
    TransporteDbContext? db = null,
    TimeProvider? clock = null,
    INotificadorReportes? notificador = null,
    ILogger<ReportesService>? logger = null,
    IAvisosPushDispatcher? push = null,
    IReportesIdempotencia? idempotencia = null,
    IOptions<ReportesOptions>? options = null)
{
    private ReportesOptions Limites => options?.Value ?? new ReportesOptions();
    public static readonly string[] EstadosValidos = ["novo", "lido", "resolvido"];
    public static readonly string[] TiposValidos =
        ["problema", "sugestao", "pergunta", "linha_faltando", "outro"];
    public static readonly string[] TiposRedeValidos = ["wifi", "dados", "sem_conexao", "outro"];
    public static readonly string[] TemasValidos = ["claro", "escuro"];

    private TimeProvider Clock => clock ?? TimeProvider.System;

    public static IReadOnlyList<string> Validar(CriarReporteRequest pedido)
    {
        var erros = new List<string>();
        if (!string.IsNullOrWhiteSpace(pedido.Tipo) && !TipoValido(pedido.Tipo))
            erros.Add($"Tipo deve ser um de: {string.Join(", ", TiposValidos)}.");
        // Titulo vazio e aceito: o servidor gera da categoria/contexto.
        if (pedido.Titulo?.Trim().Length > 120)
            erros.Add("Titulo deve ter no maximo 120 caracteres.");
        if (string.IsNullOrWhiteSpace(pedido.Texto))
            erros.Add("Texto e obrigatorio.");
        else if (pedido.Texto.Trim().Length > 1000)
            erros.Add("Texto deve ter no maximo 1000 caracteres.");
        if (!string.IsNullOrWhiteSpace(pedido.Categoria)
            && !ReportesFormulario.CategoriaValida(pedido.Categoria))
            erros.Add("Categoria invalida.");
        if (!string.IsNullOrWhiteSpace(pedido.Quando)
            && !ReportesFormulario.QuandoValido(pedido.Quando))
            erros.Add($"Quando deve ser um de: {string.Join(", ", ReportesFormulario.QuandoValidos)}.");
        if (!string.IsNullOrWhiteSpace(pedido.Frequencia)
            && !ReportesFormulario.FrequenciaValida(pedido.Frequencia))
            erros.Add($"Frequencia deve ser uma de: {string.Join(", ", ReportesFormulario.FrequenciasValidas)}.");
        if (!string.IsNullOrWhiteSpace(pedido.Impacto)
            && !ReportesFormulario.ImpactoValido(pedido.Impacto))
            erros.Add($"Impacto deve ser um de: {string.Join(", ", ReportesFormulario.ImpactosValidos)}.");
        if (pedido.Nota is < 1 or > 5)
            erros.Add("Nota deve estar entre 1 e 5.");
        if (pedido.OcorridoEm is { } ocorrido
            && (ocorrido > DateTimeOffset.UtcNow.AddDays(1)
                || ocorrido < DateTimeOffset.UtcNow.AddYears(-2)))
            erros.Add("OcorridoEm fora do periodo aceito.");
        if (pedido.Contexto?.Trim().Length > 500)
            erros.Add("Contexto deve ter no maximo 500 caracteres.");
        ValidarContextoEstruturado(pedido.ContextoEstruturado, erros);
        ValidarDiagnostico(pedido.Diagnostico, erros);
        if (pedido.VersaoApp?.Trim().Length > 40)
            erros.Add("VersaoApp deve ter no maximo 40 caracteres.");
        if (pedido.Plataforma?.Trim().Length > 40)
            erros.Add("Plataforma deve ter no maximo 40 caracteres.");
        if (pedido.ModeloAparelho?.Trim().Length > 80)
            erros.Add("ModeloAparelho deve ter no maximo 80 caracteres.");
        if (pedido.VersaoSistema?.Trim().Length > 40)
            erros.Add("VersaoSistema deve ter no maximo 40 caracteres.");
        if (pedido.BateriaPercentual is < 0 or > 100)
            erros.Add("BateriaPercentual deve estar entre 0 e 100.");
        if (!string.IsNullOrWhiteSpace(pedido.TipoRede)
            && !TiposRedeValidos.Contains(pedido.TipoRede.Trim().ToLowerInvariant()))
            erros.Add($"TipoRede deve ser um de: {string.Join(", ", TiposRedeValidos)}.");
        if (pedido.UltimaFuncionalidade?.Trim().Length > 120)
            erros.Add("UltimaFuncionalidade deve ter no maximo 120 caracteres.");
        if (pedido.FluxoLogs?.Trim().Length > 4000)
            erros.Add("FluxoLogs deve ter no maximo 4000 caracteres.");
        if (pedido.PermissaoNotificacao?.Trim().Length > 30)
            erros.Add("PermissaoNotificacao deve ter no maximo 30 caracteres.");
        if (!string.IsNullOrWhiteSpace(pedido.Tema)
            && !TemasValidos.Contains(pedido.Tema.Trim().ToLowerInvariant()))
            erros.Add($"Tema deve ser um de: {string.Join(", ", TemasValidos)}.");
        if (pedido.EscalaFonte is { } escala
            && (!double.IsFinite(escala) || escala < 0.5 || escala > 3))
            erros.Add("EscalaFonte deve estar entre 0.5 e 3.");
        if (pedido.TamanhoTela?.Trim().Length > 30)
            erros.Add("TamanhoTela deve ter no maximo 30 caracteres.");
        if (!string.IsNullOrWhiteSpace(pedido.InstalacaoId)
            && !Guid.TryParse(pedido.InstalacaoId.Trim(), out _))
            erros.Add("InstalacaoId deve ser um UUID valido.");
        if (!string.IsNullOrWhiteSpace(pedido.ChaveIdempotencia)
            && (!Guid.TryParse(pedido.ChaveIdempotencia.Trim(), out var chave)
                || chave == Guid.Empty))
            erros.Add("ChaveIdempotencia deve ser um UUID valido.");
        return erros;
    }

    private static void ValidarContextoEstruturado(
        ContextoEstruturadoDto? contexto, List<string> erros)
    {
        if (contexto is null)
            return;
        if (contexto.Origem?.Trim().Length > 60)
            erros.Add("ContextoEstruturado.Origem deve ter no maximo 60 caracteres.");
        if (!string.IsNullOrWhiteSpace(contexto.Modal)
            && !ReportesFormulario.ModalValido(contexto.Modal))
            erros.Add($"ContextoEstruturado.Modal deve ser um de: {string.Join(", ", ReportesFormulario.ModaisValidos)}.");
        if (contexto.LinhaCodigo?.Trim().Length > 20)
            erros.Add("ContextoEstruturado.LinhaCodigo deve ter no maximo 20 caracteres.");
        if (contexto.LinhaNome?.Trim().Length > 120)
            erros.Add("ContextoEstruturado.LinhaNome deve ter no maximo 120 caracteres.");
        if (contexto.ParadaId?.Trim().Length > 60)
            erros.Add("ContextoEstruturado.ParadaId deve ter no maximo 60 caracteres.");
        if (contexto.ParadaNome?.Trim().Length > 160)
            erros.Add("ContextoEstruturado.ParadaNome deve ter no maximo 160 caracteres.");
        if (contexto.Sentido?.Trim().Length > 40)
            erros.Add("ContextoEstruturado.Sentido deve ter no maximo 40 caracteres.");
    }

    private static void ValidarDiagnostico(DiagnosticoDto? diagnostico, List<string> erros)
    {
        if (diagnostico is null)
            return;
        if (diagnostico.Versao is not (null or 1 or 2))
            erros.Add("Diagnostico.Versao deve ser 2.");
        if (diagnostico.RuntimeVersion?.Trim().Length > 40)
            erros.Add("Diagnostico.RuntimeVersion deve ter no maximo 40 caracteres.");
        if (diagnostico.CanalOta?.Trim().Length > 40)
            erros.Add("Diagnostico.CanalOta deve ter no maximo 40 caracteres.");
        if (diagnostico.UpdateIdOta?.Trim().Length > 80)
            erros.Add("Diagnostico.UpdateIdOta deve ter no maximo 80 caracteres.");
        if (diagnostico.BuildNativo?.Trim().Length > 40)
            erros.Add("Diagnostico.BuildNativo deve ter no maximo 40 caracteres.");
        if (diagnostico.Fabricante?.Trim().Length > 60)
            erros.Add("Diagnostico.Fabricante deve ter no maximo 60 caracteres.");
        if (diagnostico.ApiAndroid is < 1 or > 100)
            erros.Add("Diagnostico.ApiAndroid invalido.");
        if (diagnostico.PermissaoLocalizacao?.Trim().Length > 30)
            erros.Add("Diagnostico.PermissaoLocalizacao deve ter no maximo 30 caracteres.");
        if (diagnostico.Log is { Count: > ReportesFormulario.MaxItensLog })
            erros.Add($"Diagnostico.Log deve ter no maximo {ReportesFormulario.MaxItensLog} itens.");
        // Teto do pacote inteiro ja montado e sanitizado, em bytes.
        var json = ReportesFormulario.MontarDiagnosticoJson(diagnostico);
        if (ReportesFormulario.TamanhoBytes(json) > ReportesFormulario.MaxDiagnosticoBytes)
            erros.Add("Diagnostico acima do tamanho maximo de 32 KB.");
    }

    public static bool EstadoValido(string? estado) =>
        estado is not null && EstadosValidos.Contains(estado.Trim().ToLowerInvariant());

    public static bool TipoValido(string? tipo) =>
        tipo is not null && TiposValidos.Contains(tipo.Trim().ToLowerInvariant());

    // Tipo ausente ou vazio assume o padrao "problema".
    public static string NormalizarTipo(string? tipo) =>
        string.IsNullOrWhiteSpace(tipo) ? "problema" : tipo.Trim().ToLowerInvariant();

    // Ordem importa: dedupe antes do limite, para o retry da fila do app
    // (resposta perdida, rede caindo) nao contar como abuso nem disparar
    // Discord de novo; limite antes da reserva, para nao segurar a chave
    // de um reporte que ainda vai esperar a janela abrir.
    public async Task<ResultadoCriacaoReporte> CriarAsync(
        CriarReporteRequest pedido, CancellationToken ct = default)
    {
        var erros = Validar(pedido);
        if (erros.Count > 0)
            return new(null, erros);

        var agora = Clock.GetUtcNow();
        var instalacaoId = Guid.TryParse(pedido.InstalacaoId?.Trim(), out var instalacao)
            ? instalacao : (Guid?)null;
        var chaveHash = Guid.TryParse(pedido.ChaveIdempotencia?.Trim(), out var chave)
            && chave != Guid.Empty
            ? ReportesIdempotenciaRedis.Hash(instalacaoId, chave)
            : null;

        if (chaveHash is not null && idempotencia is not null
            && await idempotencia.BuscarAsync(chaveHash, ct) is { } existente)
            return new(new ReporteCriadoDto(existente.ToString(), Duplicado: true), []);

        if (db is null)
            return new(null, ["Banco indisponivel."]);

        var tipo = NormalizarTipo(pedido.Tipo);
        var categoria = ReportesFormulario.Normalizar(pedido.Categoria);
        var titulo = TituloDoPedido(pedido, tipo, categoria);
        var texto = pedido.Texto!.Trim();
        var contexto = ContextoDoPedido(pedido);

        // App antigo sem chave: mesmo conteudo da mesma instalacao na
        // janela e retry, nao reporte novo. Sem instalacao nao dedupa por
        // conteudo: usuarios diferentes reportam o mesmo problema.
        if (instalacaoId is { } dono)
        {
            var desde = agora.AddMinutes(-Limites.JanelaDedupeMinutos());
            var duplicado = await db.Reportes.AsNoTracking()
                .Where(r => r.InstalacaoId == dono && r.CriadoEm >= desde
                    && r.Tipo == tipo && r.Titulo == titulo && r.Texto == texto
                    && r.Contexto == contexto)
                .OrderByDescending(r => r.CriadoEm)
                .Select(r => (Guid?)r.Id)
                .FirstOrDefaultAsync(ct);
            if (duplicado is { } idDuplicado)
            {
                if (chaveHash is not null && idempotencia is not null)
                    await idempotencia.ConfirmarAsync(chaveHash, idDuplicado, ct);
                return new(new ReporteCriadoDto(idDuplicado.ToString(), Duplicado: true), []);
            }

            // Limite por instalacao no banco: sobrevive a restart e nao
            // depende de IP. Instalacao e forjavel e rotacionavel, por
            // isso convive com o limite por IP da rota e o teto global
            // de notificacao abaixo.
            var recentes = await db.Reportes.AsNoTracking()
                .Where(r => r.InstalacaoId == dono && r.CriadoEm >= agora.AddHours(-24))
                .OrderByDescending(r => r.CriadoEm)
                .Take(Math.Max(Limites.LimiteDia(), Limites.LimiteHora()))
                .Select(r => r.CriadoEm)
                .ToListAsync(ct);
            if (AvaliarLimiteInstalacao(recentes, agora, Limites) is { } espera)
                return new(null,
                    ["Muitos reportes enviados. Tente novamente mais tarde."],
                    RetryAfterSegundos: espera, CodigoLimite: "limite_reportes");
        }

        if (chaveHash is not null && idempotencia is not null
            && !await idempotencia.ReservarAsync(chaveHash, ct))
        {
            // Outra tentativa do mesmo reporte em andamento (ou concluiu
            // entre a busca e a reserva): espera curta, sem duplicar.
            if (await idempotencia.BuscarAsync(chaveHash, ct) is { } concluido)
                return new(new ReporteCriadoDto(concluido.ToString(), Duplicado: true), []);
            return new(null,
                ["Reporte ja esta sendo enviado. Tente novamente em instantes."],
                RetryAfterSegundos: 5, CodigoLimite: "reporte_em_processamento");
        }

        var reporte = MontarReporte(pedido, agora, instalacaoId);
        try
        {
            db.Reportes.Add(reporte);
            db.ReporteHistorico.Add(new ReporteHistorico
            {
                Id = Guid.NewGuid(),
                ReporteId = reporte.Id,
                TipoEvento = "criacao",
                Detalhe = categoria is null ? tipo : $"{tipo}/{categoria}",
                CriadoEm = agora,
            });
            await db.SaveChangesAsync(ct);
        }
        catch
        {
            if (chaveHash is not null && idempotencia is not null)
                await idempotencia.LiberarAsync(chaveHash, CancellationToken.None);
            throw;
        }
        if (chaveHash is not null && idempotencia is not null)
            await idempotencia.ConfirmarAsync(chaveHash, reporte.Id, ct);

        // Teto global de disparos: conta os reportes da ultima hora
        // (incluindo este). Acima do teto o reporte fica salvo para o
        // admin, mas Discord e push dev nao disparam. Conservador de
        // proposito: e a protecao final do canal, nao o limite normal.
        var naUltimaHora = await db.Reportes.AsNoTracking()
            .CountAsync(r => r.CriadoEm >= agora.AddHours(-1), ct);
        if (naUltimaHora > Limites.LimiteNotificacoes())
        {
            logger?.LogWarning(
                "Reporte {ReporteId} salvo sem notificacao: teto global de {Limite} disparos por hora atingido.",
                reporte.Id, Limites.LimiteNotificacoes());
            return new(new ReporteCriadoDto(reporte.Id.ToString()), []);
        }

        // Falha ao notificar nao desfaz o reporte.
        try
        {
            if (notificador is not null)
                await notificador.NotificarNovoAsync(reporte, ct);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Falha ao notificar reporte novo {ReporteId}.", reporte.Id);
        }
        return new(new ReporteCriadoDto(reporte.Id.ToString()), []);
    }

    // Titulo final: o do app, ou gerado da categoria e do contexto.
    // Com o diagnostico desligado, o contexto nao entra nem no titulo.
    internal static string TituloDoPedido(
        CriarReporteRequest pedido, string tipo, string? categoria) =>
        string.IsNullOrWhiteSpace(pedido.Titulo)
            ? ReportesFormulario.GerarTitulo(tipo, categoria,
                (pedido.IncluirDiagnostico ?? true)
                    ? pedido.ContextoEstruturado
                    : null)
            : pedido.Titulo.Trim();

    // Contexto em texto: o do app, ou o resumo do contexto estruturado
    // quando o diagnostico esta ligado.
    internal static string? ContextoDoPedido(CriarReporteRequest pedido) =>
        Limpar(pedido.Contexto)
        ?? ((pedido.IncluirDiagnostico ?? true)
            ? ReportesFormulario.ResumoContexto(pedido.ContextoEstruturado)
            : null);

    // Monta a entidade a partir do pedido validado. Interruptor do
    // usuario desligado nao persiste contexto estruturado, diagnostico
    // nem log detalhado, mesmo se o payload trouxer; ausente assume
    // ligado, como no app antigo.
    internal static Reporte MontarReporte(
        CriarReporteRequest pedido, DateTimeOffset agora, Guid? instalacaoId)
    {
        var tipo = NormalizarTipo(pedido.Tipo);
        var categoria = ReportesFormulario.Normalizar(pedido.Categoria);
        var incluirDiagnostico = pedido.IncluirDiagnostico ?? true;
        var contextoEstruturado = incluirDiagnostico ? pedido.ContextoEstruturado : null;
        return new Reporte
        {
            Id = Guid.NewGuid(),
            Tipo = tipo,
            Categoria = categoria,
            Titulo = TituloDoPedido(pedido, tipo, categoria),
            Texto = pedido.Texto!.Trim(),
            Quando = ReportesFormulario.Normalizar(pedido.Quando),
            Frequencia = ReportesFormulario.Normalizar(pedido.Frequencia),
            Impacto = ReportesFormulario.Normalizar(pedido.Impacto),
            Nota = pedido.Nota,
            OcorridoEm = pedido.OcorridoEm,
            VersaoApp = Limpar(pedido.VersaoApp),
            Plataforma = Limpar(pedido.Plataforma),
            Contexto = ContextoDoPedido(pedido),
            ContextoEstruturado = ReportesFormulario.MontarContextoJson(contextoEstruturado),
            ModalContexto = ReportesFormulario.Normalizar(contextoEstruturado?.Modal),
            LinhaCodigoContexto = Limpar(contextoEstruturado?.LinhaCodigo),
            Diagnostico = incluirDiagnostico
                ? ReportesFormulario.MontarDiagnosticoJson(pedido.Diagnostico)
                : null,
            ModeloAparelho = Limpar(pedido.ModeloAparelho),
            VersaoSistema = Limpar(pedido.VersaoSistema),
            BateriaPercentual = pedido.BateriaPercentual,
            BateriaCarregando = pedido.BateriaCarregando,
            ModoEconomiaBateria = pedido.ModoEconomiaBateria,
            TipoRede = LimparMinusculo(pedido.TipoRede),
            UltimaFuncionalidade = Limpar(pedido.UltimaFuncionalidade),
            FluxoLogs = incluirDiagnostico ? Limpar(pedido.FluxoLogs) : null,
            PermissaoNotificacao = LimparMinusculo(pedido.PermissaoNotificacao),
            Tema = LimparMinusculo(pedido.Tema),
            EscalaFonte = pedido.EscalaFonte,
            TamanhoTela = Limpar(pedido.TamanhoTela),
            InstalacaoId = instalacaoId,
            Estado = "novo",
            Prioridade = "media",
            CriadoEm = agora,
        };
    }

    // Espera em segundos ate liberar vaga, ou null se pode enviar.
    // recentes vem do mais novo para o mais antigo, limitado ao maior
    // limite: a vaga abre quando o reporte que ocupa a ultima posicao
    // da janela sai dela.
    internal static int? AvaliarLimiteInstalacao(
        IReadOnlyList<DateTimeOffset> recentes, DateTimeOffset agora, ReportesOptions limites)
    {
        var naHora = recentes.Count(t => t >= agora.AddHours(-1));
        if (naHora >= limites.LimiteHora())
            return EsperaAte(recentes[limites.LimiteHora() - 1].AddHours(1), agora);
        if (recentes.Count >= limites.LimiteDia())
            return EsperaAte(recentes[limites.LimiteDia() - 1].AddHours(24), agora);
        return null;
    }

    private static int EsperaAte(DateTimeOffset libera, DateTimeOffset agora) =>
        Math.Max(1, (int)Math.Ceiling((libera - agora).TotalSeconds));

    public Task<(IReadOnlyList<ReporteAdminDto> Itens, int Total)> ListarAsync(
        int pagina = 1, int tamanho = 20, string? estado = null, string? tipo = null,
        CancellationToken ct = default) =>
        ListarAsync(pagina, tamanho, new FiltroReportesAdmin(estado, tipo), ct);

    public async Task<(IReadOnlyList<ReporteAdminDto> Itens, int Total)> ListarAsync(
        int pagina, int tamanho, FiltroReportesAdmin filtro, CancellationToken ct = default)
    {
        if (db is null)
            return ([], 0);
        var consulta = AplicarFiltros(db.Reportes.AsNoTracking(), filtro);
        var total = await consulta.CountAsync(ct);
        var paginaValida = Math.Max(pagina, 1);
        var tamanhoValido = Math.Clamp(tamanho, 1, 100);
        var itens = await consulta
            .OrderByDescending(r => r.CriadoEm)
            .Skip((paginaValida - 1) * tamanhoValido)
            .Take(tamanhoValido)
            .ToListAsync(ct);
        var contagens = await ContarTambemAconteceuAsync(
            itens.Select(r => r.Id).ToList(), ct);
        return (itens.Select(r => ParaAdmin(r, contagens.GetValueOrDefault(r.Id))).ToList(),
            total);
    }

    // Filtros da listagem; valor fora da lista fechada e ignorado, como
    // estado e tipo ja eram. Busca e contexto usam ILIKE com o texto do
    // admin escapado, para % e _ nao virarem curinga.
    internal static IQueryable<Reporte> AplicarFiltros(
        IQueryable<Reporte> consulta, FiltroReportesAdmin filtro)
    {
        if (EstadoValido(filtro.Estado))
            consulta = consulta.Where(r => r.Estado == filtro.Estado!.Trim().ToLowerInvariant());
        if (TipoValido(filtro.Tipo))
            consulta = consulta.Where(r => r.Tipo == filtro.Tipo!.Trim().ToLowerInvariant());
        if (ReportesFormulario.CategoriaValida(filtro.Categoria))
            consulta = consulta.Where(
                r => r.Categoria == filtro.Categoria!.Trim().ToLowerInvariant());
        if (ReportesFormulario.PrioridadeValida(filtro.Prioridade))
            consulta = consulta.Where(
                r => r.Prioridade == filtro.Prioridade!.Trim().ToLowerInvariant());
        if (!string.IsNullOrWhiteSpace(filtro.Busca))
        {
            var padrao = PadraoBusca(filtro.Busca);
            consulta = consulta.Where(r =>
                EF.Functions.ILike(r.Titulo, padrao)
                || EF.Functions.ILike(r.Texto, padrao));
        }
        if (!string.IsNullOrWhiteSpace(filtro.Versao))
        {
            var padrao = PadraoBusca(filtro.Versao);
            consulta = consulta.Where(r =>
                r.VersaoApp != null && EF.Functions.ILike(r.VersaoApp, padrao));
        }
        if (!string.IsNullOrWhiteSpace(filtro.Contexto))
        {
            var padrao = PadraoBusca(filtro.Contexto);
            var modal = filtro.Contexto.Trim().ToLowerInvariant();
            consulta = consulta.Where(r =>
                (r.Contexto != null && EF.Functions.ILike(r.Contexto, padrao))
                || r.ModalContexto == modal
                || (r.LinhaCodigoContexto != null
                    && EF.Functions.ILike(r.LinhaCodigoContexto, padrao)));
        }
        return consulta;
    }

    internal static string PadraoBusca(string texto) =>
        "%" + texto.Trim()
            .Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";

    internal async Task<Dictionary<Guid, int>> ContarTambemAconteceuAsync(
        IReadOnlyList<Guid> reporteIds, CancellationToken ct)
    {
        if (db is null || reporteIds.Count == 0)
            return [];
        return await db.ReporteTambemAconteceu.AsNoTracking()
            .Where(t => reporteIds.Contains(t.ReporteId))
            .GroupBy(t => t.ReporteId)
            .Select(g => new { ReporteId = g.Key, Total = g.Count() })
            .ToDictionaryAsync(x => x.ReporteId, x => x.Total, ct);
    }

    // Retorna o reporte atualizado, null se nao existe; erros se estado invalido.
    public async Task<(ReporteAdminDto? Reporte, IReadOnlyList<string> Erros)> AtualizarEstadoAsync(
        Guid id, string? estado, CancellationToken ct = default)
    {
        if (!EstadoValido(estado))
            return (null, [$"Estado deve ser um de: {string.Join(", ", EstadosValidos)}."]);
        if (db is null)
            return (null, ["Banco indisponivel."]);
        var reporte = await db.Reportes.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (reporte is null)
            return (null, []);
        var novoEstado = estado!.Trim().ToLowerInvariant();
        if (reporte.Estado != novoEstado)
        {
            RegistrarHistorico(reporte.Id, "estado",
                $"{reporte.Estado} -> {novoEstado}");
            reporte.Estado = novoEstado;
            await db.SaveChangesAsync(ct);
        }
        return (ParaAdmin(reporte), []);
    }

    // Responde o reporte: a mensagem entra na conversa e fica visivel em
    // "meus reportes" mesmo sem push; o push e tentativa a parte e a
    // falha dele nao apaga a resposta. Resposta/RespondidoEm guardam a
    // ultima resposta por compatibilidade. Status: ok, nao_encontrado,
    // mensagem_invalida ou push_falhou (banco indisponivel).
    public async Task<(ReporteAdminDto? Reporte, string Status)> ResponderAsync(
        Guid id, string? mensagem, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(mensagem) || mensagem.Trim().Length > 500)
            return (null, "mensagem_invalida");
        if (db is null)
            return (null, "push_falhou");
        var reporte = await db.Reportes.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (reporte is null)
            return (null, "nao_encontrado");

        var agora = Clock.GetUtcNow();
        var texto = mensagem.Trim();
        db.ReporteMensagens.Add(new ReporteMensagem
        {
            Id = Guid.NewGuid(),
            ReporteId = reporte.Id,
            Autor = "equipe",
            Texto = texto,
            CriadoEm = agora,
        });
        RegistrarHistorico(reporte.Id, "resposta", null, agora);
        if (reporte.Estado != "resolvido")
            RegistrarHistorico(reporte.Id, "estado",
                $"{reporte.Estado} -> resolvido", agora);
        reporte.Resposta = texto;
        reporte.RespondidoEm = agora;
        reporte.Estado = "resolvido";
        await db.SaveChangesAsync(ct);

        if (reporte.InstalacaoId is { } instalacao && push is not null)
        {
            try
            {
                await push.EnviarParaInstalacoesAsync(
                    [instalacao],
                    "Resposta ao seu reporte",
                    texto,
                    new
                    {
                        mode = "reporte-resposta",
                        reporteId = reporte.Id.ToString(),
                        mensagem = texto,
                    },
                    ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger?.LogWarning(ex,
                    "Falha no push da resposta do reporte {ReporteId}.", reporte.Id);
            }
        }
        return (ParaAdmin(reporte), "ok");
    }

    public async Task<bool> RemoverAsync(Guid id, CancellationToken ct = default)
    {
        if (db is null)
            return false;
        var reporte = await db.Reportes.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (reporte is null)
            return false;
        // Mensagens, historico e "tambem aconteceu" caem pela FK em cascata.
        db.Reportes.Remove(reporte);
        await db.SaveChangesAsync(ct);
        return true;
    }

    internal void RegistrarHistorico(
        Guid reporteId, string tipoEvento, string? detalhe, DateTimeOffset? em = null)
    {
        db?.ReporteHistorico.Add(new ReporteHistorico
        {
            Id = Guid.NewGuid(),
            ReporteId = reporteId,
            TipoEvento = tipoEvento,
            Detalhe = detalhe is { Length: > 500 } ? detalhe[..500] : detalhe,
            CriadoEm = em ?? Clock.GetUtcNow(),
        });
    }

    private static string? Limpar(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();

    private static string? LimparMinusculo(string? valor) =>
        Limpar(valor)?.ToLowerInvariant();

    internal static ReporteAdminDto ParaAdmin(
        Reporte r, int tambemAconteceu = 0, bool incluirDiagnostico = false) => new(
        r.Id.ToString(), r.Tipo, r.Titulo, r.Texto, r.VersaoApp, r.Plataforma,
        r.Contexto, r.ModeloAparelho, r.VersaoSistema,
        r.BateriaPercentual, r.BateriaCarregando, r.ModoEconomiaBateria,
        r.TipoRede, r.UltimaFuncionalidade, r.FluxoLogs,
        r.PermissaoNotificacao, r.Tema, r.EscalaFonte, r.TamanhoTela,
        r.InstalacaoId?.ToString(), r.Estado, r.Resposta,
        r.RespondidoEm, r.CriadoEm,
        r.Categoria, r.Quando, r.Frequencia, r.Impacto, r.Nota, r.OcorridoEm,
        ReportesFormulario.LerJson(r.ContextoEstruturado),
        r.ModalContexto, r.LinhaCodigoContexto,
        incluirDiagnostico ? ReportesFormulario.LerJson(r.Diagnostico) : null,
        r.Prioridade, ReportesFormulario.LerTags(r.Tags), r.NotaInterna,
        tambemAconteceu);
}
