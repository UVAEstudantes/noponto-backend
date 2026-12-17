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
        logger.LogWarning(
            "Reporte novo {ReporteId} tipo={Tipo} titulo={Titulo} estado={Estado} versaoApp={VersaoApp} plataforma={Plataforma} contexto={Contexto} texto={Texto}",
            reporte.Id, reporte.Tipo, reporte.Titulo, reporte.Estado, reporte.VersaoApp,
            reporte.Plataforma, reporte.Contexto, reporte.Texto);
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

// Reportes do usuario: escrita publica validada, leitura/gestao administrativa.
public sealed class ReportesService(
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
    public static readonly string[] TiposValidos = ["problema", "sugestao", "outro"];
    public static readonly string[] TiposRedeValidos = ["wifi", "dados", "sem_conexao", "outro"];
    public static readonly string[] TemasValidos = ["claro", "escuro"];

    private TimeProvider Clock => clock ?? TimeProvider.System;

    public static IReadOnlyList<string> Validar(CriarReporteRequest pedido)
    {
        var erros = new List<string>();
        if (!string.IsNullOrWhiteSpace(pedido.Tipo) && !TipoValido(pedido.Tipo))
            erros.Add($"Tipo deve ser um de: {string.Join(", ", TiposValidos)}.");
        if (string.IsNullOrWhiteSpace(pedido.Titulo))
            erros.Add("Titulo e obrigatorio.");
        else if (pedido.Titulo.Trim().Length > 120)
            erros.Add("Titulo deve ter no maximo 120 caracteres.");
        if (string.IsNullOrWhiteSpace(pedido.Texto))
            erros.Add("Texto e obrigatorio.");
        else if (pedido.Texto.Trim().Length > 1000)
            erros.Add("Texto deve ter no maximo 1000 caracteres.");
        if (pedido.Contexto?.Trim().Length > 500)
            erros.Add("Contexto deve ter no maximo 500 caracteres.");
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
        var titulo = pedido.Titulo!.Trim();
        var texto = pedido.Texto!.Trim();
        var contexto = Limpar(pedido.Contexto);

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

        var reporte = new Reporte
        {
            Id = Guid.NewGuid(),
            Tipo = tipo,
            Titulo = titulo,
            Texto = texto,
            VersaoApp = Limpar(pedido.VersaoApp),
            Plataforma = Limpar(pedido.Plataforma),
            Contexto = contexto,
            ModeloAparelho = Limpar(pedido.ModeloAparelho),
            VersaoSistema = Limpar(pedido.VersaoSistema),
            BateriaPercentual = pedido.BateriaPercentual,
            BateriaCarregando = pedido.BateriaCarregando,
            ModoEconomiaBateria = pedido.ModoEconomiaBateria,
            TipoRede = LimparMinusculo(pedido.TipoRede),
            UltimaFuncionalidade = Limpar(pedido.UltimaFuncionalidade),
            FluxoLogs = Limpar(pedido.FluxoLogs),
            PermissaoNotificacao = LimparMinusculo(pedido.PermissaoNotificacao),
            Tema = LimparMinusculo(pedido.Tema),
            EscalaFonte = pedido.EscalaFonte,
            TamanhoTela = Limpar(pedido.TamanhoTela),
            InstalacaoId = instalacaoId,
            Estado = "novo",
            CriadoEm = agora,
        };
        try
        {
            db.Reportes.Add(reporte);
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

    public async Task<(IReadOnlyList<ReporteAdminDto> Itens, int Total)> ListarAsync(
        int pagina = 1, int tamanho = 20, string? estado = null, string? tipo = null,
        CancellationToken ct = default)
    {
        if (db is null)
            return ([], 0);
        var consulta = db.Reportes.AsNoTracking();
        if (EstadoValido(estado))
            consulta = consulta.Where(r => r.Estado == estado!.Trim().ToLowerInvariant());
        if (TipoValido(tipo))
            consulta = consulta.Where(r => r.Tipo == tipo!.Trim().ToLowerInvariant());
        var total = await consulta.CountAsync(ct);
        var paginaValida = Math.Max(pagina, 1);
        var tamanhoValido = Math.Clamp(tamanho, 1, 100);
        var itens = await consulta
            .OrderByDescending(r => r.CriadoEm)
            .Skip((paginaValida - 1) * tamanhoValido)
            .Take(tamanhoValido)
            .ToListAsync(ct);
        return (itens.Select(ParaAdmin).ToList(), total);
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
        reporte.Estado = estado!.Trim().ToLowerInvariant();
        await db.SaveChangesAsync(ct);
        return (ParaAdmin(reporte), []);
    }

    // Responde o reporte por push a instalacao que o enviou e registra a
    // resposta, marcando como resolvido. Status: ok, nao_encontrado,
    // sem_instalacao, sem_token, push_falhou ou mensagem_invalida.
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
        if (reporte.InstalacaoId is not { } instalacao)
            return (null, "sem_instalacao");
        if (push is null)
            return (null, "push_falhou");

        var resultado = await push.EnviarParaInstalacoesAsync(
            [instalacao],
            "Resposta ao seu reporte",
            mensagem.Trim(),
            new
            {
                mode = "reporte-resposta",
                reporteId = reporte.Id.ToString(),
                mensagem = mensagem.Trim(),
            },
            ct);
        if (resultado.Status == "sem_destinatarios")
            return (null, "sem_token");
        if (resultado.Enviados == 0)
            return (null, "push_falhou");

        reporte.Resposta = mensagem.Trim();
        reporte.RespondidoEm = Clock.GetUtcNow();
        reporte.Estado = "resolvido";
        await db.SaveChangesAsync(ct);
        return (ParaAdmin(reporte), "ok");
    }

    public async Task<bool> RemoverAsync(Guid id, CancellationToken ct = default)
    {
        if (db is null)
            return false;
        var reporte = await db.Reportes.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (reporte is null)
            return false;
        db.Reportes.Remove(reporte);
        await db.SaveChangesAsync(ct);
        return true;
    }

    private static string? Limpar(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();

    private static string? LimparMinusculo(string? valor) =>
        Limpar(valor)?.ToLowerInvariant();

    private static ReporteAdminDto ParaAdmin(Reporte r) => new(
        r.Id.ToString(), r.Tipo, r.Titulo, r.Texto, r.VersaoApp, r.Plataforma,
        r.Contexto, r.ModeloAparelho, r.VersaoSistema,
        r.BateriaPercentual, r.BateriaCarregando, r.ModoEconomiaBateria,
        r.TipoRede, r.UltimaFuncionalidade, r.FluxoLogs,
        r.PermissaoNotificacao, r.Tema, r.EscalaFonte, r.TamanhoTela,
        r.InstalacaoId?.ToString(), r.Estado, r.Resposta,
        r.RespondidoEm, r.CriadoEm);
}
