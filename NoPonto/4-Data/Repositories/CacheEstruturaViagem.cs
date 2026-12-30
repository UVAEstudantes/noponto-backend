using NoPonto.Application.GPS;

namespace NoPonto.Data.Repositories;

/// <summary>
/// Cache em memória por PadraoVersaoId. Versão de padrão é imutável
/// (edição cria versão nova), então estrutura estática e sequência de
/// ocorrências não mudam para a mesma chave. Teto de entradas com
/// expulsão FIFO para churn de versões não virar vazamento.
/// </summary>
internal sealed class CachePadraoVersao<T>(int capacidade = 2048)
{
    private readonly object _lock = new();
    private readonly Dictionary<Guid, T> _itens = [];
    private readonly Queue<Guid> _ordem = new();

    internal bool TentarObter(Guid chave, out T valor)
    {
        lock (_lock) return _itens.TryGetValue(chave, out valor!);
    }

    internal void Guardar(Guid chave, T valor)
    {
        lock (_lock)
        {
            if (!_itens.ContainsKey(chave)) _ordem.Enqueue(chave);
            _itens[chave] = valor;
            while (_itens.Count > capacidade && _ordem.Count > 0)
                _itens.Remove(_ordem.Dequeue());
        }
    }

    internal void Limpar()
    {
        lock (_lock) { _itens.Clear(); _ordem.Clear(); }
    }
}

/// <summary>
/// Transição de paradas calculada em memória sobre a sequência cacheada.
/// Replica exatamente a semântica do SQL de OcorrenciaParadaRepository:
/// mesma validação, mesmas incorporadas, mesmo cursor, próxima e terminal.
/// </summary>
internal static class TransicaoParadasMemoria
{
    internal static TransicaoParadas Calcular(IReadOnlyList<OcorrenciaParada> sequencia,
        double anterior, double atual, Guid ultimaId, int ultimaOrdem, bool baseline,
        bool circular, int volta)
    {
        // sequencia vem ordenada por Ordem, Id (mesma janela do SQL).
        for (var i = 0; i < sequencia.Count; i++)
        {
            var o = sequencia[i];
            if (o.Ordem <= 0 || o.Id == Guid.Empty
                || !(o.PosicaoLinha >= 0 && o.PosicaoLinha <= 1)
                || (i > 0 && (o.Ordem == sequencia[i - 1].Ordem
                    || o.PosicaoLinha < sequencia[i - 1].PosicaoLinha)))
                return new(ViagemObservadaStatus.InvalidSequence, ultimaId, ultimaOrdem, []);
        }
        if (!baseline && ultimaId != Guid.Empty
            && sequencia.All(o => o.Id != ultimaId))
            return new(ViagemObservadaStatus.OccurrenceNotFromItinerary, ultimaId, ultimaOrdem, []);
        if (!baseline && ((ultimaOrdem == 0) != (ultimaId == Guid.Empty)
            || (ultimaOrdem > 0 && sequencia.All(o => o.Id != ultimaId || o.Ordem != ultimaOrdem))))
            return new(ViagemObservadaStatus.InvalidSequence, ultimaId, ultimaOrdem, []);

        var incorporadas = sequencia.Where(o =>
            (baseline && o.PosicaoLinha <= anterior)
            || (!baseline && atual >= anterior && o.Ordem > ultimaOrdem
                && o.PosicaoLinha > anterior && o.PosicaoLinha <= atual)
            || (!baseline && circular && atual < anterior
                && (o.PosicaoLinha > anterior || o.PosicaoLinha <= atual))).ToList();

        var cursor = !baseline && circular && atual < anterior
            ? incorporadas.Where(o => o.PosicaoLinha <= atual)
                .Select(o => o.Ordem).DefaultIfEmpty(0).Max()
            : baseline
                ? incorporadas.Select(o => o.Ordem).DefaultIfEmpty(0).Max()
                : Math.Max(ultimaOrdem,
                    incorporadas.Select(o => o.Ordem).DefaultIfEmpty(0).Max());

        var cursorOcorrencia = sequencia.FirstOrDefault(o => o.Ordem == cursor);
        var id = baseline ? Guid.Empty : ultimaId;
        var ordem = baseline ? 0 : ultimaOrdem;
        if (cursorOcorrencia is not null) { id = cursorOcorrencia.Id; ordem = cursorOcorrencia.Ordem; }

        var proxima = sequencia.Where(o => o.Ordem > cursor).OrderBy(o => o.Ordem)
            .FirstOrDefault()
            ?? (circular && sequencia.All(o => o.Ordem <= cursor)
                ? sequencia.OrderBy(o => o.Ordem).FirstOrDefault() : null);
        var terminal = sequencia.OrderByDescending(o => o.Ordem).FirstOrDefault();

        var houveWrap = !baseline && circular && atual < anterior;
        var crossed = baseline
            ? new List<OcorrenciaParada>()
            : houveWrap
                ? incorporadas
                    .OrderByDescending(x => x.PosicaoLinha > anterior)
                    .ThenBy(x => x.Ordem)
                    .Select(x => x with { Volta = x.PosicaoLinha > anterior ? volta : volta + 1 })
                    .ToList()
                : incorporadas.Select(x => x with { Volta = volta }).ToList();

        return new(ViagemObservadaStatus.Updated, id, ordem, crossed, proxima, terminal,
            volta + (houveWrap ? 1 : 0), houveWrap);
    }
}
