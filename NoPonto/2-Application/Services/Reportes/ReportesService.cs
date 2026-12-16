using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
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

// Reportes do usuario: escrita publica validada, leitura/gestao administrativa.
public sealed class ReportesService(
    TransporteDbContext? db = null,
    TimeProvider? clock = null,
    INotificadorReportes? notificador = null,
    ILogger<ReportesService>? logger = null,
    IAvisosPushDispatcher? push = null)
{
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
        return erros;
    }

    public static bool EstadoValido(string? estado) =>
        estado is not null && EstadosValidos.Contains(estado.Trim().ToLowerInvariant());

    public static bool TipoValido(string? tipo) =>
        tipo is not null && TiposValidos.Contains(tipo.Trim().ToLowerInvariant());

    // Tipo ausente ou vazio assume o padrao "problema".
    public static string NormalizarTipo(string? tipo) =>
        string.IsNullOrWhiteSpace(tipo) ? "problema" : tipo.Trim().ToLowerInvariant();

    // Retorna o id criado ou a lista de erros de validacao.
    public async Task<(ReporteCriadoDto? Criado, IReadOnlyList<string> Erros)> CriarAsync(
        CriarReporteRequest pedido, CancellationToken ct = default)
    {
        var erros = Validar(pedido);
        if (erros.Count > 0 || db is null)
            return (null, erros.Count > 0 ? erros : ["Banco indisponivel."]);

        var reporte = new Reporte
        {
            Id = Guid.NewGuid(),
            Tipo = NormalizarTipo(pedido.Tipo),
            Titulo = pedido.Titulo!.Trim(),
            Texto = pedido.Texto!.Trim(),
            VersaoApp = Limpar(pedido.VersaoApp),
            Plataforma = Limpar(pedido.Plataforma),
            Contexto = Limpar(pedido.Contexto),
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
            InstalacaoId = Guid.TryParse(pedido.InstalacaoId?.Trim(), out var instalacao)
                ? instalacao : null,
            Estado = "novo",
            CriadoEm = Clock.GetUtcNow(),
        };
        db.Reportes.Add(reporte);
        await db.SaveChangesAsync(ct);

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
        return (new ReporteCriadoDto(reporte.Id.ToString()), []);
    }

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
