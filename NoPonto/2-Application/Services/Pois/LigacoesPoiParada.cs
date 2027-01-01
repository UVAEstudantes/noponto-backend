using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Pois;

// Ligacao POI -> paradas proximas pelo raio da categoria, em
// PostGIS. Recalcula a tabela inteira: lote de POIs, edicao no
// painel e importacao de estrutura com paradas novas (VLT/metro
// curado) chamam daqui, porque parada nova sem recalculo fica sem
// ligacao nenhuma. Versao nova de padrao nao exige religar, porque
// a leitura casa pela ocorrencia da parada na versao pedida.
//
// O cast ::geography nos dois lados do join derrotava os
// indices GiST de geometry de Pois.Localizacao e
// Paradas.Localizacao: cada POI era comparado com todas as
// paradas em distancia esferoide e o aplicar do lote estourava
// o timeout do proxy. Agora um pre-filtro em geometry (graus)
// usa o GiST das paradas para achar as candidatas de cada POI
// e so nelas roda a confirmacao exata em geography, com o
// mesmo ST_DWithin de antes: o resultado nao muda.
//
// Margem do pre-filtro: 1 grau de longitude vale
// 111320*cos(latitude) metros, cerca de 102500 m no Rio
// (latitude -22,9), e 1 grau de latitude vale cerca de
// 110600 m. Dividir o raio por 90000 gera um raio em graus
// maior que o necessario nos dois eixos, com folga de sobra
// para latitude ate uns 35 graus: nenhuma parada dentro do
// raio em metros fica fora do pre-filtro.
public static class LigacoesPoiParada
{
    internal const double MetrosPorGrauPreFiltro = 90_000;

    internal static string Sql()
    {
        var raios = string.Join("\n", CategoriasPoi.Todas.Select(x =>
            $"WHEN '{x.Categoria}' THEN {x.RaioMetros.ToString(CultureInfo.InvariantCulture)}"));
        var metrosPorGrau = MetrosPorGrauPreFiltro
            .ToString(CultureInfo.InvariantCulture);
        // SQL montado so com as constantes de categoria/raio acima,
        // sem nenhum valor vindo do lote ou da requisicao.
        return $"""
            DELETE FROM "PoiParadas";
            INSERT INTO "PoiParadas"
                ("Id", "PoiId", "ParadaId", "DistanciaMetros", "DistanciaAPeMetros",
                 "CreatedAt", "UpdatedAt", "Ativo")
            SELECT gen_random_uuid(), p."Id", s."Id",
                   ST_Distance(p."Localizacao"::geography, s."Localizacao"::geography),
                   NULL, now(), now(), true
            FROM (
                SELECT "Id", "Localizacao",
                       CASE "Categoria" {raios} ELSE 300 END AS "RaioMetros"
                FROM "Pois"
                WHERE "StatusCuradoria" <> 'OCULTO' AND "Ativo"
            ) p
            JOIN LATERAL (
                SELECT s."Id", s."Localizacao"
                FROM "Paradas" s
                WHERE s."Ativo"
                  AND s."Localizacao" && ST_Expand(
                        p."Localizacao", p."RaioMetros" / {metrosPorGrau}.0)
                  AND ST_DWithin(p."Localizacao", s."Localizacao",
                        p."RaioMetros" / {metrosPorGrau}.0)
                  AND ST_DWithin(p."Localizacao"::geography,
                        s."Localizacao"::geography, p."RaioMetros")
            ) s ON true;
            """;
    }

    internal static string SqlParadas()
    {
        var raios = string.Join("\n", CategoriasPoi.Todas.Select(x =>
            $"WHEN '{x.Categoria}' THEN {x.RaioMetros.ToString(CultureInfo.InvariantCulture)}"));
        var metrosPorGrau = MetrosPorGrauPreFiltro
            .ToString(CultureInfo.InvariantCulture);
        // Mesmo criterio de Sql(), restrito as paradas do parametro {0}.
        // Raw string com $$ para o {0} do parametro conviver com as
        // interpolacoes {{raios}} e {{metrosPorGrau}}.
        return $$"""
            DELETE FROM "PoiParadas" WHERE "ParadaId" = ANY({0});
            INSERT INTO "PoiParadas"
                ("Id", "PoiId", "ParadaId", "DistanciaMetros", "DistanciaAPeMetros",
                 "CreatedAt", "UpdatedAt", "Ativo")
            SELECT gen_random_uuid(), p."Id", s."Id",
                   ST_Distance(p."Localizacao"::geography, s."Localizacao"::geography),
                   NULL, now(), now(), true
            FROM (
                SELECT "Id", "Localizacao",
                       CASE "Categoria" {{raios}} ELSE 300 END AS "RaioMetros"
                FROM "Pois"
                WHERE "StatusCuradoria" <> 'OCULTO' AND "Ativo"
            ) p
            JOIN LATERAL (
                SELECT s."Id", s."Localizacao"
                FROM "Paradas" s
                WHERE s."Id" = ANY({0})
                  AND s."Ativo"
                  AND s."Localizacao" && ST_Expand(
                        p."Localizacao", p."RaioMetros" / {{metrosPorGrau}}.0)
                  AND ST_DWithin(p."Localizacao", s."Localizacao",
                        p."RaioMetros" / {{metrosPorGrau}}.0)
                  AND ST_DWithin(p."Localizacao"::geography,
                        s."Localizacao"::geography, p."RaioMetros")
            ) s ON true;
            """;
    }

    // Variante escopada para importacao de poucas rotas: apaga e religa
    // somente as paradas informadas, sem reconstruir PoiParadas inteira.
    // Roda dentro da transacao de quem chama, como RecalcularAsync.
    public static async Task<int> RecalcularParadasAsync(
        TransporteDbContext db, IReadOnlyCollection<Guid> paradaIds, CancellationToken ct = default)
    {
        var ids = paradaIds.Distinct().ToArray();
        if (ids.Length == 0) return 0;
#pragma warning disable EF1002
        await db.Database.ExecuteSqlRawAsync(SqlParadas(), [ids], ct);
#pragma warning restore EF1002
        return await db.PoiParadas.CountAsync(x => ids.Contains(x.ParadaId), ct);
    }

    // Roda dentro da transacao de quem chama: quem grava POI ou
    // parada nova salva antes, recalcula e so depois confirma, para
    // estrutura e ligacao entrarem juntas ou nao entrarem.
    public static async Task<int> RecalcularAsync(
        TransporteDbContext db, CancellationToken ct = default)
    {
#pragma warning disable EF1002
        await db.Database.ExecuteSqlRawAsync(Sql(), ct);
#pragma warning restore EF1002
        return await db.PoiParadas.CountAsync(ct);
    }
}
