using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NoPonto.Application.Pois;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.EstruturaCurada;

// Snapshot curado de VLT, metrô e barcas: rede pequena, muda raramente
// e a fonte oficial não traz ordem por sentido. Importação idempotente
// por IDs determinísticos, no mesmo molde da estrutura do trem. O
// traçado das barcas vem das ways route=ferry do OpenStreetMap
// (source=GPS), simplificado e versionado no snapshot.
public sealed record EstruturaCuradaReport(int Modais, int Linhas, int Paradas, int Padroes, int Ocorrencias, int LigacoesPoiParada);

public sealed class EstruturaCuradaImportService(TransporteDbContext db)
{
    // Tarifa do snapshot e curadoria manual; o banco so aceita as
    // fontes MANUAL e ARCGIS_SPPO (CK_Tarifas_Fonte).
    internal const string FonteTarifa = "MANUAL";
    private sealed record Snapshot(string Versao, List<ModalSnap> Modais);
    // Tarifa pode ser base do modal (VLT/metrô) ou por linha (barcas,
    // onde Charitas custa mais que as demais). Linha com tarifa própria
    // não gera tarifa base do modal.
    private sealed record ModalSnap(string Modal, string TipoRota, string CodigoPrefixo, string Consorcio, decimal? Tarifa, List<LinhaSnap> Linhas, List<ParadaSnap> Paradas);
    private sealed record LinhaSnap(string Codigo, string Nome, decimal? Tarifa, List<SentidoSnap> Sentidos);
    private sealed record SentidoSnap(string Nome, List<string> Paradas, List<double[]> Geometria);
    private sealed record ParadaSnap(string Id, string Nome, double Lon, double Lat);

