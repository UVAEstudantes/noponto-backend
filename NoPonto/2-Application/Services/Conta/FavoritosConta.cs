using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Conta;

public sealed record FavoritoValidado(
    string LinhaId, string? Codigo, string? Nome, string Modal,
    string? ModalId, DateTimeOffset AdicionadaEm);

public sealed record PlanoFavoritos(
    bool Conflito,
    long Versao,
    IReadOnlyList<ContaFavorito> Novos,
    IReadOnlyList<FavoritoContaDto> Favoritos);

// Sincronizacao dos favoritos sem tocar no banco: valida a lista que
// veio do app e planeja a mudanca sobre as linhas existentes,
// incluindo lapides. A versao da lista e o maximo da Versao das
// linhas; PUT carimba so as linhas alteradas com versaoAtual + 1.
public static class FavoritosConta
{
    public const int Maximo = 200;

    private static readonly HashSet<string> Modais =
        ["onibus", "brt", "vlt", "trem", "metro", "barca"];

    public static IReadOnlyList<string> Validar(
        IReadOnlyList<FavoritoContaDto>? favoritos,
        DateTimeOffset agora,
        out IReadOnlyList<FavoritoValidado> validados)
    {
        validados = [];
        if (favoritos is null)
            return ["Lista de favoritos e obrigatoria."];
        if (favoritos.Count > Maximo)
            return [$"Favoritos demais: o maximo e {Maximo}."];

        var erros = new List<string>();
        var lista = new List<FavoritoValidado>();
        var vistos = new HashSet<string>();
        foreach (var favorito in favoritos)
        {
            var linhaId = (favorito.LinhaId ?? "").Trim();
            var codigo = Limpar(favorito.Codigo);
            var nome = Limpar(favorito.Nome);
            var modal = (favorito.Modal ?? "").Trim().ToLowerInvariant();
            var modalId = Limpar(favorito.ModalId);
            if (linhaId.Length is 0 or > 120 || linhaId.Any(char.IsControl))
                erros.Add("Favorito com linhaId invalido.");
            else if (codigo is { Length: > 40 })
                erros.Add("Favorito com codigo longo demais.");
            else if (nome is { Length: > 200 })
                erros.Add("Favorito com nome longo demais.");
            else if (!Modais.Contains(modal))
                erros.Add("Favorito com modal invalido.");
            else if (modalId is { Length: > 80 })
                erros.Add("Favorito com modalId longo demais.");
            else if (vistos.Add(linhaId))
            {
                // AdicionadaEm no futuro ou lixo vira agora: relogio do
                // aparelho nao pode ressuscitar favorito removido.
                var adicionadaEm = favorito.AdicionadaEm is { } quando &&
                                   quando <= agora && quando.Year >= 2000
                    ? quando
                    : agora;
                lista.Add(new FavoritoValidado(
                    linhaId, codigo, nome, modal, modalId, adicionadaEm));
            }
        }
        if (erros.Count == 0) validados = lista;
        return erros;
    }

    public static PlanoFavoritos Planejar(
        IReadOnlyList<ContaFavorito> existentes,
        IReadOnlyList<FavoritoValidado> entrada,
        bool unir,
        long versaoBase,
        Guid contaId,
        DateTimeOffset agora)
    {
        var versaoAtual = existentes.Count == 0
            ? 0
            : existentes.Max(f => f.Versao);
        if (!unir && versaoBase != versaoAtual)
            return new PlanoFavoritos(
                true, versaoAtual, [], Ativos(existentes));

        var porAlvo = existentes.ToDictionary(f => f.AlvoId);
        var novaVersao = versaoAtual + 1;
        var novos = new List<ContaFavorito>();
        var finais = new List<ContaFavorito>();
        var mudou = false;

        // Lista final: a entrada na ordem dela; no unir, os ativos do
        // servidor que nao vieram entram depois, na ordem deles.
        // Lapide mais nova que a adicao local nao ressuscita.
        var ordemFinal = new List<(FavoritoValidado? Entrada, ContaFavorito? Linha)>();
        foreach (var item in entrada)
        {
            porAlvo.TryGetValue(item.LinhaId, out var linha);
            if (unir && linha is { ApagadoEm: { } removidoEm } &&
                removidoEm > item.AdicionadaEm)
                continue;
            ordemFinal.Add((item, linha));
        }
        if (unir)
        {
            var naEntrada = entrada.Select(i => i.LinhaId).ToHashSet();
            foreach (var linha in existentes
                         .Where(f => f.ApagadoEm is null &&
                                     !naEntrada.Contains(f.AlvoId))
                         .OrderBy(f => f.Ordem).ThenBy(f => f.CriadoEm))
                ordemFinal.Add((null, linha));
        }

        for (var i = 0; i < ordemFinal.Count; i++)
        {
            var (item, linha) = ordemFinal[i];
            if (linha is null)
            {
                linha = new ContaFavorito
                {
                    Id = Guid.NewGuid(),
                    ContaId = contaId,
                    TipoAlvo = "linha",
                    AlvoId = item!.LinhaId,
                    Codigo = item.Codigo,
                    Nome = item.Nome,
                    Modal = item.Modal,
                    ModalId = item.ModalId,
                    Ordem = i,
                    Versao = novaVersao,
                    CriadoEm = item.AdicionadaEm,
                    AtualizadoEm = agora,
                };
                novos.Add(linha);
                mudou = true;
            }
            else if (item is not null)
            {
                var ressuscita = linha.ApagadoEm is not null;
                if (ressuscita || linha.Codigo != item.Codigo ||
                    linha.Nome != item.Nome || linha.Modal != item.Modal ||
                    linha.ModalId != item.ModalId || linha.Ordem != i)
                {
                    linha.Codigo = item.Codigo;
                    linha.Nome = item.Nome;
                    linha.Modal = item.Modal;
                    linha.ModalId = item.ModalId;
                    linha.Ordem = i;
                    linha.ApagadoEm = null;
                    if (ressuscita) linha.CriadoEm = item.AdicionadaEm;
                    linha.AtualizadoEm = agora;
                    linha.Versao = novaVersao;
                    mudou = true;
                }
            }
            else if (linha.Ordem != i)
            {
                linha.Ordem = i;
                linha.AtualizadoEm = agora;
                linha.Versao = novaVersao;
                mudou = true;
            }
            finais.Add(linha);
        }

        if (!unir)
        {
            var finaisIds = finais.Select(f => f.AlvoId).ToHashSet();
            foreach (var linha in existentes.Where(
                         f => f.ApagadoEm is null &&
                              !finaisIds.Contains(f.AlvoId)))
            {
                linha.ApagadoEm = agora;
                linha.AtualizadoEm = agora;
                linha.Versao = novaVersao;
                mudou = true;
            }
        }

        return new PlanoFavoritos(
            false,
            mudou ? novaVersao : versaoAtual,
            novos,
            finais.Select(ParaDto).ToList());
    }

    public static IReadOnlyList<FavoritoContaDto> Ativos(
        IReadOnlyList<ContaFavorito> existentes) =>
        existentes
            .Where(f => f.ApagadoEm is null)
            .OrderBy(f => f.Ordem).ThenBy(f => f.CriadoEm)
            .Select(ParaDto)
            .ToList();

    public static FavoritoContaDto ParaDto(ContaFavorito favorito) => new(
        favorito.AlvoId, favorito.Codigo, favorito.Nome, favorito.Modal,
        favorito.ModalId, favorito.CriadoEm);

    private static string? Limpar(string? texto)
    {
        var limpo = (texto ?? "").Trim();
        return limpo.Length == 0 ? null : limpo;
    }
}
