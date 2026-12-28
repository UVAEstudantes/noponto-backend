using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Rotas;

namespace NoPonto.Application.Rotas;

// Rota direta de onibus, sem baldeacao, para medicao em sombra no adm.
// Usa so a versao atual de cada padrao (mesma regra da leitura V2),
// paradas proximas via PostGIS com limite duro e tempos estimados
// rotulados: caminhada em linha reta com fator de correcao, espera
// assumida e viagem pela distancia acumulada do padrao dividida pela
// velocidade tipica. Sem tempo real, sem frequencia e sem grafo em
// memoria nesta fatia: duas consultas de paradas proximas, uma de
// ocorrencias candidatas e, so para as rotas devolvidas, geometria e
// tarifa.
public sealed class RotaDiretaService(TransporteDbContext db)
{
    internal const double RaioPadraoMetros = 800;
    internal const double RaioMaximoMetros = 2000;
    internal const int LimiteParadasCandidatas = 40;
    internal const int LimiteRotas = 5;
    // 4,8 km/h a pe; 18 km/h de velocidade tipica do onibus urbano.
    internal const double CaminhadaMetrosPorMinuto = 80;
    internal const double OnibusMetrosPorMinuto = 300;
    internal const double FatorCaminhadaLinhaReta = 1.25;
    internal const double EsperaAssumidaMinutos = 7.5;

    internal sealed class ParadaProxima
    {
        public Guid ParadaId { get; set; }
        public string Nome { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double DistanciaMetros { get; set; }
    }

    internal sealed record OcorrenciaCandidata(
        Guid PadraoVersaoId, Guid LinhaId, Guid ModalId, string LinhaCodigo,
        string LinhaNome, string SentidoNome, Guid SentidoId, Guid ParadaId,
        int Ordem, double PosicaoTracado, double DistanciaAcumuladaMetros);

    internal sealed record Candidata(
        OcorrenciaCandidata Embarque, OcorrenciaCandidata Desembarque,
        ParadaProxima ParadaEmbarque, ParadaProxima ParadaDesembarque,
        double DistanciaViagemMetros, double TempoTotalMinutos);

    public async Task<RotasDiretaResposta> CalcularAsync(
        RotaDiretaRequest? pedido, CancellationToken ct)
    {
        var (origem, destino, raio) = Validar(pedido);
        var paradasOrigem = await ParadasProximasAsync(origem, raio, ct);
        if (paradasOrigem.Count == 0)
            return new([], "Nenhuma parada de ônibus perto da origem dentro do raio de caminhada.");
        var paradasDestino = await ParadasProximasAsync(destino, raio, ct);
        if (paradasDestino.Count == 0)
            return new([], "Nenhuma parada de ônibus perto do destino dentro do raio de caminhada.");

        var ids = paradasOrigem.Select(x => x.ParadaId)
            .Concat(paradasDestino.Select(x => x.ParadaId)).Distinct().ToArray();
        var ocorrencias = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => ids.Contains(x.ParadaId)
                && x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId
                && x.PadraoVersao.PadraoOperacional.Sentido.Linha.Modal.Nome == "Ônibus")
            .Select(x => new OcorrenciaCandidata(
                x.PadraoVersaoId,
                x.PadraoVersao.PadraoOperacional.Sentido.LinhaId,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.ModalId,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo,
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Nome,
                x.PadraoVersao.PadraoOperacional.Sentido.Nome,
                x.PadraoVersao.PadraoOperacional.SentidoId,
                x.ParadaId, x.Ordem, x.PosicaoTracado,
                x.DistanciaAcumuladaMetros))
            .ToListAsync(ct);

        var candidatas = Combinar(paradasOrigem, paradasDestino, ocorrencias);
        if (candidatas.Count == 0)
            return new([], "Nenhuma linha de ônibus direta liga as paradas próximas da origem às do destino neste sentido.");

        var geometrias = await GeometriasAsync(candidatas, ct);
        var tarifas = await TarifasAsync(candidatas, ct);
        var rotas = new List<RotaDiretaResposta>();
        foreach (var candidata in candidatas)
            rotas.Add(MontarRota(origem, destino, candidata,
                geometrias.GetValueOrDefault(candidata.Embarque.PadraoVersaoId),
                tarifas.GetValueOrDefault(candidata.Embarque.LinhaId),
                await ParadasDaRotaAsync(candidata, ct)));
        return new(rotas, null);
    }

