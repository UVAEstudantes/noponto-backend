using Microsoft.EntityFrameworkCore;

namespace NoPonto.Application.Reportes;

// Retencao do diagnostico: passado o prazo configurado, apaga o pacote
// de diagnostico, o contexto estruturado e o log detalhado dos reportes
// antigos, mantendo tipo, categoria, estado e conversa para estatistica.
// Um UPDATE so, uma vez por dia, sem pesar no servidor caseiro.
public sealed partial class ReportesService
{
    // Corte do expurgo; nulo quando a retencao esta desligada (zero dias).
    internal static DateTimeOffset? CorteRetencao(DateTimeOffset agora, int dias) =>
        dias <= 0 ? null : agora.AddDays(-dias);

    public async Task<int> ExpurgarDiagnosticoAntigoAsync(
        CancellationToken ct = default)
    {
        if (db is null || CorteRetencao(Clock.GetUtcNow(), Limites.RetencaoDias())
                is not { } corte)
            return 0;
        return await db.Reportes
            .Where(r => r.CriadoEm < corte
                && (r.Diagnostico != null || r.ContextoEstruturado != null
                    || r.FluxoLogs != null))
            .ExecuteUpdateAsync(setters => setters
                .SetProperty(r => r.Diagnostico, (string?)null)
                .SetProperty(r => r.ContextoEstruturado, (string?)null)
                .SetProperty(r => r.FluxoLogs, (string?)null), ct);
    }
}
