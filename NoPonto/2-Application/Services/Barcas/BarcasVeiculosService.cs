using Microsoft.EntityFrameworkCore;
using NoPonto.Application.GPS;

namespace NoPonto.Application.Barcas;

// Objeto estimado no mapa: a barca não tem posição pública em tempo
// real, então a posição é interpolada na polilinha do padrão entre a
// saída programada e a chegada prevista pela duração média. Vai sempre
// rotulada (Fonte grade_programada, Estimado true) e some fora do
// horário de operação, quando nenhuma viagem está em andamento.
public sealed class BarcasVeiculosService(TransporteDbContext db, BarcasGradeService grade)
{
    public async Task<IReadOnlyList<PosicaoVeiculoDto>> ListarAsync(
        DateTimeOffset agoraUtc, string? codigoLinha = null, CancellationToken ct = default)
    {
        var viagens = grade.EmAndamento(agoraUtc)
            .Where(x => codigoLinha is null || x.CodigoLinha == codigoLinha).ToArray();
        if (viagens.Length == 0) return [];

        var codigos = viagens.Select(x => x.CodigoLinha).Distinct().ToArray();
        var padroes = await db.PadroesOperacionais.AsNoTracking()
            .Where(x => x.VersaoAtualId != null
                && codigos.Contains(x.Sentido.Linha.Codigo)
                && x.Sentido.Linha.TipoRota == "barca")
            .Select(x => new
            {
                x.Id,
                x.SentidoId,
                x.VersaoAtualId,
                LinhaId = x.Sentido.LinhaId,
                CodigoLinha = x.Sentido.Linha.Codigo,
                Geometria = x.VersaoAtual!.Geometria,
                ComprimentoMetros = x.VersaoAtual.ComprimentoMetros,
                Ocorrencias = x.VersaoAtual.Ocorrencias.OrderBy(o => o.Ordem)
                    .Select(o => new { o.Id, o.Ordem, CodigoParada = o.Parada.Codigo, NomeParada = o.Parada.Nome })
                    .ToArray(),
            }).ToArrayAsync(ct);

        var posicoes = new List<PosicaoVeiculoDto>();
        foreach (var viagem in viagens)
        {
            var padrao = padroes.FirstOrDefault(x => x.CodigoLinha == viagem.CodigoLinha
                && x.Ocorrencias.FirstOrDefault()?.CodigoParada == viagem.OrigemParadaCodigo);
            if (padrao is null || padrao.Geometria.Coordinates.Length < 2) continue;

            var progresso = (agoraUtc - viagem.SaidaUtc).TotalMinutes / viagem.DuracaoMinutos;
            var (lon, lat, bearing) = Interpolar(padrao.Geometria.Coordinates, progresso);
            var destino = padrao.Ocorrencias.LastOrDefault();
            posicoes.Add(new PosicaoVeiculoDto
            {
                Ordem = OrdemEstimada(viagem),
                CodigoLinha = viagem.CodigoLinha,
                TipoRota = "barca",
                Latitude = lat,
                Longitude = lon,
                Velocidade = padrao.ComprimentoMetros / (viagem.DuracaoMinutos * 60) * 3.6,
                VelocidadeMedia = padrao.ComprimentoMetros / (viagem.DuracaoMinutos * 60) * 3.6,
                TimestampGps = agoraUtc,
                TimestampServidor = agoraUtc,
                PosicaoNaRota = progresso,
                ComprimentoRotaMetros = padrao.ComprimentoMetros,
                PadraoOperacionalId = padrao.Id,
                PadraoVersaoId = padrao.VersaoAtualId,
                SentidoId = padrao.SentidoId,
                LinhaId = padrao.LinhaId,
                ProximaOcorrenciaParadaPadraoId = destino?.Id,
                Bearing = bearing,
                ProximaParadaNome = destino?.NomeParada,
                DistanciaProximaParadaMetros = (1 - progresso) * padrao.ComprimentoMetros,
                DistanciaRestanteRotaMetros = (1 - progresso) * padrao.ComprimentoMetros,
                EtaProximaParadaSegundos = (viagem.ChegadaPrevistaUtc - agoraUtc).TotalSeconds,
                EtaConfianca = "estimativa_grade",
                Status = StatusVeiculo.Ativo,
                Fonte = BarcasGradeService.Fonte,
                Estimado = true,
            });
        }
        return posicoes;
    }

    // Identidade da viagem estimada: linha + estação de origem + saída.
    // Sem a origem, ida e volta que saem no mesmo minuto (Arariboia por
    // intervalo nos dois sentidos) geravam a mesma ordem e o cliente,
    // que deduplica por ordem, colapsava as duas barcas numa só.
    internal static string OrdemEstimada(BarcasViagem viagem)
    {
        var origem = viagem.OrigemParadaCodigo;
        var separador = origem.IndexOf(':');
        if (separador >= 0) origem = origem[(separador + 1)..];
        return $"estimado:{viagem.CodigoLinha}:{origem}:{viagem.SaidaUtc:yyyyMMddHHmm}";
    }

    // Ponto a uma fração do comprimento total da polilinha, com o rumo
    // do trecho. Fração fora de [0,1] é presa nas pontas.
    internal static (double Lon, double Lat, double Bearing) Interpolar(
        NetTopologySuite.Geometries.Coordinate[] coords, double fracao)
    {
        var trechos = new double[coords.Length - 1];
        var total = 0.0;
        for (var i = 0; i < trechos.Length; i++)
        {
            trechos[i] = Haversine(coords[i], coords[i + 1]);
            total += trechos[i];
        }
        var alvo = Math.Clamp(fracao, 0, 1) * total;
        var acumulado = 0.0;
        for (var i = 0; i < trechos.Length; i++)
        {
            if (acumulado + trechos[i] >= alvo || i == trechos.Length - 1)
            {
                var t = trechos[i] > 0 ? Math.Clamp((alvo - acumulado) / trechos[i], 0, 1) : 0;
                var lon = coords[i].X + (coords[i + 1].X - coords[i].X) * t;
                var lat = coords[i].Y + (coords[i + 1].Y - coords[i].Y) * t;
                return (lon, lat, Rumo(coords[i], coords[i + 1]));
            }
            acumulado += trechos[i];
        }
        var ultimo = coords[^1];
        return (ultimo.X, ultimo.Y, Rumo(coords[^2], ultimo));
    }

    private static double Rumo(NetTopologySuite.Geometries.Coordinate a,
        NetTopologySuite.Geometries.Coordinate b)
    {
        var dl = (b.X - a.X) * Math.PI / 180;
        var y = Math.Sin(dl) * Math.Cos(b.Y * Math.PI / 180);
        var x = Math.Cos(a.Y * Math.PI / 180) * Math.Sin(b.Y * Math.PI / 180)
            - Math.Sin(a.Y * Math.PI / 180) * Math.Cos(b.Y * Math.PI / 180) * Math.Cos(dl);
        return (Math.Atan2(y, x) * 180 / Math.PI + 360) % 360;
    }

    private static double Haversine(NetTopologySuite.Geometries.Coordinate a,
        NetTopologySuite.Geometries.Coordinate b)
    {
        const double r = 6371000;
        var dp = (b.Y - a.Y) * Math.PI / 180; var dl = (b.X - a.X) * Math.PI / 180;
        var h = Math.Pow(Math.Sin(dp / 2), 2)
            + Math.Cos(a.Y * Math.PI / 180) * Math.Cos(b.Y * Math.PI / 180)
            * Math.Pow(Math.Sin(dl / 2), 2);
        return 2 * r * Math.Asin(Math.Sqrt(h));
    }
}