    // Melhor combinacao por linha e sentido: variantes de padrao da
    // mesma linha nao viram alternativas repetidas na tela.
    internal static IReadOnlyList<Candidata> Combinar(
        IReadOnlyList<ParadaProxima> paradasOrigem,
        IReadOnlyList<ParadaProxima> paradasDestino,
        IReadOnlyList<OcorrenciaCandidata> ocorrencias)
    {
        var origemPorParada = paradasOrigem.ToDictionary(x => x.ParadaId);
        var destinoPorParada = paradasDestino.ToDictionary(x => x.ParadaId);
        var candidatas = new List<Candidata>();
        foreach (var padrao in ocorrencias.GroupBy(x => x.PadraoVersaoId))
        {
            var embarques = padrao.Where(x => origemPorParada.ContainsKey(x.ParadaId));
            var desembarques = padrao.Where(x => destinoPorParada.ContainsKey(x.ParadaId)).ToArray();
            foreach (var embarque in embarques)
            foreach (var desembarque in desembarques)
            {
                if (desembarque.Ordem <= embarque.Ordem
                    || desembarque.ParadaId == embarque.ParadaId) continue;
                var paradaEmbarque = origemPorParada[embarque.ParadaId];
                var paradaDesembarque = destinoPorParada[desembarque.ParadaId];
                var distanciaViagem = DistanciaViagem(embarque, desembarque,
                    paradaEmbarque, paradaDesembarque);
                var tempo = TempoCaminhada(paradaEmbarque.DistanciaMetros)
                    + EsperaAssumidaMinutos
                    + distanciaViagem / OnibusMetrosPorMinuto
                    + TempoCaminhada(paradaDesembarque.DistanciaMetros);
                candidatas.Add(new(embarque, desembarque, paradaEmbarque,
                    paradaDesembarque, distanciaViagem, tempo));
            }
        }
        return candidatas
            .GroupBy(x => (x.Embarque.LinhaId, x.Embarque.SentidoId))
            .Select(g => g.OrderBy(x => x.TempoTotalMinutos)
                .ThenBy(x => x.Embarque.LinhaCodigo, StringComparer.Ordinal).First())
            .OrderBy(x => x.TempoTotalMinutos)
            .ThenBy(x => x.Embarque.LinhaCodigo, StringComparer.Ordinal)
            .Take(LimiteRotas).ToArray();
    }

    // Distancia acumulada do padrao e a fonte; se ela vier zerada ou
    // menor que a linha reta entre as paradas, o dado esta suspeito e
    // a estimativa cai para a linha reta com folga, sem fingir precisao.
    internal static double DistanciaViagem(
        OcorrenciaCandidata embarque, OcorrenciaCandidata desembarque,
        ParadaProxima paradaEmbarque, ParadaProxima paradaDesembarque)
    {
        var reta = DistanciaMetros(paradaEmbarque.Latitude, paradaEmbarque.Longitude,
            paradaDesembarque.Latitude, paradaDesembarque.Longitude);
        var acumulada = desembarque.DistanciaAcumuladaMetros
            - embarque.DistanciaAcumuladaMetros;
        return acumulada >= reta * 0.7 && acumulada > 0 ? acumulada : reta * 1.2;
    }

    internal static double TempoCaminhada(double distanciaLinhaRetaMetros) =>
        distanciaLinhaRetaMetros * FatorCaminhadaLinhaReta / CaminhadaMetrosPorMinuto;

