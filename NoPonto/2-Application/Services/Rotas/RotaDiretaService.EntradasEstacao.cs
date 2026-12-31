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
//
// Entrada e do modal: subway_entrance e porta do metro, e
// quem desce do trem nao pode sair por ela sem pagar o metro
// (Sao Cristovao Acesso C e do metro; o trem sai pela
// passarela). Entrada de outro modal nunca entra.
public sealed partial class RotaDiretaService
{
    // Modal null e entrada generica (entrance nomeado sem
    // dono claro); "metro"/"trem" so serve aquele modal.
    internal sealed record EntradaEstacao(
        string Nome, double Latitude, double Longitude,
        string? Modal = null);

    // Entrada precisa estar perto da estacao para ser dela:
    // alem disso e entrada de outro lugar.
    internal const double RaioEntradaEstacaoMetros = 600;

    // Acessos conhecidos que a base de POIs pode nao ter com
    // nome de acesso, um por modal. Sao Cristovao: Acesso C
    // vem do OSM (node railway=subway_entrance) e e porta do
    // metro; o trem sai pela passarela footway que cruza a
    // via e desce na Av. Maracana, caminho da Veiga. Quem
    // desce do trem nao usa o Acesso C sem pagar o metro.
    private static readonly (string Estacao, EntradaEstacao Entrada)[]
        EntradasCuradas =
        [
            ("sao cristovao", new EntradaEstacao(
                "Acesso C da estação São Cristóvão",
                -22.910394, -43.220010, "metro")),
            ("sao cristovao", new EntradaEstacao(
                "passarela da estação São Cristóvão",
                -22.910646, -43.221808, "trem"))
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
        var nome = BuscaLugaresService.Normalizar(lugar.Nome);
        // Lugar salvo como "UVA" e o mesmo campus: sem o nome
        // inteiro a entrada curada nao entrava e a caminhada
        // final caia na reta ate o meio do campus.
        if ((nome.Contains("veiga de almeida")
                || nome.Split(' ').Contains("uva"))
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
        string nomeParada, string modalNome, double latitudeParada,
        double longitudeParada, double latitudeOutro,
        double longitudeOutro,
        IReadOnlyList<EntradaEstacao> candidatas)
    {
        var nomeNormalizado = BuscaLugaresService.Normalizar(nomeParada);
        var modal = ModalChave(modalNome);
        var todas = candidatas
            .Where(x => x.Modal is null || x.Modal == modal)
            .Concat(EntradasCuradas
                .Where(x => nomeNormalizado.Contains(x.Estacao)
                    && x.Entrada.Modal == modal)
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
            return (await db.Pois.AsNoTracking()
                .Where(x => x.StatusCuradoria
                        == StatusCuradoriaPoi.Ativo
                    && x.Localizacao.Y >= sul
                    && x.Localizacao.Y <= norte
                    && x.Localizacao.X >= oeste
                    && x.Localizacao.X <= leste
                    && (EF.Functions.ILike(x.Nome, "%acesso%")
                        || EF.Functions.ILike(x.Nome, "%entrada%")))
                .Take(200)
                .Select(x => new
                {
                    x.Nome, x.Categoria,
                    Latitude = x.Localizacao.Y,
                    Longitude = x.Localizacao.X
                })
                .ToListAsync(ct))
                .Select(x => new EntradaEstacao(
                    x.Nome, x.Latitude, x.Longitude,
                    ModalDaEntradaPoi(x.Nome, x.Categoria)))
                .ToList();
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            // Sem leitura de entradas a caminhada usa o ponto
            // da parada, como antes; busca nao quebra por isso.
            return [];
        }
    }

    // Dono da entrada importada: subway_entrance vira POI de
    // categoria "Entrada do Metro" e so serve o metro; nome
    // ou categoria de trem/supervia so serve o trem. O resto
    // e entrance generico, sem dono claro.
    internal static string? ModalDaEntradaPoi(
        string nome, string? categoria)
    {
        var texto = BuscaLugaresService.Normalizar(
            $"{nome} {categoria}");
        if (texto.Contains("metro")) return "metro";
        if (texto.Contains("trem") || texto.Contains("supervia"))
            return "trem";
        return null;
    }

    private static bool ModalDeEstacao(string modalNome) =>
        ModalChave(modalNome) is "metro" or "trem";
}
