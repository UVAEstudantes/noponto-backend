using System.Globalization;
using System.Linq.Expressions;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.Simplify;
using NoPonto.Application.DTOs.Compartilhado;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Application.DTOs.Tarifas;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.AdminEstrutura;

// Erro da area admin de estrutura com status HTTP e codigo estavel
// para a tela tratar sem depender do texto da mensagem.
public sealed class AdminEstruturaException(int status, string mensagem, string? codigo = null)
    : Exception(mensagem)
{
    public int Status { get; } = status;
    public string? Codigo { get; } = codigo;
}

// Leitura e escrita de estrutura para o painel admin. Regra central:
// versao de padrao e imutavel. Editar geometria ou ocorrencias cria
// uma PadraoVersao nova e a publicacao troca VersaoAtualId com CAS;
// veiculo em viagem segue na versao antiga pela histerese existente.
// Mover o pino da parada e a unica edicao no lugar, porque nao afeta
// fracao nem matching.
public sealed partial class AdminEstruturaService(
    TransporteDbContext db, TimeProvider? clock = null)
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    private static AdminEstruturaException Erro(int status, string mensagem, string? codigo = null) =>
        new(status, mensagem, codigo);

    private static (IReadOnlyList<CampoOrdenacaoAdmin> Campos, int Pagina, int TamanhoPagina)
        Consulta(string? ordenar, string[] permitidos, string padrao,
            int? page, int? pageSize, int tamanhoPadrao)
    {
        try
        {
            var campos = ConsultaAdmin.ParseOrdenacao(ordenar, permitidos, padrao);
            var (pagina, tamanho) = ConsultaAdmin.ValidarPaginacao(page, pageSize, tamanhoPadrao);
            return (campos, pagina, tamanho);
        }
        catch (ArgumentException ex)
        {
            throw Erro(400, ex.Message, "consulta_invalida");
        }
    }

    // Cadeia de Replace sem acento, mesma da leitura estrutural publica.
    private static IQueryable<Linha> FiltrarBuscaLinha(IQueryable<Linha> query, string? busca)
    {
        var padrao = ConsultaAdmin.PadraoBusca(busca);
        if (padrao is null) return query;
        return query.Where(x => EF.Functions.ILike(x.Codigo, padrao, "\\")
            || EF.Functions.ILike(x.Nome.ToLower()
                .Replace("á", "a").Replace("à", "a").Replace("ã", "a").Replace("â", "a")
                .Replace("é", "e").Replace("ê", "e").Replace("í", "i")
                .Replace("ó", "o").Replace("ô", "o").Replace("õ", "o")
                .Replace("ú", "u").Replace("ü", "u").Replace("ç", "c"), padrao, "\\"));
    }

    public async Task<IReadOnlyList<ModalEstruturaAdminResposta>> ListarModaisAsync(
        CancellationToken ct = default) =>
        await db.Modais.AsNoTracking()
            .OrderBy(x => x.Nome).ThenBy(x => x.Id)
            .Select(x => new ModalEstruturaAdminResposta(x.Id, x.Nome, x.Linhas.Count()))
            .ToListAsync(ct);

    // Ordenacao permitida: codigo, nome, modal, qtdParadas.
    public async Task<PaginacaoRespostaDTO<LinhaEstruturaAdminResposta>> ListarLinhasAsync(
        string? busca, Guid? modalId, string? tipoRota, bool? comExcecaoTarifa,
        int? page, int? pageSize, string? ordenar, CancellationToken ct = default)
    {
        var (campos, pagina, tamanho) = Consulta(ordenar,
            ["codigo", "nome", "modal", "qtdParadas"], "codigo", page, pageSize, 50);
        var query = FiltrarBuscaLinha(db.Linhas.AsNoTracking(), busca);
        if (modalId.HasValue) query = query.Where(x => x.ModalId == modalId.Value);
        if (!string.IsNullOrWhiteSpace(tipoRota))
        {
            var filtro = tipoRota.Trim();
            query = query.Where(x => EF.Functions.ILike(x.TipoRota, filtro));
        }
        if (comExcecaoTarifa.HasValue)
            query = comExcecaoTarifa.Value
                ? query.Where(x => db.Tarifas.Any(t => t.LinhaId == x.Id))
                : query.Where(x => !db.Tarifas.Any(t => t.LinhaId == x.Id));

        var total = await query.CountAsync(ct);
        var itens = await ProjetarLinhas(OrdenarLinhas(query, campos)
            .Skip((pagina - 1) * tamanho).Take(tamanho)).ToListAsync(ct);
        itens = await ComTerminaisAsync(itens, ct);
        return ConsultaAdmin.Paginar(itens, pagina, tamanho, total);
    }

    // Ordenacao sobre a entidade, antes da projecao: ordenar pela
    // propriedade calculada do DTO (contagem em subconsulta) nao
    // traduz para SQL no EF. A chave repete a contagem.
    internal IQueryable<Linha> OrdenarLinhas(
        IQueryable<Linha> query, IReadOnlyList<CampoOrdenacaoAdmin> campos)
    {
        var seletores = new Dictionary<string, Expression<Func<Linha, object>>>
        {
            ["codigo"] = x => x.Codigo,
            ["nome"] = x => x.Nome,
            ["modal"] = x => x.Modal.Nome,
            ["qtdParadas"] = x => db.OcorrenciasParadasPadroes.Count(o =>
                o.PadraoVersao.PadraoOperacional.Sentido.LinhaId == x.Id
                && o.PadraoVersao.PadraoOperacional.VersaoAtualId == o.PadraoVersaoId)
        };
        return ConsultaAdmin.AplicarOrdenacao(query, campos, seletores, x => x.Id);
    }

    internal IQueryable<LinhaEstruturaAdminResposta> ProjetarLinhas(IQueryable<Linha> query) =>
        query.Select(x => new LinhaEstruturaAdminResposta(
            x.Id, x.Codigo, x.Nome, x.ModalId, x.Modal.Nome, x.TipoRota,
            x.Sentidos.Count(),
            db.PadroesOperacionais.Count(p => p.Sentido.LinhaId == x.Id),
            db.PadroesOperacionais.Count(p => p.Sentido.LinhaId == x.Id && p.VersaoAtualId != null),
            db.OcorrenciasParadasPadroes.Count(o =>
                o.PadraoVersao.PadraoOperacional.Sentido.LinhaId == x.Id
                && o.PadraoVersao.PadraoOperacional.VersaoAtualId == o.PadraoVersaoId),
            db.Tarifas.Any(t => t.LinhaId == x.Id),
            db.FormasPagamentoVinculos.Any(v => v.LinhaId == x.Id)));

    private async Task<List<LinhaEstruturaAdminResposta>> ComTerminaisAsync(
        List<LinhaEstruturaAdminResposta> itens, CancellationToken ct)
    {
        if (itens.Count == 0) return itens;
        var ids = itens.Select(x => x.LinhaId).ToArray();
        var pontas = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => ids.Contains(x.PadraoVersao.PadraoOperacional.Sentido.LinhaId)
                && x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId)
            .Select(x => new
            {
                LinhaId = x.PadraoVersao.PadraoOperacional.Sentido.LinhaId,
                x.PadraoVersaoId, x.Ordem, x.Parada.Nome
            }).ToListAsync(ct);
        return itens.Select(item =>
        {
            var terminais = pontas.Where(x => x.LinhaId == item.LinhaId)
                .GroupBy(x => x.PadraoVersaoId)
                .SelectMany(g => new[] { g.MinBy(x => x.Ordem)!.Nome, g.MaxBy(x => x.Ordem)!.Nome })
                .Distinct(StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
            return item with
            {
                TerminalA = terminais.ElementAtOrDefault(0),
                TerminalB = terminais.ElementAtOrDefault(1)
            };
        }).ToList();
    }

    public async Task<LinhaDetalheEstruturaAdminResposta> BuscarLinhaAsync(
        Guid linhaId, CancellationToken ct = default)
    {
        // Teste vencido sem confirmacao volta para a anterior antes
        // da leitura, sem depender do worker periodico.
        await ExpirarTestesVencidosAsync(_clock.GetUtcNow(), linhaId: linhaId, ct: ct);
        var linha = await db.Linhas.AsNoTracking().Where(x => x.Id == linhaId)
            .Select(x => new { x.Id, x.Codigo, x.Nome, x.ModalId, Modal = x.Modal.Nome, x.TipoRota, x.Consorcio })
            .SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Linha não encontrada.", "linha_nao_encontrada");

        var sentidos = await db.Sentidos.AsNoTracking().Where(x => x.LinhaId == linhaId)
            .OrderBy(x => x.Nome).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.Nome }).ToListAsync(ct);
        var padroesBrutos = await db.PadroesOperacionais.AsNoTracking()
            .Where(x => x.Sentido.LinhaId == linhaId)
            .Select(x => new { x.Id, x.SentidoId, x.Chave, x.TipoServico, x.NomePublico,
                x.VersaoAtualId, x.TesteVersaoId, x.TesteVersaoAnteriorId,
                x.TesteIniciadoEmUtc, x.TesteExpiraEmUtc })
            .ToListAsync(ct);
        var padraoIds = padroesBrutos.Select(x => x.Id).ToArray();
        var versaoAtualIds = padroesBrutos.Where(x => x.VersaoAtualId.HasValue)
            .Select(x => x.VersaoAtualId!.Value).Distinct().ToArray();
        var versoesAtuais = await db.PadroesVersoes.AsNoTracking()
                .Where(x => versaoAtualIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Numero, x.Topologia, x.ComprimentoMetros,
                    x.PublicadoEmUtc, x.MetodoConstrucao })
                .ToDictionaryAsync(x => x.Id, ct);
        var qtdVersoes = await db.PadroesVersoes.AsNoTracking()
                .Where(x => padraoIds.Contains(x.PadraoOperacionalId))
                .GroupBy(x => x.PadraoOperacionalId)
                .Select(g => new { PadraoId = g.Key, Qtd = g.Count() })
                .ToDictionaryAsync(x => x.PadraoId, x => x.Qtd, ct);
        var qtdParadas = await db.OcorrenciasParadasPadroes.AsNoTracking()
                .Where(x => versaoAtualIds.Contains(x.PadraoVersaoId))
                .GroupBy(x => x.PadraoVersaoId)
                .Select(g => new { VersaoId = g.Key, Qtd = g.Count() })
                .ToDictionaryAsync(x => x.VersaoId, x => x.Qtd, ct);
        var porSentido = padroesBrutos.GroupBy(x => x.SentidoId)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<PadraoEstruturaAdminResposta>)g
                .OrderBy(x => x.Chave, StringComparer.Ordinal).ThenBy(x => x.Id)
                .Select(x =>
                {
                    var atual = x.VersaoAtualId.HasValue
                        ? versoesAtuais.GetValueOrDefault(x.VersaoAtualId.Value) : null;
                    return new PadraoEstruturaAdminResposta(
                        x.Id, x.Chave, x.TipoServico, x.NomePublico, x.VersaoAtualId,
                        atual?.Numero, atual?.Topologia, atual?.ComprimentoMetros,
                        x.VersaoAtualId.HasValue
                            ? qtdParadas.GetValueOrDefault(x.VersaoAtualId.Value) : 0,
                        qtdVersoes.GetValueOrDefault(x.Id),
                        atual?.PublicadoEmUtc, atual?.MetodoConstrucao)
                    {
                        Teste = MontarTeste(x.TesteVersaoId, x.TesteVersaoAnteriorId,
                            x.TesteIniciadoEmUtc, x.TesteExpiraEmUtc)
                    };
                }).ToArray());

        var tarifas = await db.Tarifas.AsNoTracking()
            .Where(x => x.LinhaId == linhaId || x.ModalId == linha.ModalId).ToListAsync(ct);
        var excecao = tarifas.FirstOrDefault(x => x.LinhaId == linhaId);
        var resolvida = excecao ?? tarifas.FirstOrDefault(x => x.ModalId == linha.ModalId);
        var formas = await db.FormasPagamentoVinculos.AsNoTracking()
            .Where(x => x.LinhaId == linhaId)
            .Select(x => new { x.FormaPagamento.Id, x.FormaPagamento.Nome,
                x.FormaPagamento.NomeNormalizado, x.FormaPagamento.Icone, x.FormaPagamento.Cor })
            .ToListAsync(ct);

        return new LinhaDetalheEstruturaAdminResposta(
            linha.Id, linha.Codigo, linha.Nome, linha.ModalId, linha.Modal,
            linha.TipoRota, linha.Consorcio,
            sentidos.Select(s => new SentidoEstruturaAdminResposta(s.Id, s.Nome,
                porSentido.GetValueOrDefault(s.Id, []))).ToArray(),
            new TarifaLinhaEstruturaAdminResposta(
                excecao is null ? null
                    : new TarifaAdminResposta(excecao.Valor, excecao.Fonte, excecao.AtualizadoEmUtc),
                resolvida?.Valor,
                resolvida is null ? null : resolvida.LinhaId is null ? "MODAL" : "LINHA",
                resolvida?.Fonte,
                formas.Count > 0,
                formas.OrderBy(x => x.NomeNormalizado, StringComparer.Ordinal).ThenBy(x => x.Id)
                    .Select(x => new FormaPagamentoResposta(x.Id, x.Nome, x.Icone, x.Cor)).ToArray()));
    }

    public async Task<PadraoDetalheEstruturaAdminResposta> BuscarPadraoAsync(
        Guid padraoOperacionalId, CancellationToken ct = default)
    {
        // Teste vencido sem confirmacao volta para a anterior antes
        // da leitura, sem depender do worker periodico.
        await ExpirarTestesVencidosAsync(_clock.GetUtcNow(),
            padraoOperacionalId: padraoOperacionalId, ct: ct);
        var cabecalho = await db.PadroesOperacionais.AsNoTracking()
            .Where(x => x.Id == padraoOperacionalId)
            .Select(x => new
            {
                x.Id, x.SentidoId, Sentido = x.Sentido.Nome,
                LinhaId = x.Sentido.LinhaId, CodigoLinha = x.Sentido.Linha.Codigo,
                NomeLinha = x.Sentido.Linha.Nome, x.Sentido.Linha.ModalId,
                Modal = x.Sentido.Linha.Modal.Nome, x.Chave, x.TipoServico,
                x.NomePublico, x.VersaoAtualId, x.TesteVersaoId,
                x.TesteVersaoAnteriorId, x.TesteIniciadoEmUtc, x.TesteExpiraEmUtc
            }).SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Padrão operacional não encontrado.", "padrao_nao_encontrado");
        var versoes = await db.PadroesVersoes.AsNoTracking()
            .Where(x => x.PadraoOperacionalId == padraoOperacionalId)
            .OrderByDescending(x => x.Numero)
            .Select(x => new VersaoResumoEstruturaAdminResposta(
                x.Id, x.Numero, x.Topologia, x.ComprimentoMetros,
                db.OcorrenciasParadasPadroes.Count(o => o.PadraoVersaoId == x.Id),
                x.HashEstrutural, x.MetodoConstrucao, x.ResultadoValidacao,
                x.CriadoEmUtc, x.PublicadoEmUtc,
                cabecalho.VersaoAtualId == x.Id))
            .ToListAsync(ct);
        return new PadraoDetalheEstruturaAdminResposta(
            cabecalho.Id, cabecalho.SentidoId, cabecalho.Sentido,
            cabecalho.LinhaId, cabecalho.CodigoLinha, cabecalho.NomeLinha,
            cabecalho.ModalId, cabecalho.Modal, cabecalho.Chave, cabecalho.TipoServico,
            cabecalho.NomePublico, cabecalho.VersaoAtualId, versoes)
        {
            Teste = MontarTeste(cabecalho.TesteVersaoId, cabecalho.TesteVersaoAnteriorId,
                cabecalho.TesteIniciadoEmUtc, cabecalho.TesteExpiraEmUtc)
        };
    }

    public async Task<VersaoDetalheEstruturaAdminResposta> BuscarVersaoAsync(
        Guid versaoId, string? modo, CancellationToken ct = default)
    {
        var modoNormalizado = string.IsNullOrWhiteSpace(modo)
            ? "mapa" : modo.Trim().ToLowerInvariant();
        if (modoNormalizado is not ("mapa" or "edicao"))
            throw Erro(400, "modo deve ser mapa ou edicao.", "modo_invalido");
        var cabecalho = await db.PadroesVersoes.AsNoTracking().Where(x => x.Id == versaoId)
            .Select(x => new
            {
                x.Id, x.PadraoOperacionalId, x.PadraoOperacional.SentidoId,
                Sentido = x.PadraoOperacional.Sentido.Nome,
                LinhaId = x.PadraoOperacional.Sentido.LinhaId,
                CodigoLinha = x.PadraoOperacional.Sentido.Linha.Codigo,
                NomeLinha = x.PadraoOperacional.Sentido.Linha.Nome,
                x.Numero, x.Topologia, x.ComprimentoMetros, x.HashEstrutural,
                x.MetodoConstrucao, x.ResultadoValidacao, x.CriadoEmUtc,
                x.PublicadoEmUtc,
                EhAtual = x.PadraoOperacional.VersaoAtualId == x.Id,
                x.Geometria
            }).SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Versão não encontrada.", "versao_nao_encontrada");
        var ocorrencias = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => x.PadraoVersaoId == versaoId)
            .OrderBy(x => x.Ordem).ThenBy(x => x.Id)
            .Select(x => new OcorrenciaEstruturaAdminResposta(
                x.Id, x.Ordem, x.ParadaId, x.Parada.Codigo, x.Parada.Nome,
                x.Parada.Localizacao.Y, x.Parada.Localizacao.X,
                x.PosicaoTracado, x.DistanciaAcumuladaMetros, x.DistanciaDaLinhaMetros,
                x.Parada.TipoLocal, x.Parada.Plataforma))
            .ToListAsync(ct);
        ocorrencias = ocorrencias.Select(x => x with
        {
            Latitude = Arredondar(x.Latitude), Longitude = Arredondar(x.Longitude)
        }).ToList();

        var coordenadas = cabecalho.Geometria.Coordinates;
        var exibidas = modoNormalizado == "mapa"
            ? Simplificar(cabecalho.Geometria)
            : coordenadas;
        return new VersaoDetalheEstruturaAdminResposta(
            cabecalho.Id, cabecalho.PadraoOperacionalId, cabecalho.SentidoId,
            cabecalho.Sentido, cabecalho.LinhaId, cabecalho.CodigoLinha,
            cabecalho.NomeLinha, cabecalho.Numero, cabecalho.Topologia,
            cabecalho.ComprimentoMetros, cabecalho.HashEstrutural,
            cabecalho.MetodoConstrucao, cabecalho.ResultadoValidacao,
            cabecalho.CriadoEmUtc, cabecalho.PublicadoEmUtc, cabecalho.EhAtual,
            modoNormalizado,
            new GeometriaGeoJsonAdmin("LineString",
                exibidas.Select(c => new[] { Arredondar(c.X), Arredondar(c.Y) }).ToArray()),
            exibidas.Length, coordenadas.Length,
            new BoundsEstruturaAdminResposta(
                Arredondar(coordenadas.Min(c => c.Y)), Arredondar(coordenadas.Max(c => c.Y)),
                Arredondar(coordenadas.Min(c => c.X)), Arredondar(coordenadas.Max(c => c.X))),
            ocorrencias);
    }

    internal static double Arredondar(double valor) =>
        Math.Round(valor, 7, MidpointRounding.AwayFromZero);

    // Simplificacao so de exibicao no mapa, tolerancia de ~10 m
    // (0,00009 grau). O modo edicao devolve a geometria integral.
    internal static Coordinate[] Simplificar(LineString geometria)
    {
        if (geometria.Coordinates.Length <= 2) return geometria.Coordinates;
        var simplificada = TopologyPreservingSimplifier.Simplify(geometria, 0.00009);
        return simplificada.Coordinates.Length >= 2
            ? simplificada.Coordinates : geometria.Coordinates;
    }

    // Ordenacao permitida: nome, codigo.
    public async Task<PaginacaoRespostaDTO<ParadaEstruturaAdminResposta>> ListarParadasAsync(
        string? busca, Guid? modalId, int? page, int? pageSize, string? ordenar,
        CancellationToken ct = default)
    {
        var (campos, pagina, tamanho) = Consulta(ordenar,
            ["nome", "codigo"], "nome", page, pageSize, 50);
        var query = db.Paradas.AsNoTracking();
        var padrao = ConsultaAdmin.PadraoBusca(busca);
        if (padrao is not null)
            query = query.Where(x => EF.Functions.ILike(x.Codigo, padrao, "\\")
                || EF.Functions.ILike(x.Nome.ToLower()
                    .Replace("á", "a").Replace("à", "a").Replace("ã", "a").Replace("â", "a")
                    .Replace("é", "e").Replace("ê", "e").Replace("í", "i")
                    .Replace("ó", "o").Replace("ô", "o").Replace("õ", "o")
                    .Replace("ú", "u").Replace("ü", "u").Replace("ç", "c"), padrao, "\\"));
        if (modalId.HasValue)
        {
            // Mesmo criterio da leitura publica: modal declarado na parada
            // ou modal da linha de alguma versao atual que a usa.
            var modal = modalId.Value;
            query = query.Where(x => x.ModalId == modal
                || db.OcorrenciasParadasPadroes.Any(o => o.ParadaId == x.Id
                    && o.PadraoVersao.PadraoOperacional.VersaoAtualId == o.PadraoVersaoId
                    && o.PadraoVersao.PadraoOperacional.Sentido.Linha.ModalId == modal));
        }
        var total = await query.CountAsync(ct);
        var itens = await ProjetarParadas(OrdenarParadas(query, campos)
            .Skip((pagina - 1) * tamanho).Take(tamanho)).ToListAsync(ct);
        itens = itens.Select(x => x with
        {
            Latitude = Arredondar(x.Latitude), Longitude = Arredondar(x.Longitude)
        }).ToList();
        return ConsultaAdmin.Paginar(itens, pagina, tamanho, total);
    }

    // Ordenacao sobre a entidade, antes da projecao: mesmo ordenando
    // por coluna direta (nome/codigo), ordenar sobre o DTO projetado
    // nao traduz para SQL quando a projecao carrega subconsulta
    // (contagem distinta de padroes). Mesmo cuidado de OrdenarLinhas.
    internal IQueryable<Parada> OrdenarParadas(
        IQueryable<Parada> query, IReadOnlyList<CampoOrdenacaoAdmin> campos)
    {
        var seletores = new Dictionary<string, Expression<Func<Parada, object>>>
        {
            ["nome"] = x => x.Nome,
            ["codigo"] = x => x.Codigo
        };
        return ConsultaAdmin.AplicarOrdenacao(query, campos, seletores, x => x.Id);
    }

    internal IQueryable<ParadaEstruturaAdminResposta> ProjetarParadas(
        IQueryable<Parada> query) =>
        query.Select(x => new ParadaEstruturaAdminResposta(
            x.Id, x.Codigo, x.Nome,
            x.Localizacao.Y, x.Localizacao.X,
            x.ModalId, x.Modal != null ? x.Modal.Nome : null, x.TipoLocal,
            x.ParadaPaiId, x.Plataforma, x.Ativo,
            db.OcorrenciasParadasPadroes
                .Where(o => o.ParadaId == x.Id
                    && o.PadraoVersao.PadraoOperacional.VersaoAtualId == o.PadraoVersaoId)
                .Select(o => o.PadraoVersao.PadraoOperacionalId).Distinct().Count()));

    private sealed class ParadaProximaLinha
    {
        public Guid ParadaId { get; set; }
        public string Codigo { get; set; } = null!;
        public string Nome { get; set; } = null!;
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public Guid? ModalId { get; set; }
        public string TipoLocal { get; set; } = null!;
        public string? Plataforma { get; set; }
        public bool Ativo { get; set; }
        public double DistanciaMetros { get; set; }
    }

    public async Task<IReadOnlyList<ParadaProximaEstruturaAdminResposta>> ListarParadasProximasAsync(
        double? latitude, double? longitude, double? raioMetros, int? limite,
        CancellationToken ct = default)
    {
        ValidarCoordenadas(latitude, longitude);
        var raio = raioMetros ?? 500;
        if (raio is < 10 or > 5000)
            throw Erro(400, "raioMetros deve ficar entre 10 e 5000.", "raio_invalido");
        var teto = limite ?? 20;
        if (teto is < 1 or > 100)
            throw Erro(400, "limite deve ficar entre 1 e 100.", "limite_invalido");
        var linhas = await db.Database.SqlQueryRaw<ParadaProximaLinha>("""
            SELECT p."Id" AS "ParadaId", p."Codigo", p."Nome",
                   ST_Y(p."Localizacao") AS "Latitude",
                   ST_X(p."Localizacao") AS "Longitude",
                   p."ModalId", p."TipoLocal", p."Plataforma", p."Ativo",
                   ST_Distance(p."Localizacao"::geography,
                       ST_SetSRID(ST_MakePoint({1}, {0}), 4326)::geography) AS "DistanciaMetros"
            FROM "Paradas" p
            WHERE ST_DWithin(p."Localizacao"::geography,
                      ST_SetSRID(ST_MakePoint({1}, {0}), 4326)::geography, {2})
            ORDER BY "DistanciaMetros", p."Id"
            LIMIT {3}
            """, latitude!.Value, longitude!.Value, raio, teto).ToListAsync(ct);
        return linhas.Select(x => new ParadaProximaEstruturaAdminResposta(
            x.ParadaId, x.Codigo, x.Nome, Arredondar(x.Latitude), Arredondar(x.Longitude),
            x.ModalId, x.TipoLocal, x.Plataforma, x.Ativo,
            Math.Round(x.DistanciaMetros, 1))).ToArray();
    }

    public async Task<ParadaDetalheEstruturaAdminResposta> BuscarParadaAsync(
        Guid paradaId, CancellationToken ct = default)
    {
        var parada = await db.Paradas.AsNoTracking().Where(x => x.Id == paradaId)
            .Select(x => new
            {
                x.Id, x.Codigo, x.Nome, Latitude = x.Localizacao.Y,
                Longitude = x.Localizacao.X, x.ModalId,
                Modal = x.Modal != null ? x.Modal.Nome : null,
                x.TipoLocal, x.ParadaPaiId, x.Plataforma, x.Ativo
            }).SingleOrDefaultAsync(ct)
            ?? throw Erro(404, "Parada não encontrada.", "parada_nao_encontrada");
        return new ParadaDetalheEstruturaAdminResposta(
            parada.Id, parada.Codigo, parada.Nome,
            Arredondar(parada.Latitude), Arredondar(parada.Longitude),
            parada.ModalId, parada.Modal, parada.TipoLocal, parada.ParadaPaiId,
            parada.Plataforma, parada.Ativo, await ImpactoParadaAsync(paradaId, ct));
    }

    internal async Task<IReadOnlyList<UsoParadaEstruturaAdminResposta>> ImpactoParadaAsync(
        Guid paradaId, CancellationToken ct)
    {
        var usos = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => x.ParadaId == paradaId
                && x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId)
            .Select(x => new
            {
                LinhaId = x.PadraoVersao.PadraoOperacional.Sentido.LinhaId,
                CodigoLinha = x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
                NomeLinha = x.PadraoVersao.PadraoOperacional.Sentido.Linha.Nome,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.ModalId,
                Modal = x.PadraoVersao.PadraoOperacional.Sentido.Linha.Modal.Nome,
                x.PadraoVersao.PadraoOperacional.SentidoId,
                Sentido = x.PadraoVersao.PadraoOperacional.Sentido.Nome,
                x.PadraoVersao.PadraoOperacionalId,
                ChavePadrao = x.PadraoVersao.PadraoOperacional.Chave,
                x.PadraoVersao.PadraoOperacional.TipoServico,
                VersaoAtualId = x.PadraoVersaoId
            }).ToListAsync(ct);
        return usos.GroupBy(x => x.PadraoOperacionalId)
            .Select(g => g.First() is var u ? new UsoParadaEstruturaAdminResposta(
                u.LinhaId, u.CodigoLinha, u.NomeLinha, u.ModalId, u.Modal,
                u.SentidoId, u.Sentido, u.PadraoOperacionalId, u.ChavePadrao,
                u.TipoServico, u.VersaoAtualId, g.Count()) : null!)
            .OrderBy(x => x.CodigoLinha, StringComparer.Ordinal)
            .ThenBy(x => x.Sentido, StringComparer.Ordinal)
            .ThenBy(x => x.PadraoOperacionalId).ToArray();
    }

    // Ordenacao permitida: criadoEmUtc, acao. Padrao "-criadoEmUtc".
    public async Task<PaginacaoRespostaDTO<AuditoriaEstruturaAdminResposta>> ListarAuditoriaAsync(
        Guid? linhaId, Guid? padraoOperacionalId, Guid? paradaId,
        int? page, int? pageSize, string? ordenar, CancellationToken ct = default)
    {
        var (campos, pagina, tamanho) = Consulta(ordenar,
            ["criadoEmUtc", "acao"], "-criadoEmUtc", page, pageSize, 25);
        var query = db.AuditoriaAdminEstrutura.AsNoTracking();
        if (linhaId.HasValue) query = query.Where(x => x.LinhaId == linhaId.Value);
        if (padraoOperacionalId.HasValue)
            query = query.Where(x => x.PadraoOperacionalId == padraoOperacionalId.Value);
        if (paradaId.HasValue) query = query.Where(x => x.ParadaId == paradaId.Value);
        var seletores = new Dictionary<string, Expression<Func<AuditoriaAdminEstrutura, object>>>
        {
            ["criadoEmUtc"] = x => x.CriadoEmUtc,
            ["acao"] = x => x.Acao
        };
        var total = await query.CountAsync(ct);
        var itens = await ConsultaAdmin.AplicarOrdenacao(query, campos, seletores, x => x.Id)
            .Skip((pagina - 1) * tamanho).Take(tamanho).ToListAsync(ct);
        return ConsultaAdmin.Paginar(
            itens.Select(MontarAuditoria).ToArray(), pagina, tamanho, total);
    }

    internal static AuditoriaEstruturaAdminResposta MontarAuditoria(AuditoriaAdminEstrutura x) => new(
        x.Id, x.CriadoEmUtc, x.Ator, x.Acao, x.EntidadeTipo, x.EntidadeId,
        x.LinhaId, x.PadraoOperacionalId, x.PadraoVersaoAnteriorId,
        x.PadraoVersaoNovaId, x.ParadaId,
        ParseJson(x.Antes), ParseJson(x.Depois), x.Justificativa);

    private static JsonElement? ParseJson(string? json) => json is null
        ? null : JsonDocument.Parse(json).RootElement.Clone();

    internal static void ValidarCoordenadas(double? latitude, double? longitude)
    {
        if (latitude is null || longitude is null
            || double.IsNaN(latitude.Value) || double.IsNaN(longitude.Value)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw Erro(400,
                "latitude deve ficar entre -90 e 90 e longitude entre -180 e 180.",
                "coordenadas_invalidas");
    }

    internal static string ValidarJustificativa(string? justificativa)
    {
        var texto = justificativa?.Trim();
        if (string.IsNullOrEmpty(texto) || texto.Length < 3)
            throw Erro(400, "justificativa é obrigatória (mínimo de 3 caracteres).",
                "justificativa_obrigatoria");
        if (texto.Length > 1000)
            throw Erro(400, "justificativa deve ter no máximo 1000 caracteres.",
                "justificativa_longa");
        return texto;
    }

    internal static string ValidarAtor(string? ator) =>
        ator == AtoresAdminEstrutura.Sessao ? AtoresAdminEstrutura.Sessao
        : AtoresAdminEstrutura.Chave;

    // Distancia geodesica aproximada (haversine), suficiente para o
    // bloqueio de movimento grande do pino.
    internal static double DistanciaMetros(double lat1, double lon1, double lat2, double lon2)
    {
        const double raio = 6_371_008.8;
        var p1 = lat1 * Math.PI / 180;
        var p2 = lat2 * Math.PI / 180;
        var dp = (lat2 - lat1) * Math.PI / 180;
        var dl = (lon2 - lon1) * Math.PI / 180;
        var a = Math.Sin(dp / 2) * Math.Sin(dp / 2)
            + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
        return 2 * raio * Math.Asin(Math.Min(1, Math.Sqrt(a)));
    }

    internal static string HashCanonico(string topologia, IReadOnlyList<Coordinate> coordenadas,
        IReadOnlyList<(int Ordem, string ParadaChave, double Posicao, double Acumulada, double Lateral)> ocorrencias)
    {
        static string D(double valor) => Math.Round(valor, 6, MidpointRounding.AwayFromZero)
            .ToString("0.######", CultureInfo.InvariantCulture);
        var canonico = new StringBuilder(topologia).Append('|');
        foreach (var c in coordenadas)
            canonico.Append(D(c.X)).Append(',').Append(D(c.Y)).Append(';');
        canonico.Append('|');
        foreach (var o in ocorrencias.OrderBy(x => x.Ordem))
            canonico.Append(o.Ordem).Append(':')
                .Append(o.ParadaChave.Trim().ToUpperInvariant()).Append(':')
                .Append(D(o.Posicao)).Append(':').Append(D(o.Acumulada)).Append(':')
                .Append(D(o.Lateral)).Append(';');
        return Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(canonico.ToString()))).ToLowerInvariant();
    }

    // Diff entre a sequencia de paradas da versao anterior e a nova.
    // Ocorrencias da mesma parada casam pela ordem de aparicao, o que
    // cobre circular com parada repetida.
    internal static DiffOcorrenciasAdminResposta CalcularDiff(
        IReadOnlyList<Guid> anterior, IReadOnlyList<Guid> nova)
    {
        var incluir = new List<Guid>();
        var excluir = new List<Guid>();
        var mover = new List<Guid>();
        var mantidas = 0;
        var posicoesAnteriores = anterior
            .Select((id, indice) => (id, ordem: indice + 1))
            .GroupBy(x => x.id)
            .ToDictionary(g => g.Key, g => new Queue<int>(g.Select(x => x.ordem)));
        var casadasAnteriores = new HashSet<int>();
        for (var i = 0; i < nova.Count; i++)
        {
            var ordemNova = i + 1;
            if (posicoesAnteriores.TryGetValue(nova[i], out var fila) && fila.Count > 0)
            {
                var ordemAnterior = fila.Dequeue();
                casadasAnteriores.Add(ordemAnterior);
                if (ordemAnterior == ordemNova) mantidas++;
                else mover.Add(nova[i]);
            }
            else incluir.Add(nova[i]);
        }
        for (var i = 0; i < anterior.Count; i++)
            if (!casadasAnteriores.Contains(i + 1)) excluir.Add(anterior[i]);
        return new DiffOcorrenciasAdminResposta(incluir, excluir, mover, mantidas);
    }
}
