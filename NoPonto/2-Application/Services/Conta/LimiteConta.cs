namespace NoPonto.Application.Conta;

// Limite de tentativas da conta em memoria do processo. O IP real nao
// chega pelo tunel, entao a trava principal e nick + instalacao +
// teto global, aplicada antes do hash de senha. Reiniciar a API zera
// os contadores; com poucos testadores isso e aceitavel e simples.
public sealed class LimiteConta(TimeProvider? clock = null)
{
    private readonly object _trava = new();
    private readonly Dictionary<string, List<DateTimeOffset>> _eventos = new();
    private TimeProvider Clock => clock ?? TimeProvider.System;

    // Registra o evento se estiver dentro do limite; devolve os
    // segundos de espera quando estourou.
    public int? Registrar(string chave, int maximo, TimeSpan janela)
    {
        lock (_trava)
        {
            var agora = Clock.GetUtcNow();
            var lista = Limpar(chave, agora - janela);
            if (lista.Count >= maximo)
                return Math.Max(1, (int)Math.Ceiling(
                    (lista[0] + janela - agora).TotalSeconds));
            lista.Add(agora);
            return null;
        }
    }

    public int? Consultar(string chave, int maximo, TimeSpan janela)
    {
        lock (_trava)
        {
            var agora = Clock.GetUtcNow();
            var lista = Limpar(chave, agora - janela);
            return lista.Count >= maximo
                ? Math.Max(1, (int)Math.Ceiling(
                    (lista[0] + janela - agora).TotalSeconds))
                : null;
        }
    }

    public void LimparChave(string chave)
    {
        lock (_trava) _eventos.Remove(chave);
    }

    private List<DateTimeOffset> Limpar(string chave, DateTimeOffset corte)
    {
        if (!_eventos.TryGetValue(chave, out var lista))
            _eventos[chave] = lista = [];
        lista.RemoveAll(quando => quando <= corte);
        if (_eventos.Count > 4096)
        {
            foreach (var velha in _eventos
                         .Where(par => par.Value.Count == 0)
                         .Select(par => par.Key).ToList())
                _eventos.Remove(velha);
        }
        return lista;
    }
}
