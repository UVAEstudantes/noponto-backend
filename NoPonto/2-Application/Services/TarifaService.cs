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

    // Foto completa para a tela de tarifas do painel: modais, catalogo de
    // formas e linhas com excecao ou vinculo proprio, numa leitura so.
    public async Task<TarifasAdminResposta> ListarAdminAsync(CancellationToken ct = default)
    {
        var modais = await db.Modais.AsNoTracking().ToArrayAsync(ct);
        var tarifas = await db.Tarifas.AsNoTracking().ToArrayAsync(ct);
        var formas = await db.FormasPagamento.AsNoTracking().ToArrayAsync(ct);
        var vinculos = await db.FormasPagamentoVinculos.AsNoTracking()
            .Include(x => x.FormaPagamento).ToArrayAsync(ct);
        var linhasComExcecao = tarifas.Where(x => x.LinhaId is not null).Select(x => x.LinhaId!.Value)
            .Concat(vinculos.Where(x => x.LinhaId is not null).Select(x => x.LinhaId!.Value))
            .Distinct().ToArray();
        var linhas = linhasComExcecao.Length == 0
            ? []
            : await db.Linhas.AsNoTracking().Where(x => linhasComExcecao.Contains(x.Id)).ToArrayAsync(ct);
        return MontarAdmin(modais, tarifas, formas, vinculos, linhas);
    }

    internal static TarifasAdminResposta MontarAdmin(
        IReadOnlyList<Modal> modais, IReadOnlyList<Tarifa> tarifas,
        IReadOnlyList<FormaPagamento> formas, IReadOnlyList<FormaPagamentoVinculo> vinculos,
        IReadOnlyList<Linha> linhas)
    {
        static TarifaAdminResposta? TarifaDe(Tarifa? tarifa) => tarifa is null
            ? null
            : new(tarifa.Valor, tarifa.Fonte, tarifa.AtualizadoEmUtc);
        static FormaPagamentoResposta FormaDe(FormaPagamento forma) =>
            new(forma.Id, forma.Nome, forma.Icone, forma.Cor);
        IReadOnlyList<FormaPagamentoResposta> FormasDoEscopo(Guid? modalId, Guid? linhaId) => vinculos
            .Where(x => linhaId is not null ? x.LinhaId == linhaId : x.ModalId == modalId)
            .Select(x => x.FormaPagamento)
            .OrderBy(x => x.NomeNormalizado, StringComparer.Ordinal).ThenBy(x => x.Id)
            .Select(FormaDe).ToArray();

        var nomeModal = modais.ToDictionary(x => x.Id, x => x.Nome);
        return new(
            modais.OrderBy(x => x.Nome, StringComparer.OrdinalIgnoreCase).ThenBy(x => x.Id)
                .Select(modal => new ModalTarifaAdminResposta(modal.Id, modal.Nome,
                    TarifaDe(tarifas.FirstOrDefault(x => x.ModalId == modal.Id)),
                    FormasDoEscopo(modal.Id, null))).ToArray(),
            formas.OrderBy(x => x.NomeNormalizado, StringComparer.Ordinal).ThenBy(x => x.Id)
                .Select(FormaDe).ToArray(),
            linhas.OrderBy(x => x.Codigo, StringComparer.Ordinal).ThenBy(x => x.Id)
                .Select(linha => new LinhaTarifaAdminResposta(linha.Id, linha.Codigo, linha.Nome,
                    linha.ModalId, nomeModal.GetValueOrDefault(linha.ModalId, ""),
                    TarifaDe(tarifas.FirstOrDefault(x => x.LinhaId == linha.Id)),
                    FormasDoEscopo(null, linha.Id))).ToArray());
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
            .Select(x => new { x.Id, x.Codigo, x.Nome, x.ModalId })
            .ToArrayAsync(ct);
        if (linhas.Length == 0) return [];
        var modalIds = linhas.Select(x => x.ModalId).Distinct().ToArray();
        var modais = await db.Modais.AsNoTracking().Where(x => modalIds.Contains(x.Id))
            .ToDictionaryAsync(x => x.Id, x => x.Nome, ct);
        return linhas.Select(x => new LinhaBuscaAdminResposta(x.Id, x.Codigo, x.Nome,
            x.ModalId, modais.GetValueOrDefault(x.ModalId, ""))).ToArray();
    }

    // Excecoes de tarifa por linha, paginadas, para a tela do painel nao
    // baixar a foto agregada inteira so para listar excecoes. Ordenacao
    // declarativa com allowlist: atualizadoEmUtc, codigo, valor, nome.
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
        if (!string.IsNullOrEmpty(fonteFiltro) && fonteFiltro is not ("MANUAL" or "ARCGIS_SPPO"))
            throw new TarifasException(400, "fonte deve ser MANUAL ou ARCGIS_SPPO.");

        var query = db.Tarifas.AsNoTracking().Where(x => x.LinhaId != null);
        if (modalId.HasValue) query = query.Where(x => x.Linha!.ModalId == modalId.Value);
        if (!string.IsNullOrEmpty(fonteFiltro)) query = query.Where(x => x.Fonte == fonteFiltro);
        var padrao = ConsultaAdmin.PadraoBusca(busca);
        if (padrao is not null)
            query = query.Where(x => EF.Functions.ILike(x.Linha!.Codigo, padrao, "\\")
                || EF.Functions.ILike(x.Linha!.Nome.ToLower()
                    .Replace("á", "a").Replace("à", "a").Replace("ã", "a").Replace("â", "a")
                    .Replace("é", "e").Replace("ê", "e").Replace("í", "i")
                    .Replace("ó", "o").Replace("ô", "o").Replace("õ", "o")
                    .Replace("ú", "u").Replace("ü", "u").Replace("ç", "c"), padrao, "\\"));

        var projetada = query.Select(x => new ExcecaoTarifaAdminResposta(
            x.Id, x.LinhaId!.Value, x.Linha!.Codigo, x.Linha.Nome,
            x.Linha.ModalId, x.Linha.Modal.Nome, x.Valor, x.Fonte,
            x.CriadoEmUtc, x.AtualizadoEmUtc,
            db.FormasPagamentoVinculos.Any(v => v.LinhaId == x.LinhaId)));
        var seletores = new Dictionary<string, Expression<Func<ExcecaoTarifaAdminResposta, object>>>
        {
            ["atualizadoEmUtc"] = x => x.AtualizadoEmUtc,
            ["codigo"] = x => x.Codigo,
            ["valor"] = x => x.Valor,
            ["nome"] = x => x.Nome
        };
        var total = await projetada.CountAsync(ct);
        var itens = await ConsultaAdmin.AplicarOrdenacao(projetada, campos, seletores, x => x.TarifaId)
            .Skip((paginacao.Pagina - 1) * paginacao.TamanhoPagina)
            .Take(paginacao.TamanhoPagina).ToListAsync(ct);
        return ConsultaAdmin.Paginar(itens, paginacao.Pagina, paginacao.TamanhoPagina, total);
    }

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
}
