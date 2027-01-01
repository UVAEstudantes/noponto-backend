using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.Tarifas;
using NoPonto.Data.Tarifas;
using NoPonto.Domain.Entities;
using NoPonto.Domain.Tarifas;

namespace NoPonto.Application.Tarifas;

public sealed class TarifasException(int status, string mensagem) : Exception(mensagem)
{
    public int Status { get; } = status;
}

public sealed class TarifaService(TransporteDbContext db, TarifasStore store)
{
    public async Task<Guid> ValidarEscopoAsync(Guid? modalId, Guid? linhaId, CancellationToken ct)
    {
        if (modalId is null && linhaId is null) throw new TarifasException(400, "Informe modalId ou linhaId.");
        if (modalId is not null && !await db.Modais.AnyAsync(x => x.Id == modalId, ct))
            throw new TarifasException(404, "Modal não encontrado.");
        if (linhaId is null) return modalId!.Value;
        var linha = await db.Linhas.AsNoTracking().SingleOrDefaultAsync(x => x.Id == linhaId, ct)
            ?? throw new TarifasException(404, "Linha não encontrada.");
        if (modalId is not null && linha.ModalId != modalId)
            throw new TarifasException(400, "Linha não pertence ao modal informado.");
        if (!await db.Modais.AnyAsync(x => x.Id == linha.ModalId, ct))
            throw new TarifasException(404, "Modal da linha não encontrado.");
        return linha.ModalId;
    }

    public async Task<TarifasResolvidasResposta> ResolverAsync(Guid? modalId, Guid? linhaId, CancellationToken ct = default)
    {
        var modal = await ValidarEscopoAsync(modalId, linhaId, ct);
        var tarifas = await db.Tarifas.AsNoTracking().Where(x => x.ModalId == modal
            || (linhaId != null && x.LinhaId == linhaId)).ToArrayAsync(ct);
        var tarifa = tarifas.FirstOrDefault(x => linhaId != null && x.LinhaId == linhaId)
            ?? tarifas.FirstOrDefault(x => x.ModalId == modal);
        var formas = await db.FormasPagamentoVinculos.AsNoTracking()
            .Where(x => x.ModalId == modal || (linhaId != null && x.LinhaId == linhaId))
            .Select(x => new { x.FormaPagamento.Id, x.FormaPagamento.Nome, x.FormaPagamento.NomeNormalizado,
                x.FormaPagamento.Icone, x.FormaPagamento.Cor })
            .Distinct().ToArrayAsync(ct);
        return new(modal, linhaId,
            new(tarifa?.Valor, tarifa is null ? null : tarifa.LinhaId is null ? "MODAL" : "LINHA", tarifa?.Fonte),
            formas.OrderBy(x => x.NomeNormalizado, StringComparer.Ordinal).ThenBy(x => x.Id)
                .Select(x => new FormaPagamentoResposta(x.Id, x.Nome, x.Icone, x.Cor)).ToArray());
    }

    // Foto agregada leve para a tela de tarifas do painel: modais com
    // tarifa padrao e formas, catalogo de formas e total de excecoes.
    // As linhas com excecao ou vinculo proprio vem paginadas de
    // ListarExcecoesAdminAsync; o agregado nao carrega todas elas.
    public async Task<TarifasAdminResposta> ListarAdminAsync(CancellationToken ct = default)
    {
        var modais = await db.Modais.AsNoTracking().ToArrayAsync(ct);
        var tarifasModal = await db.Tarifas.AsNoTracking()
            .Where(x => x.ModalId != null).ToArrayAsync(ct);
        var totalExcecoes = await db.Tarifas.AsNoTracking()
            .CountAsync(x => x.LinhaId != null, ct);
        var formas = await db.FormasPagamento.AsNoTracking().ToArrayAsync(ct);
        var vinculosModal = await db.FormasPagamentoVinculos.AsNoTracking()
            .Where(x => x.ModalId != null)
            .Include(x => x.FormaPagamento).ToArrayAsync(ct);
        return MontarAdmin(modais, tarifasModal, formas, vinculosModal, totalExcecoes);
    }