    internal static RotaDiretaResposta MontarRota(
        (double Latitude, double Longitude, string Nome) origem,
        (double Latitude, double Longitude, string Nome) destino,
        Candidata candidata, double[][]? geometriaViagem, decimal? tarifa,
        IReadOnlyList<ParadaRotaResposta>? paradas = null)
    {
        var embarque = candidata.ParadaEmbarque;
        var desembarque = candidata.ParadaDesembarque;
        var caminhadaOrigem = embarque.DistanciaMetros * FatorCaminhadaLinhaReta;
        var caminhadaDestino = desembarque.DistanciaMetros * FatorCaminhadaLinhaReta;
        var tempoCaminhada = TempoCaminhada(embarque.DistanciaMetros)
            + TempoCaminhada(desembarque.DistanciaMetros);
        var tempoViagem = candidata.DistanciaViagemMetros / OnibusMetrosPorMinuto;
        var viagem = geometriaViagem is { Length: >= 2 }
            ? geometriaViagem
            : [[embarque.Latitude, embarque.Longitude],
               [desembarque.Latitude, desembarque.Longitude]];
        var etapas = new[]
        {
            new EtapaRotaResposta("caminhada",
                $"Caminhada estimada de {origem.Nome} até {embarque.Nome} (linha reta, sem caminho real).",
                Arredondar(TempoCaminhada(embarque.DistanciaMetros)),
                Arredondar(caminhadaOrigem),
                [[origem.Latitude, origem.Longitude], [embarque.Latitude, embarque.Longitude]]),
            new EtapaRotaResposta("espera",
                $"Espera assumida de {EsperaAssumidaMinutos:0.#} min em {embarque.Nome} (sem frequência nem tempo real nesta medição).",
                Arredondar(EsperaAssumidaMinutos), 0,
                [[embarque.Latitude, embarque.Longitude]]),
            new EtapaRotaResposta("viagem",
                $"Ônibus {candidata.Embarque.LinhaCodigo} sentido {candidata.Embarque.SentidoNome}, de {embarque.Nome} até {desembarque.Nome}. Tempo estimado pela velocidade típica de 18 km/h.",
                Arredondar(tempoViagem), Arredondar(candidata.DistanciaViagemMetros),
                viagem),
            new EtapaRotaResposta("caminhada",
                $"Caminhada estimada de {desembarque.Nome} até {destino.Nome} (linha reta, sem caminho real).",
                Arredondar(TempoCaminhada(desembarque.DistanciaMetros)),
                Arredondar(caminhadaDestino),
                [[desembarque.Latitude, desembarque.Longitude], [destino.Latitude, destino.Longitude]])
        };
        return new RotaDiretaResposta(
            candidata.Embarque.LinhaCodigo, candidata.Embarque.LinhaNome,
            candidata.Embarque.SentidoNome, "onibus",
            Arredondar(candidata.TempoTotalMinutos), Arredondar(tempoCaminhada),
            Arredondar(EsperaAssumidaMinutos), Arredondar(tempoViagem),
            Arredondar(caminhadaOrigem + caminhadaDestino), tarifa,
            new(embarque.ParadaId, embarque.Nome, embarque.Latitude,
                embarque.Longitude, candidata.Embarque.Ordem),
            new(desembarque.ParadaId, desembarque.Nome, desembarque.Latitude,
                desembarque.Longitude, candidata.Desembarque.Ordem),
            etapas,
            etapas.SelectMany(x => x.Geometria).ToArray(),
            paradas ?? []);
    }

    // Recorta a geometria do padrao entre as fracoes de posicao do
    // embarque e do desembarque. Fracao invalida ou geometria curta
    // devolve null e quem chama usa as paradas como geometria.
    internal static double[][]? RecortarGeometria(
        IReadOnlyList<(double Latitude, double Longitude)> coordenadas,
        double fracaoInicio, double fracaoFim)
    {
        if (coordenadas.Count < 2 || fracaoInicio < 0 || fracaoFim > 1
            || fracaoFim <= fracaoInicio) return null;
        var acumuladas = new double[coordenadas.Count];
        for (var i = 1; i < coordenadas.Count; i++)
            acumuladas[i] = acumuladas[i - 1] + DistanciaMetros(
                coordenadas[i - 1].Latitude, coordenadas[i - 1].Longitude,
                coordenadas[i].Latitude, coordenadas[i].Longitude);
        var total = acumuladas[^1];
        if (total <= 0) return null;
        var inicio = fracaoInicio * total;
        var fim = fracaoFim * total;
        var pontos = new List<double[]> { Interpolar(coordenadas, acumuladas, inicio) };
        for (var i = 0; i < coordenadas.Count; i++)
            if (acumuladas[i] > inicio && acumuladas[i] < fim)
                pontos.Add([coordenadas[i].Latitude, coordenadas[i].Longitude]);
        pontos.Add(Interpolar(coordenadas, acumuladas, fim));
        return pontos.Count >= 2 ? pontos.ToArray() : null;
    }

