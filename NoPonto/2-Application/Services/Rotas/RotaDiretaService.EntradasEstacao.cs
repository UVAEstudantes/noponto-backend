using Microsoft.EntityFrameworkCore;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Rotas;

// Entrada/saida de estacao como ponto da caminhada: o ponto da
// parada de trem/metro cai na plataforma, dentro da via, e o
// OSRM snapando dali sai pelo lado errado ou inventa atalho.
// Quando o OSM tem a entrada mapeada (railway=subway_entrance
// ou entrance nomeado, importados como POI "Acesso ..."), a
// caminhada comeca/termina nela, que e onde a passarela e o
// caminho interno (footway) ligam na rua. Sem entrada perto,
// fica o ponto da parada, como antes.
public sealed partial class RotaDiretaService
{
    internal sealed record EntradaEstacao(
        string Nome, double Latitude, double Longitude);

    // Entrada precisa estar perto da estacao para ser dela:
    // alem disso e entrada de outro lugar.
    internal const double RaioEntradaEstacaoMetros = 600;

    // Acessos conhecidos que a base de POIs pode nao ter com
    // nome de acesso. Sao Cristovao Acesso C vem do OSM
    // (node railway=subway_entrance "Acesso C (Estacao Sao
    // Cristovao)"); a passarela footway dele cruza a via e
    // liga na Av. Maracana, caminho da Veiga.
    private static readonly (string Estacao, EntradaEstacao Entrada)[]
        EntradasCuradas =
        [
            ("sao cristovao", new EntradaEstacao(
                "Acesso C da estação São Cristóvão",
                -22.910394, -43.220010))
        ];

    // Entrada curada de lugar: destino no meio do campus faz a
    // caminhada atravessar a quadra pelo lado oposto; a porta
    // e o ponto certo. UVA Tijuca: Rua Ibituruna, 108 (a busca
    // de lugares ja devolve assim; aqui vale tambem para quem
    // manda o ponto do POI direto no pedido de rota).
    internal static (double Latitude, double Longitude, string Nome)
        AplicarEntradaCurada(
            (double Latitude, double Longitude, string Nome) lugar)
    {
        if (BuscaLugaresService.Normalizar(lugar.Nome)
                .Contains("veiga de almeida")
            && DistanciaMetros(lugar.Latitude, lugar.Longitude,
                -22.911929, -43.221592) <= 1500)
            return (-22.911929, -43.221592, lugar.Nome);
        return lugar;
    }

    // Melhor entrada da estacao para um trecho a pe: perto da
    // parada e do lado do outro ponto do trecho. Custo soma a
    // distancia ate o outro ponto com metade da distancia ate
    // a parada, para nao trocar a plataforma por uma entrada
    // longe so porque ela aponta para o destino.
    internal static EntradaEstacao? EscolherEntrada(
        string nomeParada, double latitudeParada,
        double longitudeParada, double latitudeOutro,
        double longitudeOutro,
        IReadOnlyList<EntradaEstacao> candidatas)
    {
        var nomeNormalizado = BuscaLugaresService.Normalizar(nomeParada);
        var todas = candidatas.Concat(EntradasCuradas
            .Where(x => nomeNormalizado.Contains(x.Estacao))
            .Select(x => x.Entrada));
        return todas
            .Select(entrada => (Entrada: entrada,
                AteParada: DistanciaMetros(latitudeParada,
                    longitudeParada, entrada.Latitude,
                    entrada.Longitude),
                AteOutro: DistanciaMetros(latitudeOutro,
                    longitudeOutro, entrada.Latitude,
                    entrada.Longitude)))
            .Where(x => x.AteParada <= RaioEntradaEstacaoMetros)
            .OrderBy(x => x.AteOutro + x.AteParada * 0.5)
            .Select(x => x.Entrada)
            .FirstOrDefault();
    }

    // POIs de acesso/entrada perto das estacoes do pool, numa
    // leitura so. Nome com "acesso" ou "entrada" e o que a
    // importacao do OSM guarda de subway_entrance e entrance
    // nomeado; POI comum da estacao nao entra, ele e o centro
    // que estamos evitando.
    private async Task<List<EntradaEstacao>> EntradasDoPoolAsync(
        IReadOnlyList<ParadaProxima> estacoes, CancellationToken ct)
    {
        if (estacoes.Count == 0) return [];
        var margem = 0.007; // ~700 m
        var sul = estacoes.Min(x => x.Latitude) - margem;
        var norte = estacoes.Max(x => x.Latitude) + margem;
        var oeste = estacoes.Min(x => x.Longitude) - margem;
        var leste = estacoes.Max(x => x.Longitude) + margem;
        try
        {
            return await db.Pois.AsNoTracking()
                .Where(x => x.StatusCuradoria
                        == StatusCuradoriaPoi.Ativo
                    && x.Localizacao.Y >= sul
                    && x.Localizacao.Y <= norte
                    && x.Localizacao.X >= oeste
                    && x.Localizacao.X <= leste
                    && (EF.Functions.ILike(x.Nome, "%acesso%")
                        || EF.Functions.ILike(x.Nome, "%entrada%")))
                .Take(200)
                .Select(x => new EntradaEstacao(
                    x.Nome, x.Localizacao.Y, x.Localizacao.X))
                .ToListAsync(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Sem leitura de entradas a caminhada usa o ponto
            // da parada, como antes; busca nao quebra por isso.
            return [];
        }
    }

    private static bool ModalDeEstacao(string modalNome) =>
        ModalChave(modalNome) is "metro" or "trem";
}
