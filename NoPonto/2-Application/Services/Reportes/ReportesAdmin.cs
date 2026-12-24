using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Reportes;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Reportes;

// Leitura e triagem administrativa: detalhe com conversa, historico e
// duplicados sugeridos, e a triagem (prioridade, tags, nota interna).
public sealed partial class ReportesService
{
    internal const int MaxDuplicadosSugeridos = 5;

    public async Task<ReporteAdminDetalheDto?> DetalheAsync(
        Guid id, CancellationToken ct = default)
    {
        if (db is null)
            return null;
        var reporte = await db.Reportes.AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == id, ct);
        if (reporte is null)
            return null;
        var mensagens = await db.ReporteMensagens.AsNoTracking()
            .Where(m => m.ReporteId == id)
            .OrderBy(m => m.CriadoEm)
            .ToListAsync(ct);
        var historico = await db.ReporteHistorico.AsNoTracking()
            .Where(h => h.ReporteId == id)
            .OrderBy(h => h.CriadoEm)
            .Take(100)
            .ToListAsync(ct);
        var duplicados = await DuplicadosSugeridosAsync(reporte, ct);
        var contagens = await ContarTambemAconteceuAsync(
            duplicados.Select(d => d.Id).Append(id).ToList(), ct);
        var admin = ParaAdmin(reporte, contagens.GetValueOrDefault(id),
            incluirDiagnostico: true);
        return new ReporteAdminDetalheDto(
            admin.Id, admin.Tipo, admin.Titulo, admin.Texto, admin.VersaoApp,
            admin.Plataforma, admin.Contexto, admin.ModeloAparelho,
            admin.VersaoSistema, admin.BateriaPercentual, admin.BateriaCarregando,
            admin.ModoEconomiaBateria, admin.TipoRede, admin.UltimaFuncionalidade,
            admin.FluxoLogs, admin.PermissaoNotificacao, admin.Tema,
            admin.EscalaFonte, admin.TamanhoTela, admin.InstalacaoId,
            admin.Estado, admin.Resposta, admin.RespondidoEm, admin.CriadoEm,
            admin.Categoria, admin.Quando, admin.Frequencia, admin.Impacto,
            admin.Nota, admin.OcorridoEm, admin.ContextoEstruturado,
            admin.ModalContexto, admin.LinhaCodigoContexto, admin.Diagnostico,
            admin.Prioridade, admin.Tags, admin.NotaInterna, admin.TambemAconteceu,
            MensagensComLegado(reporte, mensagens),
            historico.Select(h => new HistoricoReporteDto(
                h.TipoEvento, h.Detalhe, h.CriadoEm)).ToList(),
            duplicados.Select(d => new DuplicadoSugeridoDto(
                d.Id.ToString(), d.Titulo, d.Tipo, d.Categoria, d.Estado,
                d.CriadoEm, d.VersaoApp, d.LinhaCodigoContexto,
                contagens.GetValueOrDefault(d.Id))).ToList());
    }

    // Mesma regra da lista do usuario: resposta antiga do campo unico
    // entra na conversa quando ainda nao ha mensagem da equipe.
    private static IReadOnlyList<MensagemReporteDto> MensagensComLegado(
        Reporte reporte, IReadOnlyList<ReporteMensagem> mensagens)
    {
        var conversa = mensagens
            .Select(m => new MensagemReporteDto(m.Autor, m.Texto, m.CriadoEm))
            .ToList();
        if (!string.IsNullOrWhiteSpace(reporte.Resposta)
            && conversa.All(m => m.Autor != "equipe"))
        {
            conversa.Add(new MensagemReporteDto(
                "equipe", reporte.Resposta, reporte.RespondidoEm ?? reporte.CriadoEm));
            conversa = conversa.OrderBy(m => m.CriadoEm).ToList();
        }
        return conversa;
    }

    // Duplicado sugerido: mesma categoria (ou tipo, sem categoria), mesma
    // linha/modal do contexto quando houver e mesma versao do app quando
    // houver. Sem categoria nem linha, a sugestao seria fraca demais.
    internal static bool EhDuplicadoSugerido(Reporte referencia, Reporte candidato)
    {
        if (referencia.Id == candidato.Id)
            return false;
        if (referencia.Categoria is null && referencia.LinhaCodigoContexto is null)
            return false;
        if (referencia.Categoria is not null
            && candidato.Categoria != referencia.Categoria)
            return false;
        if (referencia.Categoria is null && candidato.Tipo != referencia.Tipo)
            return false;
        if (referencia.LinhaCodigoContexto is not null
            && candidato.LinhaCodigoContexto != referencia.LinhaCodigoContexto)
            return false;
        if (referencia.LinhaCodigoContexto is null
            && referencia.ModalContexto is not null
            && candidato.ModalContexto != referencia.ModalContexto)
            return false;
        if (referencia.VersaoApp is not null
            && candidato.VersaoApp != referencia.VersaoApp)
            return false;
        return true;
    }

    private async Task<IReadOnlyList<Reporte>> DuplicadosSugeridosAsync(
        Reporte referencia, CancellationToken ct)
    {
        if (db is null
            || (referencia.Categoria is null
                && referencia.LinhaCodigoContexto is null))
            return [];
        var consulta = db.Reportes.AsNoTracking().Where(r => r.Id != referencia.Id);
        if (referencia.Categoria is not null)
            consulta = consulta.Where(r => r.Categoria == referencia.Categoria);
        else
            consulta = consulta.Where(r => r.Tipo == referencia.Tipo);
        if (referencia.LinhaCodigoContexto is not null)
            consulta = consulta.Where(
                r => r.LinhaCodigoContexto == referencia.LinhaCodigoContexto);
        else if (referencia.ModalContexto is not null)
            consulta = consulta.Where(r => r.ModalContexto == referencia.ModalContexto);
        if (referencia.VersaoApp is not null)
            consulta = consulta.Where(r => r.VersaoApp == referencia.VersaoApp);
        return await consulta
            .OrderByDescending(r => r.CriadoEm)
            .Take(MaxDuplicadosSugeridos)
            .ToListAsync(ct);
    }

    // Triagem parcial: campo nulo mantem, tags vazia limpa, nota vazia
    // limpa. Retorna o reporte, null se nao existe; erros se invalido.
    public async Task<(ReporteAdminDto? Reporte, IReadOnlyList<string> Erros)>
        TriagemAsync(Guid id, TriagemReporteRequest pedido, CancellationToken ct = default)
    {
        var erros = new List<string>();
        if (!string.IsNullOrWhiteSpace(pedido.Prioridade)
            && !ReportesFormulario.PrioridadeValida(pedido.Prioridade))
            erros.Add($"Prioridade deve ser uma de: {string.Join(", ", ReportesFormulario.PrioridadesValidas)}.");
        var (tags, errosTags) = ReportesFormulario.NormalizarTags(pedido.Tags);
        erros.AddRange(errosTags);
        if (pedido.NotaInterna?.Trim().Length > 1000)
            erros.Add("NotaInterna deve ter no maximo 1000 caracteres.");
        if (erros.Count > 0)
            return (null, erros);
        if (db is null)
            return (null, ["Banco indisponivel."]);
        var reporte = await db.Reportes.FirstOrDefaultAsync(r => r.Id == id, ct);
        if (reporte is null)
            return (null, []);

        var mudancas = new List<string>();
        if (!string.IsNullOrWhiteSpace(pedido.Prioridade))
        {
            var prioridade = pedido.Prioridade.Trim().ToLowerInvariant();
            if (reporte.Prioridade != prioridade)
            {
                mudancas.Add($"prioridade {reporte.Prioridade} -> {prioridade}");
                reporte.Prioridade = prioridade;
            }
        }
        if (pedido.Tags is not null)
        {
            var novasTags = ReportesFormulario.MontarTagsJson(tags);
            if (reporte.Tags != novasTags)
            {
                mudancas.Add(tags.Count == 0
                    ? "tags limpas"
                    : $"tags: {string.Join(", ", tags)}");
                reporte.Tags = novasTags;
            }
        }
        if (pedido.NotaInterna is not null)
        {
            var nota = string.IsNullOrWhiteSpace(pedido.NotaInterna)
                ? null
                : pedido.NotaInterna.Trim();
            if (reporte.NotaInterna != nota)
            {
                // Historico registra que a nota mudou, sem repetir o texto.
                mudancas.Add(nota is null ? "nota interna limpa" : "nota interna atualizada");
                reporte.NotaInterna = nota;
            }
        }
        if (mudancas.Count > 0)
        {
            RegistrarHistorico(id, "triagem", string.Join("; ", mudancas));
            await db.SaveChangesAsync(ct);
        }
        var contagens = await ContarTambemAconteceuAsync([id], ct);
        return (ParaAdmin(reporte, contagens.GetValueOrDefault(id)), []);
    }
}