    internal static TarifasAdminResposta MontarAdmin(
        IReadOnlyList<Modal> modais, IReadOnlyList<Tarifa> tarifasModal,
        IReadOnlyList<FormaPagamento> formas, IReadOnlyList<FormaPagamentoVinculo> vinculosModal,
        int totalExcecoes)
    {
        static TarifaAdminResposta? TarifaDe(Tarifa? tarifa) => tarifa is null
            ? null
            : new(tarifa.Valor, tarifa.Fonte, tarifa.AtualizadoEmUtc);
        static FormaPagamentoResposta FormaDe(FormaPagamento forma) =>
            new(forma.Id, forma.Nome, forma.Icone, forma.Cor);

        return new(
            modais.OrderBy(x => x.Nome, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id)
                .Select(modal => new ModalTarifaAdminResposta(modal.Id, modal.Nome,
                    TarifaDe(tarifasModal.FirstOrDefault(x => x.ModalId == modal.Id)),
                    vinculosModal.Where(x => x.ModalId == modal.Id)
                        .Select(x => x.FormaPagamento)
                        .OrderBy(x => x.NomeNormalizado, StringComparer.Ordinal).ThenBy(x => x.Id)
                        .Select(FormaDe).ToArray())).ToArray(),
            formas.OrderBy(x => x.NomeNormalizado, StringComparer.Ordinal).ThenBy(x => x.Id)
                .Select(FormaDe).ToArray(),
            totalExcecoes);
    }