    private static double[] Interpolar(
        IReadOnlyList<(double Latitude, double Longitude)> coordenadas,
        double[] acumuladas, double distancia)
    {
        for (var i = 1; i < coordenadas.Count; i++)
        {
            if (acumuladas[i] < distancia) continue;
            var trecho = acumuladas[i] - acumuladas[i - 1];
            var fracao = trecho <= 0 ? 0 : (distancia - acumuladas[i - 1]) / trecho;
            return [
                coordenadas[i - 1].Latitude
                    + (coordenadas[i].Latitude - coordenadas[i - 1].Latitude) * fracao,
                coordenadas[i - 1].Longitude
                    + (coordenadas[i].Longitude - coordenadas[i - 1].Longitude) * fracao];
        }
        var ultimo = coordenadas[^1];
        return [ultimo.Latitude, ultimo.Longitude];
    }

    internal static double DistanciaMetros(
        double latitude1, double longitude1, double latitude2, double longitude2)
    {
        const double raioTerra = 6_371_008.8;
        var p1 = latitude1 * Math.PI / 180;
        var p2 = latitude2 * Math.PI / 180;
        var dp = (latitude2 - latitude1) * Math.PI / 180;
        var dl = (longitude2 - longitude1) * Math.PI / 180;
        var a = Math.Sin(dp / 2) * Math.Sin(dp / 2)
            + Math.Cos(p1) * Math.Cos(p2) * Math.Sin(dl / 2) * Math.Sin(dl / 2);
        return 2 * raioTerra * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    private async Task<List<ParadaProxima>> ParadasProximasAsync(
        (double Latitude, double Longitude, string Nome) lugar, double raio,
        CancellationToken ct)
    {
        // Mesmo ST_DWithin geography das paradas proximas existentes,
        // restrito a paradas com ocorrencia ativa de onibus para o
        // limite nao ser gasto com parada de outro modal.
        FormattableString sql = $@"
SELECT p.""Id"" AS ""ParadaId"", p.""Nome"" AS ""Nome"",
    ST_Y(p.""Localizacao"") AS ""Latitude"",
    ST_X(p.""Localizacao"") AS ""Longitude"",
    ST_Distance(p.""Localizacao""::geography,
        ST_SetSRID(ST_MakePoint({lugar.Longitude}, {lugar.Latitude}), 4326)::geography)
        AS ""DistanciaMetros""
FROM ""Paradas"" p
WHERE ST_DWithin(p.""Localizacao""::geography,
        ST_SetSRID(ST_MakePoint({lugar.Longitude}, {lugar.Latitude}), 4326)::geography,
        {raio})
  AND EXISTS (SELECT 1 FROM ""OcorrenciasParadasPadroes"" o
      JOIN ""PadroesVersoes"" v ON v.""Id"" = o.""PadraoVersaoId""
      JOIN ""PadroesOperacionais"" po ON po.""Id"" = v.""PadraoOperacionalId""
          AND po.""VersaoAtualId"" = v.""Id""
      JOIN ""Sentidos"" s ON s.""Id"" = po.""SentidoId""
      JOIN ""Linhas"" l ON l.""Id"" = s.""LinhaId""
      JOIN ""Modais"" m ON m.""Id"" = l.""ModalId""
      WHERE o.""ParadaId"" = p.""Id"" AND m.""Nome"" = 'Ônibus')
ORDER BY ""DistanciaMetros""
LIMIT {LimiteParadasCandidatas};";
        return await db.Database.SqlQuery<ParadaProxima>(sql).ToListAsync(ct);
    }

    // Paradas do trecho escolhido, na ordem: bolinhas no mapa e
    // contagem honesta de quantas paradas a viagem passa.
    private async Task<IReadOnlyList<ParadaRotaResposta>> ParadasDaRotaAsync(
        Candidata candidata, CancellationToken ct) =>
        await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => x.PadraoVersaoId == candidata.Embarque.PadraoVersaoId
                && x.Ordem >= candidata.Embarque.Ordem
                && x.Ordem <= candidata.Desembarque.Ordem)
            .OrderBy(x => x.Ordem)
            .Select(x => new ParadaRotaResposta(
                x.ParadaId, x.Parada.Nome,
                x.Parada.Localizacao.Y, x.Parada.Localizacao.X, x.Ordem))
            .Take(300)
            .ToListAsync(ct);