    private static Snapshot Load(string arquivo)
    {
        var asm = typeof(EstruturaCuradaImportService).Assembly;
        var name = asm.GetManifestResourceNames().Single(x => x.EndsWith(arquivo, StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<Snapshot>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException($"Snapshot {arquivo} vazio.");
    }

    public Task<EstruturaCuradaReport> ImportAsync(CancellationToken ct = default)
        => ImportSnapshotAsync("vlt-metro.json", ct);

    public Task<EstruturaCuradaReport> ImportBarcasAsync(CancellationToken ct = default)
        => ImportSnapshotAsync("barcas.json", ct);

    private async Task<EstruturaCuradaReport> ImportSnapshotAsync(string arquivo, CancellationToken ct)
    {
        var snap = Load(arquivo);
        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var now = DateTimeOffset.UtcNow;
        var linhas = 0; var paradasTotal = 0; var padroes = 0; var ocorrencias = 0;
        foreach (var m in snap.Modais)
        {
            var modal = await db.Modais.SingleOrDefaultAsync(x => x.Nome == m.Modal, ct);
            if (modal is null) { modal = new() { Id = Id("modal", m.Modal), Nome = m.Modal }; db.Modais.Add(modal); }

            var paradaPorId = new Dictionary<string, Parada>();
            foreach (var p in m.Paradas)
            {
                var codigo = $"{m.CodigoPrefixo}:{p.Id}";
                var parada = await db.Paradas.SingleOrDefaultAsync(x => x.Codigo == codigo, ct);
                if (parada is null)
                {
                    parada = new() { Id = Id("parada", codigo), Codigo = codigo, ChaveCanonica = codigo, Nome = p.Nome, ModalId = modal.Id, TipoLocal = TiposLocalParada.Estacao, Localizacao = new Point(p.Lon, p.Lat) { SRID = 4326 } };
                    db.Paradas.Add(parada);
                }
                else { parada.Nome = p.Nome; parada.ModalId = modal.Id; parada.Localizacao = new Point(p.Lon, p.Lat) { SRID = 4326 }; }
                paradaPorId[p.Id] = parada; paradasTotal++;
            }

            foreach (var l in m.Linhas)
            {
                var linha = await db.Linhas.SingleOrDefaultAsync(x => x.Codigo == l.Codigo, ct);
                if (linha is null) { linha = new() { Id = Id("linha", l.Codigo), Codigo = l.Codigo, Nome = l.Nome, ModalId = modal.Id, TipoRota = m.TipoRota, Consorcio = m.Consorcio }; db.Linhas.Add(linha); }
                else { linha.Nome = l.Nome; linha.ModalId = modal.Id; linha.TipoRota = m.TipoRota; linha.Consorcio = m.Consorcio; }
                linhas++;

                if (l.Tarifa is { } tarifaLinha)
                {
                    var tarifa = await db.Tarifas.SingleOrDefaultAsync(x => x.LinhaId == linha.Id, ct);
                    if (tarifa is null) db.Tarifas.Add(new() { Id = Id("tarifa-linha", l.Codigo), LinhaId = linha.Id, Valor = tarifaLinha, Fonte = FonteTarifa, CriadoEmUtc = now.UtcDateTime, AtualizadoEmUtc = now.UtcDateTime });
                    else { tarifa.Valor = tarifaLinha; tarifa.Fonte = FonteTarifa; tarifa.AtualizadoEmUtc = now.UtcDateTime; }
                }

                for (var si = 0; si < l.Sentidos.Count; si++)
                {
                    var s = l.Sentidos[si];
                    var sentidoId = Id("sentido", $"{l.Codigo}:{si}");
                    var sentido = await db.Sentidos.SingleOrDefaultAsync(x => x.Id == sentidoId, ct);
                    if (sentido is null) { sentido = new() { Id = sentidoId, LinhaId = linha.Id, Nome = s.Nome }; db.Sentidos.Add(sentido); }
                    else sentido.Nome = s.Nome;

                    var chave = $"{l.Codigo}:{si}";
                    var padrao = await db.PadroesOperacionais.SingleOrDefaultAsync(x => x.Chave == chave, ct);
                    if (padrao is null) { padrao = new() { Id = Id("padrao", chave), SentidoId = sentido.Id, Chave = chave, TipoServico = m.TipoRota, NomePublico = s.Nome }; db.PadroesOperacionais.Add(padrao); }
                    else { padrao.TipoServico = m.TipoRota; padrao.NomePublico = s.Nome; }
                    padroes++;

                    var coords = s.Geometria.Select(c => new Coordinate(c[0], c[1])).ToArray();
                    var geom = new LineString(coords) { SRID = 4326 };
                    var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
                        chave + string.Join(",", s.Paradas) + string.Join(";", s.Geometria.Select(c => $"{c[0]:R},{c[1]:R}"))))).ToLowerInvariant();
                    var versao = await db.PadroesVersoes.SingleOrDefaultAsync(x => x.PadraoOperacionalId == padrao.Id && x.HashEstrutural == hash, ct);
                    if (versao is null)
                    {
                        var numero = (await db.PadroesVersoes.Where(x => x.PadraoOperacionalId == padrao.Id).MaxAsync(x => (int?)x.Numero, ct) ?? 0) + 1;
                        versao = new() { Id = Id("versao", hash), PadraoOperacionalId = padrao.Id, Numero = numero, Geometria = geom, Topologia = TopologiasPadrao.Linear, ComprimentoMetros = Comprimento(coords), HashEstrutural = hash, MetodoConstrucao = "snapshot_curado", Confianca = 1, AlgoritmoVersao = snap.Versao, ResultadoValidacao = ResultadosValidacaoPadrao.Valida, CriadoEmUtc = now, PublicadoEmUtc = now };
                        db.PadroesVersoes.Add(versao);
                        var dists = DistanciasParadas(coords, s.Paradas.Select(id => paradaPorId[id]).ToList());
                        for (var i = 0; i < s.Paradas.Count; i++)
                            db.OcorrenciasParadasPadroes.Add(new() { Id = Id("ocorrencia", $"{versao.Id}:{i}"), PadraoVersaoId = versao.Id, ParadaId = paradaPorId[s.Paradas[i]].Id, Ordem = i + 1, SourceSequence = i + 1, PosicaoTracado = versao.ComprimentoMetros > 0 ? dists[i] / versao.ComprimentoMetros : 0, DistanciaAcumuladaMetros = dists[i], DistanciaDaLinhaMetros = 0 });
                    }
                    ocorrencias += s.Paradas.Count;
                    await db.SaveChangesAsync(ct);
                    padrao.VersaoAtualId = versao.Id;
                }
            }

            // Tarifa base do modal, quando o snapshot não traz tarifa
            // por linha.
            if (m.Tarifa is { } tarifaModal)
            {
                var tarifa = await db.Tarifas.SingleOrDefaultAsync(x => x.ModalId == modal.Id && x.LinhaId == null, ct);
                if (tarifa is null) db.Tarifas.Add(new() { Id = Id("tarifa", m.Modal), ModalId = modal.Id, Valor = tarifaModal, Fonte = FonteTarifa, CriadoEmUtc = now.UtcDateTime, AtualizadoEmUtc = now.UtcDateTime });
                else { tarifa.Valor = tarifaModal; tarifa.Fonte = FonteTarifa; tarifa.AtualizadoEmUtc = now.UtcDateTime; }
            }
        }
        await db.SaveChangesAsync(ct);
        // Parada nova ou movida precisa religar os POIs na mesma
        // transacao: sem isso a estacao importada fica fora da tela
        // da linha ate o proximo lote de POIs ou edicao no painel.
        var ligacoesPoiParada = await LigacoesPoiParada.RecalcularAsync(db, ct);
        await tx.CommitAsync(ct);
        return new(snap.Modais.Count, linhas, paradasTotal, padroes, ocorrencias, ligacoesPoiParada);
    }

    private static double Comprimento(Coordinate[] c) => c.Zip(c.Skip(1), (a, b) => Haversine(a, b)).Sum();

    // Distância acumulada de cada parada projetada no traçado, monotônica.
    private static double[] DistanciasParadas(Coordinate[] coords, List<Parada> paradas)
    {
        var acc = new double[coords.Length];
        for (var i = 1; i < coords.Length; i++) acc[i] = acc[i - 1] + Haversine(coords[i - 1], coords[i]);
        var result = new double[paradas.Count]; var last = 0.0;
        for (var i = 0; i < paradas.Count; i++)
        {
            var p = paradas[i].Localizacao.Coordinate;
            var best = acc[^1]; var bestD = double.MaxValue;
            for (var j = 0; j < coords.Length; j++)
            {
                var d = Haversine(coords[j], p);
                if (d < bestD && acc[j] >= last - 50) { bestD = d; best = acc[j]; }
            }
            result[i] = Math.Max(best, last); last = result[i];
        }
        return result;
    }

    private static double Haversine(Coordinate a, Coordinate b)
    {
        const double r = 6371000;
        var dp = (b.Y - a.Y) * Math.PI / 180; var dl = (b.X - a.X) * Math.PI / 180;
        var h = Math.Pow(Math.Sin(dp / 2), 2) + Math.Cos(a.Y * Math.PI / 180) * Math.Cos(b.Y * Math.PI / 180) * Math.Pow(Math.Sin(dl / 2), 2);
        return 2 * r * Math.Asin(Math.Sqrt(h));
    }

    private static Guid Id(string kind, string key) => new(SHA256.HashData(Encoding.UTF8.GetBytes($"noponto:curado:{kind}:{key}"))[..16]);
}
