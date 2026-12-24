using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Reportes;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Reportes;

// Conversa do reporte pelo lado do usuario: listar os proprios reportes,
// complementar e marcar "tambem aconteceu". A instalacao e a identidade:
// so o dono complementa, e reporte de outra instalacao responde como se
// nao existisse.
public sealed partial class ReportesService
{
    // Complementos por instalacao por hora, somando todos os reportes.
    internal const int MaxComplementosPorHora = 10;
    // Teto de mensagens por reporte, para a conversa nao virar caixa de spam.
    internal const int MaxMensagensPorReporte = 100;

    public async Task<IReadOnlyList<MeuReporteDto>> ListarDaInstalacaoAsync(
        Guid instalacaoId, int limite = 50, CancellationToken ct = default)
    {
        if (db is null || instalacaoId == Guid.Empty)
            return [];
        var reportes = await db.Reportes.AsNoTracking()
            .Where(r => r.InstalacaoId == instalacaoId)
            .OrderByDescending(r => r.CriadoEm)
            .Take(Math.Clamp(limite, 1, 100))
            .ToListAsync(ct);
        if (reportes.Count == 0)
            return [];
        var ids = reportes.Select(r => r.Id).ToList();
        var mensagens = await db.ReporteMensagens.AsNoTracking()
            .Where(m => ids.Contains(m.ReporteId))
            .OrderBy(m => m.CriadoEm)
            .ToListAsync(ct);
        var contagens = await ContarTambemAconteceuAsync(ids, ct);
        return reportes.Select(r => ParaMeuReporte(
            r,
            mensagens.Where(m => m.ReporteId == r.Id).ToList(),
            contagens.GetValueOrDefault(r.Id))).ToList();
    }

    internal static MeuReporteDto ParaMeuReporte(
        Reporte r, IReadOnlyList<ReporteMensagem> mensagens, int tambemAconteceu)
    {
        var conversa = mensagens
            .Select(m => new MensagemReporteDto(m.Autor, m.Texto, m.CriadoEm))
            .ToList();
        // Reporte antigo respondido antes da conversa existir: a resposta
        // guardada no campo unico entra como mensagem da equipe.
        if (!string.IsNullOrWhiteSpace(r.Resposta)
            && conversa.All(m => m.Autor != "equipe"))
        {
            conversa.Add(new MensagemReporteDto(
                "equipe", r.Resposta, r.RespondidoEm ?? r.CriadoEm));
            conversa = conversa.OrderBy(m => m.CriadoEm).ToList();
        }
        return new MeuReporteDto(
            r.Id.ToString(), r.Tipo, r.Categoria, r.Titulo, r.Texto, r.Estado,
            r.CriadoEm, r.OcorridoEm, r.Resposta, r.RespondidoEm, r.RespondidoEm,
            conversa, tambemAconteceu);
    }

    // So o dono da instalacao complementa o proprio reporte.
    internal static bool PodeComplementar(Guid? dono, Guid solicitante) =>
        dono is { } instalacao && instalacao != Guid.Empty
        && instalacao == solicitante;

    // Complemento reabre: resolvido ou lido volta para novo, para a
    // administracao reler com a informacao nova.
    internal static string EstadoAposComplemento(string estado) => "novo";

    // Espera em segundos ate liberar complemento, ou null se pode enviar.
    // recentes do mais novo para o mais antigo, na ultima hora.
    internal static int? AvaliarLimiteComplemento(
        IReadOnlyList<DateTimeOffset> recentes, DateTimeOffset agora)
    {
        if (recentes.Count < MaxComplementosPorHora)
            return null;
        var libera = recentes[MaxComplementosPorHora - 1].AddHours(1);
        return Math.Max(1, (int)Math.Ceiling((libera - agora).TotalSeconds));
    }