    private async Task<Dictionary<Guid, double[][]>> GeometriasAsync(
        IReadOnlyList<Candidata> candidatas, CancellationToken ct)
    {
        var ids = candidatas.Select(x => x.Embarque.PadraoVersaoId).Distinct().ToArray();
        var versoes = await db.PadroesVersoes.AsNoTracking()
            .Where(x => ids.Contains(x.Id))
            .Select(x => new { x.Id, x.Geometria }).ToListAsync(ct);
        var coordenadas = versoes.ToDictionary(x => x.Id,
            x => x.Geometria.Coordinates
                .Select(c => (Latitude: c.Y, Longitude: c.X)).ToArray());
        var resultado = new Dictionary<Guid, double[][]>();
        foreach (var candidata in candidatas)
        {
            var recorte = coordenadas.TryGetValue(candidata.Embarque.PadraoVersaoId, out var pontos)
                ? RecortarGeometria(pontos, candidata.Embarque.PosicaoTracado,
                    candidata.Desembarque.PosicaoTracado)
                : null;
            if (recorte is not null)
            {
                resultado[candidata.Embarque.PadraoVersaoId] = recorte;
                continue;
            }
            // Sem recorte confiavel, a geometria da viagem e a sequencia
            // de paradas entre embarque e desembarque.
            var paradas = await db.OcorrenciasParadasPadroes.AsNoTracking()
                .Where(x => x.PadraoVersaoId == candidata.Embarque.PadraoVersaoId
                    && x.Ordem >= candidata.Embarque.Ordem
                    && x.Ordem <= candidata.Desembarque.Ordem)
                .OrderBy(x => x.Ordem)
                .Select(x => new { x.Parada.Localizacao })
                .ToListAsync(ct);
            if (paradas.Count >= 2)
                resultado[candidata.Embarque.PadraoVersaoId] = paradas
                    .Select(x => new[] { x.Localizacao.Y, x.Localizacao.X }).ToArray();
        }
        return resultado;
    }

    private async Task<Dictionary<Guid, decimal?>> TarifasAsync(
        IReadOnlyList<Candidata> candidatas, CancellationToken ct)
    {
        var linhaIds = candidatas.Select(x => x.Embarque.LinhaId).Distinct().ToArray();
        var modalIds = candidatas.Select(x => x.Embarque.ModalId).Distinct().ToArray();
        var tarifas = await db.Tarifas.AsNoTracking()
            .Where(x => (x.LinhaId != null && linhaIds.Contains(x.LinhaId.Value))
                || (x.ModalId != null && modalIds.Contains(x.ModalId.Value)))
            .Select(x => new { x.LinhaId, x.ModalId, x.Valor }).ToListAsync(ct);
        return candidatas.Select(x => x.Embarque).DistinctBy(x => x.LinhaId)
            .ToDictionary(x => x.LinhaId, x =>
                (decimal?)(tarifas.FirstOrDefault(t => t.LinhaId == x.LinhaId)?.Valor
                    ?? tarifas.FirstOrDefault(t => t.ModalId == x.ModalId)?.Valor));
    }

    private static ((double Latitude, double Longitude, string Nome) Origem,
        (double Latitude, double Longitude, string Nome) Destino, double Raio)
        Validar(RotaDiretaRequest? pedido)
    {
        if (pedido?.Origem is null || pedido.Destino is null)
            throw new ArgumentException("Informe origem e destino com latitude e longitude.");
        var raio = pedido.RaioCaminhadaMetros ?? RaioPadraoMetros;
        if (!double.IsFinite(raio) || raio <= 0 || raio > RaioMaximoMetros)
            throw new ArgumentException(
                $"raioCaminhadaMetros deve ser maior que 0 e no máximo {RaioMaximoMetros:0}.");
        return (ValidarLugar(pedido.Origem, "origem"),
            ValidarLugar(pedido.Destino, "destino"), raio);
    }

    private static (double Latitude, double Longitude, string Nome) ValidarLugar(
        LugarRotaRequest lugar, string campo)
    {
        if (lugar.Latitude is not { } latitude || lugar.Longitude is not { } longitude
            || !double.IsFinite(latitude) || !double.IsFinite(longitude)
            || latitude is < -90 or > 90 || longitude is < -180 or > 180)
            throw new ArgumentException($"{campo} precisa de latitude e longitude válidas.");
        var nome = string.IsNullOrWhiteSpace(lugar.Nome) ? campo : lugar.Nome.Trim();
        if (nome.Length > 120) nome = nome[..120];
        return (latitude, longitude, nome);
    }

    private static double Arredondar(double valor) => Math.Round(valor, 1);
}