    // Busca por trecho do codigo ou do nome, para a tela achar a linha
    // antes de criar a excecao. Busca vazia nao lista a rede inteira.
    public async Task<IReadOnlyList<LinhaBuscaAdminResposta>> BuscarLinhasAdminAsync(
        string? busca, CancellationToken ct = default)
    {
        var termo = busca?.Trim();
        if (string.IsNullOrEmpty(termo)) return [];
        var padrao = $"%{termo}%";
        var linhas = await db.Linhas.AsNoTracking()
            .Where(x => EF.Functions.ILike(x.Codigo, padrao) || EF.Functions.ILike(x.Nome, padrao))
            .OrderBy(x => x.Codigo).ThenBy(x => x.Id)
            .Take(20)
            .Select(x => new { x.Id, x.Codigo, x.Nome, x.ModalId, TemExcecao = db.Tarifas.Any(t => t.LinhaId == x.Id) })
            .ToArrayAsync(ct);
        if (linhas.Length == 0) return [];
        var modalIds = linhas.Select(x => x.ModalId).Distinct().ToArray();
        var modais = await db.Modais.AsNoTracking().Where(x => modalIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
        return linhas.Select(x => new LinhaBuscaAdminResposta(x.Id, x.Codigo, x.Nome,
            x.ModalId, modais.GetValueOrDefault(x.ModalId, ""), x.TemExcecao)).ToArray();
    }

    // Linhas com excecao de tarifa ou vinculo proprio de formas,
    // paginadas, com as formas vinculadas de cada linha da pagina. Linha
    // so com formas vem com valor/fonte nulos (herda o modal) para o
    // vinculo continuar gerenciavel sem o agregado carregar as linhas.
    // Filtro de fonte casa so quem tem excecao daquela fonte (MANUAL ou
    // ARCGIS_SPPO). Ordenacao declarativa com allowlist: atualizadoEmUtc,
    // codigo, valor, nome.
    public async Task<PaginacaoRespostaDTO<ExcecaoTarifaAdminResposta>> ListarExcecoesAdminAsync(
        string? busca, Guid? modalId, string? fonte,
        int? page, int? pageSize, string? ordenar, CancellationToken ct = default)
    {
        IReadOnlyList<CampoOrdenacaoAdmin> campos;
        (int Pagina, int TamanhoPagina) paginacao;
        try
        {
            campos = ConsultaAdmin.ParseOrdenacao(ordenar,
                ["atualizadoEmUtc", "codigo", "valor", "nome"], "-atualizadoEmUtc,codigo");
            paginacao = ConsultaAdmin.ValidarPaginacao(page, pageSize, 25);
        }
        catch (ArgumentException ex) { throw new TarifasException(400, ex.Message); }
        var fonteFiltro = fonte?.Trim().ToUpperInvariant();
        if (!string.IsNullOrEmpty(fonteFiltro) && fonteFiltro is not ("MANUAL" or "ARCGIS_SPPO" or "GTFS_SMTR"))
            throw new TarifasException(400, "fonte deve ser MANUAL, ARCGIS_SPPO ou GTFS_SMTR.");

        var query = db.Linhas.AsNoTracking().Where(x =>
            db.Tarifas.Any(t => t.LinhaId == x.Id)
            || db.FormasPagamentoVinculos.Any(v => v.LinhaId == x.Id));
        if (modalId.HasValue) query = query.Where(x => x.ModalId == modalId.Value);
        if (!string.IsNullOrEmpty(fonteFiltro))
            query = query.Where(x => db.Tarifas.Any(t => t.LinhaId == x.Id && t.Fonte == fonteFiltro));
        var padrao = ConsultaAdmin.PadraoBusca(busca);
        if (padrao is not null)
            query = query.Where(x => EF.Functions.ILike(x.Codigo, padrao, "\\")
                || EF.Functions.ILike(x.Nome.ToLower()
                    .Replace("á", "a").Replace("à", "a").Replace("ã", "a").Replace("â", "a")
                    .Replace("é", "e").Replace("ê", "e").Replace("í", "i")
                    .Replace("ó", "o").Replace("ô", "o").Replace("õ", "o")
                    .Replace("ú", "u").Replace("ü", "u").Replace("ç", "c"), padrao, "\\"));

        var total = await query.CountAsync(ct);
        var paginaItens = await ProjetarExcecoes(OrdenarExcecoes(query, campos)
            .Skip((paginacao.Pagina - 1) * paginacao.TamanhoPagina)
            .Take(paginacao.TamanhoPagina)).ToListAsync(ct);

        var linhaIds = paginaItens.Select(x => x.LinhaId).ToArray();
        var vinculos = linhaIds.Length == 0
            ? []
            : await db.FormasPagamentoVinculos.AsNoTracking()
                .Where(v => v.LinhaId != null && linhaIds.Contains(v.LinhaId.Value))
                .Include(v => v.FormaPagamento).ToArrayAsync(ct);
        var itens = paginaItens.Select(x => new ExcecaoTarifaAdminResposta(
            x.TarifaId, x.LinhaId, x.Codigo, x.Nome, x.ModalId, x.Modal,
            x.Valor, x.Fonte, x.CriadoEmUtc, x.AtualizadoEmUtc, x.TemFormasProprias,
            vinculos.Where(v => v.LinhaId == x.LinhaId)
                .Select(v => v.FormaPagamento)
                .OrderBy(f => f.NomeNormalizado, StringComparer.Ordinal).ThenBy(f => f.Id)
                .Select(f => new FormaPagamentoResposta(f.Id, f.Nome, f.Icone, f.Cor))
                .ToArray())).ToArray();
        return ConsultaAdmin.Paginar(itens, paginacao.Pagina, paginacao.TamanhoPagina, total);
    }

    // Ordenacao sobre a entidade, antes da projecao: ordenar pela
    // propriedade calculada do DTO (subconsulta da tarifa) nao traduz
    // para SQL no EF. A chave repete a subconsulta.
    internal IQueryable<Linha> OrdenarExcecoes(
        IQueryable<Linha> query, IReadOnlyList<CampoOrdenacaoAdmin> campos)
    {
        var seletores = new Dictionary<string, Expression<Func<Linha, object>>>
        {
            ["atualizadoEmUtc"] = x => db.Tarifas.Where(t => t.LinhaId == x.Id)
                .Select(t => (DateTime?)t.AtualizadoEmUtc).FirstOrDefault()!,
            ["codigo"] = x => x.Codigo,
            ["valor"] = x => db.Tarifas.Where(t => t.LinhaId == x.Id)
                .Select(t => (decimal?)t.Valor).FirstOrDefault()!,
            ["nome"] = x => x.Nome
        };
        return ConsultaAdmin.AplicarOrdenacao(query, campos, seletores, x => x.Id);
    }

    internal IQueryable<ExcecaoProjetada> ProjetarExcecoes(IQueryable<Linha> query) =>
        query.Select(x => new ExcecaoProjetada(
            db.Tarifas.Where(t => t.LinhaId == x.Id)
                .Select(t => (Guid?)t.Id).FirstOrDefault(),
            x.Id, x.Codigo, x.Nome, x.ModalId, x.Modal.Nome,
            db.Tarifas.Where(t => t.LinhaId == x.Id)
                .Select(t => (decimal?)t.Valor).FirstOrDefault(),
            db.Tarifas.Where(t => t.LinhaId == x.Id)
                .Select(t => t.Fonte).FirstOrDefault(),
            db.Tarifas.Where(t => t.LinhaId == x.Id)
                .Select(t => (DateTime?)t.CriadoEmUtc).FirstOrDefault(),
            db.Tarifas.Where(t => t.LinhaId == x.Id)
                .Select(t => (DateTime?)t.AtualizadoEmUtc).FirstOrDefault(),
            db.FormasPagamentoVinculos.Any(v => v.LinhaId == x.Id)));

    // Exclui a forma do catalogo desvinculando de todos os modais e linhas
    // na mesma transacao; a FK do vinculo e Restrict, entao vinculo sai
    // antes. Retorna quantos vinculos foram removidos.
    public async Task<int> ExcluirFormaAsync(Guid id, CancellationToken ct = default)
    {
        if (!await db.FormasPagamento.AnyAsync(x => x.Id == id, ct))
            throw new TarifasException(404, "Forma de pagamento não encontrada.");
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var vinculos = await db.FormasPagamentoVinculos
            .Where(x => x.FormaPagamentoId == id).ExecuteDeleteAsync(ct);
        var excluidas = await db.FormasPagamento.Where(x => x.Id == id).ExecuteDeleteAsync(ct);
        if (excluidas == 0) throw new TarifasException(404, "Forma de pagamento não encontrada.");
        await transacao.CommitAsync(ct);
        return vinculos;
    }

    public async Task DefinirAsync(Guid? modalId, Guid? linhaId, decimal? valor, CancellationToken ct = default)
    {
        if (valor is null || !RegrasTarifarias.ValorValido(valor.Value))
            throw new TarifasException(400, "Valor deve ser não negativo, até 99999999.99, com no máximo duas casas decimais.");
        await ValidarEscopoAsync(modalId, linhaId, ct);
        await EscritaAsync(() => store.SalvarAsync(modalId, linhaId, valor.Value, "MANUAL", ct));
    }

    public async Task RemoverAsync(Guid? modalId, Guid? linhaId, CancellationToken ct = default)
    {
        await ValidarEscopoAsync(modalId, linhaId, ct);
        await db.Tarifas.Where(x => linhaId != null ? x.LinhaId == linhaId : x.ModalId == modalId).ExecuteDeleteAsync(ct);
    }

    public async Task<IReadOnlyList<FormaPagamentoResposta>> ListarFormasAsync(CancellationToken ct = default)
    {
        var formas = await db.FormasPagamento.AsNoTracking().ToArrayAsync(ct);
        return formas.OrderBy(x => x.NomeNormalizado, StringComparer.Ordinal).ThenBy(x => x.Id)
            .Select(x => new FormaPagamentoResposta(x.Id, x.Nome, x.Icone, x.Cor)).ToArray();
    }

    public Task<FormaPagamentoResposta> CriarFormaAsync(string? nome, CancellationToken ct = default) =>
        CriarFormaAsync(nome, null, null, ct);

    public async Task<FormaPagamentoResposta> CriarFormaAsync(string? nome, string? icone, string? cor,
        CancellationToken ct = default)
    {
        var normalized = ValidarForma(nome, icone, cor);
        if (await db.FormasPagamento.AnyAsync(x => x.NomeNormalizado == normalized.Chave, ct))
            throw new TarifasException(409, "Forma de pagamento já cadastrada.");
        var forma = new FormaPagamento { Id = Guid.NewGuid(), Nome = normalized.Nome,
            NomeNormalizado = normalized.Chave, Icone = icone, Cor = cor, CriadoEmUtc = DateTime.UtcNow };
        db.FormasPagamento.Add(forma);
        try { await EscritaAsync(() => db.SaveChangesAsync(ct)); }
        catch { db.Entry(forma).State = EntityState.Detached; throw; }
        return new(forma.Id, forma.Nome, forma.Icone, forma.Cor);
    }

    public async Task<FormaPagamentoResposta> AtualizarFormaAsync(Guid id, string? nome, string? icone, string? cor,
        CancellationToken ct = default)
    {
        var normalized = ValidarForma(nome, icone, cor);
        if (!await db.FormasPagamento.AnyAsync(x => x.Id == id, ct))
            throw new TarifasException(404, "Forma de pagamento não encontrada.");
        if (await db.FormasPagamento.AnyAsync(x => x.Id != id && x.NomeNormalizado == normalized.Chave, ct))
            throw new TarifasException(409, "Forma de pagamento já cadastrada.");
        var affected = await EscritaAsync(() => db.FormasPagamento.Where(x => x.Id == id).ExecuteUpdateAsync(setters => setters
            .SetProperty(x => x.Nome, normalized.Nome).SetProperty(x => x.NomeNormalizado, normalized.Chave)
            .SetProperty(x => x.Icone, icone).SetProperty(x => x.Cor, cor), ct));
        if (affected == 0) throw new TarifasException(404, "Forma de pagamento não encontrada.");
        return new(id, normalized.Nome, icone, cor);
    }

    private static (string Nome, string Chave) ValidarForma(string? nome, string? icone, string? cor)
    {
        if (!RegrasTarifarias.IconeValido(icone))
            throw new TarifasException(400, "Icone deve pertencer ao catálogo de formas de pagamento.");
        if (!RegrasTarifarias.CorValida(cor))
            throw new TarifasException(400, "Cor deve ser hexadecimal no formato #RRGGBB.");
        try { return RegrasTarifarias.NormalizarNome(nome); }
        catch (ArgumentException) { throw new TarifasException(400, "Nome inválido; use de 1 a 100 caracteres."); }
    }

    public async Task VincularAsync(Guid? modalId, Guid? linhaId, Guid formaId, bool remover, CancellationToken ct = default)
    {
        await ValidarEscopoAsync(modalId, linhaId, ct);
        if (!await db.FormasPagamento.AnyAsync(x => x.Id == formaId, ct))
            throw new TarifasException(404, "Forma de pagamento não encontrada.");
        if (remover)
            await db.FormasPagamentoVinculos.Where(x => x.FormaPagamentoId == formaId
                && (linhaId != null ? x.LinhaId == linhaId : x.ModalId == modalId)).ExecuteDeleteAsync(ct);
        else await EscritaAsync(() => store.VincularAsync(modalId, linhaId, formaId, ct));
    }

    // Limites do lote: selecao da tela, nao a rede inteira de uma vez.
    internal const int MaxLinhasLote = 1000;
    internal const int MaxFormasLote = 32;

    // Deduplica e valida os limites antes de qualquer acesso ao banco.
    internal static (Guid[] Linhas, Guid[] Formas) ValidarLote(
        IReadOnlyCollection<Guid>? linhaIds, IReadOnlyCollection<Guid>? formaIds)
    {
        var linhas = linhaIds?.Distinct().ToArray() ?? [];
        if (linhas.Length is < 1 or > MaxLinhasLote)
            throw new TarifasException(400, $"Informe de 1 a {MaxLinhasLote} linhas distintas.");
        var formas = formaIds?.Distinct().ToArray() ?? [];
        if (formas.Length is < 1 or > MaxFormasLote)
            throw new TarifasException(400, $"Informe de 1 a {MaxFormasLote} formas de pagamento distintas.");
        return (linhas, formas);
    }

    // Vincula ou desvincula todas as combinacoes linhas x formas numa
    // transacao so. Existencia de linhas e formas conferida em duas
    // consultas em lote antes de escrever: id inexistente retorna 404
    // sem escrita parcial. A escrita e uma instrucao (insert com
    // ON CONFLICT DO NOTHING ou delete por conjuntos), sem N+1, e o
    // retorno dela diz quantos pares mudaram; o resto ja estava no
    // estado pedido.
    public async Task<VinculoLoteResposta> VincularLoteAsync(
        IReadOnlyCollection<Guid>? linhaIds, IReadOnlyCollection<Guid>? formaIds,
        bool vincular, CancellationToken ct = default)
    {
        var (linhas, formas) = ValidarLote(linhaIds, formaIds);
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        if (await db.Linhas.CountAsync(x => linhas.Contains(x.Id), ct) != linhas.Length)
            throw new TarifasException(404, "Linha não encontrada.");
        if (await db.FormasPagamento.CountAsync(x => formas.Contains(x.Id), ct) != formas.Length)
            throw new TarifasException(404, "Forma de pagamento não encontrada.");
        var alterados = vincular
            ? await EscritaAsync(() => store.VincularLoteAsync(linhas, formas, ct))
            : await db.FormasPagamentoVinculos
                .Where(x => x.LinhaId != null && linhas.Contains(x.LinhaId.Value)
                    && formas.Contains(x.FormaPagamentoId))
                .ExecuteDeleteAsync(ct);
        await transacao.CommitAsync(ct);
        return new(linhas.Length, alterados, linhas.Length * formas.Length - alterados);
    }

    internal static async Task<int> EscritaAsync(Func<Task<int>> action)
    {
        try { return await action(); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "23505")
        { throw new TarifasException(409, "Registro já cadastrado."); }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        { throw new TarifasException(409, "Registro já cadastrado."); }
        catch (PostgresException ex) when (ex.SqlState == "23503")
        { throw new TarifasException(404, "Escopo ou método removido durante a operação."); }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException pg && pg.SqlState == "23503")
        { throw new TarifasException(404, "Escopo ou método removido durante a operação."); }
    }

    // Projecao da lista de excecoes antes de anexar as formas da pagina.
    internal sealed record ExcecaoProjetada(
        Guid? TarifaId, Guid LinhaId, string Codigo, string Nome,
        Guid ModalId, string Modal, decimal? Valor, string? Fonte,
        DateTime? CriadoEmUtc, DateTime? AtualizadoEmUtc, bool TemFormasProprias);
}