    // Status: ok, nao_encontrado (inclui reporte de outra instalacao),
    // texto_invalido, instalacao_invalida ou limite_complementos.
    public async Task<(ComplementoReporteDto? Complemento, string Status, int? RetryAfterSegundos)>
        ComplementarAsync(
            Guid id, ComplementoReporteRequest pedido, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pedido.Texto) || pedido.Texto.Trim().Length > 1000)
            return (null, "texto_invalido", null);
        if (!Guid.TryParse(pedido.InstalacaoId?.Trim(), out var instalacao)
            || instalacao == Guid.Empty)
            return (null, "instalacao_invalida", null);
        Guid? chave = null;
        if (!string.IsNullOrWhiteSpace(pedido.ChaveIdempotencia))
        {
            if (!Guid.TryParse(pedido.ChaveIdempotencia.Trim(), out var chaveValida)
                || chaveValida == Guid.Empty)
                return (null, "texto_invalido", null);
            chave = chaveValida;
        }
        if (db is null)
            return (null, "nao_encontrado", null);

        var reporte = await db.Reportes.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (reporte is null || !PodeComplementar(reporte.InstalacaoId, instalacao))
            return (null, "nao_encontrado", null);

        var texto = pedido.Texto.Trim();
        // Dedupe antes do limite: retry da fila nao conta como abuso.
        var existente = await BuscarComplementoDuplicadoAsync(id, chave, texto, ct);
        if (existente is not null)
            return (ParaComplemento(reporte, existente, duplicado: true), "ok", null);

        var agora = Clock.GetUtcNow();
        var recentes = await db.ReporteMensagens.AsNoTracking()
            .Where(m => m.Autor == "usuario" && m.CriadoEm >= agora.AddHours(-1))
            .Join(db.Reportes.AsNoTracking(), m => m.ReporteId, r => r.Id,
                (m, r) => new { m.CriadoEm, r.InstalacaoId })
            .Where(x => x.InstalacaoId == instalacao)
            .OrderByDescending(x => x.CriadoEm)
            .Take(MaxComplementosPorHora)
            .Select(x => x.CriadoEm)
            .ToListAsync(ct);
        if (AvaliarLimiteComplemento(recentes, agora) is { } espera)
            return (null, "limite_complementos", espera);

        var totalMensagens = await db.ReporteMensagens
            .CountAsync(m => m.ReporteId == id, ct);
        if (totalMensagens >= MaxMensagensPorReporte)
            return (null, "limite_complementos", 3600);

        var mensagem = new ReporteMensagem
        {
            Id = Guid.NewGuid(),
            ReporteId = id,
            Autor = "usuario",
            Texto = texto,
            ChaveIdempotencia = chave,
            CriadoEm = agora,
        };
        db.ReporteMensagens.Add(mensagem);
        RegistrarHistorico(id, "complemento", null, agora);
        var novoEstado = EstadoAposComplemento(reporte.Estado);
        if (reporte.Estado != novoEstado)
        {
            RegistrarHistorico(id, "estado",
                $"{reporte.Estado} -> {novoEstado}", agora);
            reporte.Estado = novoEstado;
        }
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Corrida de retry com a mesma chave: a outra tentativa gravou.
            db.ChangeTracker.Clear();
            var gravada = await BuscarComplementoDuplicadoAsync(id, chave, texto, ct);
            if (gravada is null)
                throw;
            var atual = await db.Reportes.AsNoTracking()
                .FirstOrDefaultAsync(r => r.Id == id, ct) ?? reporte;
            return (ParaComplemento(atual, gravada, duplicado: true), "ok", null);
        }
        return (ParaComplemento(reporte, mensagem, duplicado: false), "ok", null);
    }

    private async Task<ReporteMensagem?> BuscarComplementoDuplicadoAsync(
        Guid reporteId, Guid? chave, string texto, CancellationToken ct)
    {
        if (db is null)
            return null;
        if (chave is { } chaveValida)
        {
            var porChave = await db.ReporteMensagens.AsNoTracking()
                .FirstOrDefaultAsync(
                    m => m.ReporteId == reporteId
                        && m.ChaveIdempotencia == chaveValida, ct);
            if (porChave is not null)
                return porChave;
        }
        // Sem chave (ou chave nova): mesmo texto do usuario em 10 minutos
        // e retry, nao complemento novo.
        var desde = Clock.GetUtcNow().AddMinutes(-10);
        return await db.ReporteMensagens.AsNoTracking()
            .Where(m => m.ReporteId == reporteId && m.Autor == "usuario"
                && m.Texto == texto && m.CriadoEm >= desde)
            .OrderByDescending(m => m.CriadoEm)
            .FirstOrDefaultAsync(ct);
    }

    private static ComplementoReporteDto ParaComplemento(
        Reporte reporte, ReporteMensagem mensagem, bool duplicado) => new(
        mensagem.Id.ToString(),
        reporte.Id.ToString(),
        reporte.Estado,
        duplicado,
        new MensagemReporteDto(mensagem.Autor, mensagem.Texto, mensagem.CriadoEm));

    // Status: ok, nao_encontrado ou instalacao_invalida. Marcar de novo
    // nao duplica: devolve a contagem com registrado=false.
    public async Task<(TambemAconteceuDto? Resultado, string Status)>
        TambemAconteceuAsync(
            Guid id, TambemAconteceuRequest pedido, CancellationToken ct = default)
    {
        if (!Guid.TryParse(pedido.InstalacaoId?.Trim(), out var instalacao)
            || instalacao == Guid.Empty)
            return (null, "instalacao_invalida");
        if (db is null)
            return (null, "nao_encontrado");
        var existe = await db.Reportes.AsNoTracking().AnyAsync(r => r.Id == id, ct);
        if (!existe)
            return (null, "nao_encontrado");

        var jaMarcou = await db.ReporteTambemAconteceu.AsNoTracking()
            .AnyAsync(t => t.ReporteId == id && t.InstalacaoId == instalacao, ct);
        var registrado = false;
        if (!jaMarcou)
        {
            db.ReporteTambemAconteceu.Add(new ReporteTambemAconteceu
            {
                ReporteId = id,
                InstalacaoId = instalacao,
                CriadoEm = Clock.GetUtcNow(),
            });
            try
            {
                await db.SaveChangesAsync(ct);
                registrado = true;
            }
            catch (DbUpdateException)
            {
                // Corrida com a mesma instalacao: ja estava marcado.
                db.ChangeTracker.Clear();
            }
        }
        var total = await db.ReporteTambemAconteceu.AsNoTracking()
            .CountAsync(t => t.ReporteId == id, ct);
        return (new TambemAconteceuDto(id.ToString(), total, registrado), "ok");
    }
}
