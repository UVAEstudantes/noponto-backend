using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Linhas;
using NoPonto.Domain.Entities;

namespace NoPonto.API.Controllers;

// Sincroniza apelidos confirmados pela ferramenta de dados para o banco,
// na tabela de identidades externas. Decisao continua versionada no
// noponto-scripts; aqui so entra o que foi confirmado com motivo.
[ApiController]
[ApiExplorerSettings(GroupName = "admin")]
[Route("admin/estrutura/apelidos")]
[Produces("application/json")]
public sealed class AdminApelidosLinhasController(TransporteDbContext db) : ControllerBase
{
    public sealed record ApelidoEntrada(string CodigoAtual, string Apelido, string? Motivo);
    public sealed record SincronizarEntrada(List<ApelidoEntrada> Apelidos, bool Confirmar);

    [HttpPost("sincronizar")]
    public async Task<IActionResult> Sincronizar([FromBody] SincronizarEntrada entrada, CancellationToken ct)
    {
        if (!entrada.Confirmar)
            return BadRequest(new { mensagem = "confirmar=true e obrigatorio." });
        var fonte = await db.FontesEstruturais.FirstOrDefaultAsync(x => x.Codigo == "DATARIO_GTFS", ct);
        if (fonte is null)
            return Conflict(new { mensagem = "Fonte DATARIO_GTFS nao encontrada." });
        var vistos = new HashSet<string>();
        var criados = 0; var existentes = 0; var recusados = new List<string>();
        foreach (var item in entrada.Apelidos)
        {
            var atual = item.CodigoAtual.Trim();
            var apelido = LinhaApelidos.Normalizar(item.Apelido);
            if (!vistos.Add($"{atual}|{apelido}")) { existentes++; continue; }
            var linha = await db.Linhas.FirstOrDefaultAsync(x => x.Codigo == atual, ct);
            if (linha is null || apelido.Length == 0 || apelido == LinhaApelidos.Normalizar(atual))
            { recusados.Add($"{item.Apelido}->{atual}"); continue; }
            var conflito = await db.Linhas.AnyAsync(x => x.Id != linha.Id
                && x.Codigo == item.Apelido.Trim(), ct);
            if (conflito) { recusados.Add($"{item.Apelido}->{atual}"); continue; }
            var ja = await db.LinhasIdentidadesExternas.AnyAsync(x =>
                x.Tipo == "APELIDO_CODIGO" && x.LinhaId == linha.Id
                && x.ExternalId == apelido, ct);
            if (ja) { existentes++; continue; }
            db.LinhasIdentidadesExternas.Add(new LinhaIdentidadeExterna
            {
                Id = Guid.NewGuid(), LinhaId = linha.Id, FonteEstruturalId = fonte.Id,
                Tipo = "APELIDO_CODIGO", ExternalId = apelido,
                OrigemMapeamento = OrigensMapeamento.Manual, Confianca = 1,
                Justificativa = item.Motivo
            });
            criados++;
        }
        await db.SaveChangesAsync(ct);
        return Ok(new { criados, existentes, recusados });
    }
}
