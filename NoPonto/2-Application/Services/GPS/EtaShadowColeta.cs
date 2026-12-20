namespace NoPonto.Application.GPS;

// Parada servida por uma linha, para a coleta automatica escolher o que
// consultar em cada ciclo.
public sealed record EtaShadowParadaCatalogo(string CodigoLinha, Guid ParadaId);

// Escolha deterministica das paradas de cada ciclo da coleta automatica.
// As linhas sempre amostradas entram em rotacao, uma parada por linha e
// ciclo, com a parada avancando a cada visita para cobrir o itinerario
// inteiro ao longo do tempo. O restante do orcamento vai para paradas das
// demais linhas, tambem em rotacao; a captura continua filtrando os
// veiculos pela amostra deterministica. Veiculos a caminho da parada
// consultada estao espalhados pelo trajeto, entao uma consulta ja rende
// previsoes em horizontes variados.
public static class EtaShadowColetaSeletor
{
    public static IReadOnlyList<Guid> Selecionar(
        IReadOnlyList<EtaShadowParadaCatalogo> catalogo,
        IReadOnlyList<string> linhasAmostradas, long ciclo, int maxParadas,
        bool incluirOutrasLinhas)
    {
        if (maxParadas <= 0 || catalogo.Count == 0) return [];
        var amostradas = new HashSet<string>(linhasAmostradas, StringComparer.OrdinalIgnoreCase);
        var porLinha = catalogo
            .GroupBy(p => p.CodigoLinha, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key,
                g => g.Select(p => p.ParadaId).Distinct()
                    .OrderBy(id => id.ToString(), StringComparer.Ordinal).ToArray(),
                StringComparer.OrdinalIgnoreCase);
        var linhasPresentes = linhasAmostradas
            .Where(porLinha.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var outras = incluirOutrasLinhas
            ? catalogo.Where(p => !amostradas.Contains(p.CodigoLinha))
                .OrderBy(p => p.CodigoLinha, StringComparer.OrdinalIgnoreCase)
                .ThenBy(p => p.ParadaId.ToString(), StringComparer.Ordinal)
                .Select(p => p.ParadaId).Distinct().ToArray()
            : [];

        // Reserva uma fatia pequena do orcamento para as demais linhas sem
        // tirar o foco das sempre amostradas.
        var orcamentoOutras = outras.Length == 0 ? 0
            : Math.Min(outras.Length, Math.Max(1, maxParadas / 4));
        var orcamentoAmostradas = Math.Min(maxParadas - orcamentoOutras,
            linhasPresentes.Sum(linha => porLinha[linha].Length));

        var selecionadas = new List<Guid>();
        var vistas = new HashSet<Guid>();
        void Adicionar(Guid paradaId)
        {
            if (vistas.Add(paradaId)) selecionadas.Add(paradaId);
        }

        if (linhasPresentes.Length > 0)
        {
            var inicio = (int)(Math.Abs(ciclo) % linhasPresentes.Length);
            // Rodadas seguintes so entram quando o orcamento passa do numero
            // de linhas, pegando uma segunda parada de cada uma.
            for (var rodada = 0; selecionadas.Count < orcamentoAmostradas; rodada++)
            {
                var avancou = false;
                for (var i = 0; i < linhasPresentes.Length
                     && selecionadas.Count < orcamentoAmostradas; i++)
                {
                    var posicao = (inicio + i) % linhasPresentes.Length;
                    var paradas = porLinha[linhasPresentes[posicao]];
                    var indice = (int)((Math.Abs(ciclo) * 7 + posicao * 13L
                        + rodada * 29L) % paradas.Length);
                    var antes = selecionadas.Count;
                    Adicionar(paradas[indice]);
                    avancou |= selecionadas.Count > antes;
                }
                if (!avancou) break;
            }
        }

        if (outras.Length > 0 && selecionadas.Count < maxParadas)
        {
            var restantes = maxParadas - selecionadas.Count;
            var passo = Math.Max(1, outras.Length / restantes);
            var inicio = (int)(Math.Abs(ciclo) * restantes % outras.Length);
            for (var i = 0; i < outras.Length && selecionadas.Count < maxParadas; i++)
                Adicionar(outras[(inicio + i * passo) % outras.Length]);
        }

        return selecionadas;
    }
}
