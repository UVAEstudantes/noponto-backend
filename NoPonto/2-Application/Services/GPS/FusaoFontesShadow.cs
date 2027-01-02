using System.Diagnostics;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace NoPonto.Application.GPS;

// Fusao de fontes em sombra (continuidade, fatia 1): a cada ciclo le o
// GTFS-RT de onibus (o "atual" operacional, pelo mesmo cache da fonte) e a
// ITS completa separada por fornecedor (Zirix e Conecta), funde por ID de
// veiculo e por campo com origem e idade de cada campo, e compara atual x
// fusao de forma pareada. Nada aqui publica posicao nem alimenta exibicao,
// ETA, Radar, frequencia ou historico: e so a medicao que decide se a
// fusao um dia merece entrar no operacional.
//
// Custo desenhado para o servidor caseiro (4 GB): uma leitura ITS completa
// por cadencia (padrao 60s, menos que o fallback continuo), GTFS pelo
// cache da fonte, estado em memoria com teto e expiracao, e agregados
// persistidos reusando ColetaAgregados (uma linha por hora, sem linha por
// evento/veiculo). GTFS vazio e snapshot provado de zero veiculos: o ciclo
// funde a ITS contra atual zero, em vez de pausar justamente no problema
// que a medicao precisa enxergar. GTFS em falha/parcial nao prova ausencia:
// coleta so a cobertura ITS, sem julgar retorno. A leitura ITS da sombra
// reusa a ultima aquisicao operacional recente; sem ela, no maximo uma
// leitura completa por cadencia, serializada na mesma fonte. As leituras
// da sombra nao registram saude operacional.
public sealed class FusaoFontesShadowOptions
{
    // Ligada por padrao (mesmo padrao de Frequencia/ColetaAgregados): a
    // coleta comeca no deploy, sem editar o servidor. Rollback sem novo
    // deploy e FusaoFontesShadow__Enabled=false no ambiente, que vence o
    // appsettings versionado.
    public bool Enabled { get; set; } = true;
    public int CadenciaSegundos { get; set; } = 60;
    public int TimeoutLeituraSegundos { get; set; } = 40;
    // Teto do estado por veiculo (episodio de retorno). Acima disso o
    // veiculo novo e descartado e contado, nunca cresce sem limite.
    public int MaxVeiculos { get; set; } = 10000;
    // Candidato com GPS mais velho que isso nao entra na fusao.
    public int IdadeMaximaCampoSegundos { get; set; } = 180;
    // Episodio de ausencia sem retorno alem disso fecha como sem retorno.
    public int ExpiracaoEpisodioMinutos { get; set; } = 30;
    // Feed com veiculos abaixo de (100 - percentual)% da mediana recente
    // (base minima de 100) e anomalo por queda.
    public int QuedaAnomalaPercentual { get; set; } = 50;
    // Idade mediana do GPS do feed acima disso e anomala por idade.
    public int IdadeMedianaMaximaSegundos { get; set; } = 120;
    public bool ConfiguracaoInvalida { get; set; }

    public bool Valid() =>
        CadenciaSegundos is >= 30 and <= 300
        && TimeoutLeituraSegundos is >= 10 and <= 90
        && MaxVeiculos is >= 1000 and <= 20000
        && IdadeMaximaCampoSegundos is >= 60 and <= 600
        && ExpiracaoEpisodioMinutos is >= 5 and <= 240
        && QuedaAnomalaPercentual is >= 10 and <= 90
        && IdadeMedianaMaximaSegundos is >= 30 and <= 600;
}

public sealed record FusaoFontesEstado(
    bool Ativo, bool Habilitado, bool ConfiguracaoValida,
    DateTimeOffset IniciadoEm, DateTimeOffset? UltimoCicloEm,
    string? UltimoStatusGtfs, string? UltimoStatusIts,
    DateTimeOffset? UltimoVazioGtfsEm, DateTimeOffset? UltimoVazioItsEm,
    DateTimeOffset? UltimoAnomaloGtfsEm, DateTimeOffset? UltimoAnomaloItsEm,
    int VeiculosUltimoCicloGtfs, int VeiculosUltimoCicloIts,
    IReadOnlyDictionary<string, long> Contadores,
    IReadOnlyDictionary<string, long> Medidores);

public sealed record FusaoFontesResumoCiclo(
    bool FusaoRealizada, int AtualVeiculos, int FusaoVeiculos,
    int RecuperadoPosicao);

public sealed class FusaoFontesShadowService(FusaoFontesShadowOptions options)
{
    internal static readonly string[] LinhasPiloto = ["838", "855", "884"];
    private static readonly string[] Campos =
        ["posicao", "servico", "sentido", "route", "trip", "shape",
            "velocidade", "direcao"];
    private static readonly string[] Origens = ["gtfs", "zirix", "conecta"];

    private sealed class EstadoVeiculo
    {
        public bool JaEsteveAtual;
        public bool PresenteAtual;
        public DateTimeOffset? AusenteDesde;
        public int CiclosAusente;
        public bool FusaoViuAusente;
        public string? FusaoLinha;
        public string? FusaoSentidoDirectionId;
        public string? FusaoSentidoTexto;
        public DateTimeOffset UltimaObservacaoEm;
    }

    private sealed record Candidato(string Origem, int Prioridade,
        GpsObservation Obs);

    private sealed record CampoFusao(string? Valor, string Origem,
        double IdadeSegundos);

    private sealed class VeiculoFusao
    {
        public required string Id;
        public Dictionary<string, CampoFusao> Campos { get; } =
            new(StringComparer.Ordinal);
        public string? SentidoDirectionId;
        public string? SentidoTexto;
        public bool TemCampo(string campo) => Campos.ContainsKey(campo);
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, long> _contadores =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, EstadoVeiculo> _veiculos =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly Queue<int> _baseGtfs = new();
    private readonly Queue<int> _baseIts = new();
    private readonly DateTimeOffset _iniciadoEm = DateTimeOffset.UtcNow;
    private DateTimeOffset? _ultimoCicloEm;
    private string? _ultimoStatusGtfs, _ultimoStatusIts;
    private DateTimeOffset? _ultimoVazioGtfsEm, _ultimoVazioItsEm;
    private DateTimeOffset? _ultimoAnomaloGtfsEm, _ultimoAnomaloItsEm;
    private int _veiculosUltimoGtfs, _veiculosUltimoIts;
    private long _tempoCicloMaximoMs;

    public FusaoFontesShadowOptions Options => options;
    public bool Ativo => options.Enabled && options.Valid()
        && !options.ConfiguracaoInvalida;

    private void Inc(string chave, long valor = 1)
    {
        if (valor != 0)
            _contadores[chave] = _contadores.GetValueOrDefault(chave) + valor;
    }

    // Um ciclo da sombra. GTFS de sucesso ou vazio prova o atual (vazio =
    // zero veiculos) e pareia com a ITS. GTFS em falha/parcial nao prova
    // ausencia: a ITS e coletada so como cobertura, sem episodio/retorno.
    // ITS em falha/parcial nao funde, porque snapshot incompleto tambem
    // nao prova ausencia.
    internal FusaoFontesResumoCiclo ObservarCiclo(
        GpsSourceReadResult gtfs, GpsSourceReadResult? its,
        DateTimeOffset agora, long tempoTotalMs = 0)
    {
        lock (_gate)
        {
            _ultimoCicloEm = agora;
            Inc("ciclos");
            Inc("tempo_ciclo_ms_soma", Math.Max(0, tempoTotalMs));
            _tempoCicloMaximoMs = Math.Max(_tempoCicloMaximoMs, tempoTotalMs);
            Inc("leituras_gtfs");
            Inc("tempo_leitura_gtfs_ms_soma",
                (long)Math.Round(gtfs.Duration.TotalMilliseconds));
            if (gtfs.Reused) Inc("gtfs_reutilizado");
            RegistrarFeed("gtfs", gtfs, agora, _baseGtfs,
                ref _ultimoStatusGtfs, ref _ultimoVazioGtfsEm,
                ref _ultimoAnomaloGtfsEm, ref _veiculosUltimoGtfs);

            var atualProvado = gtfs.Status is StatusFonteGps.Sucesso
                or StatusFonteGps.Vazio;
            if (its is null)
            {
                Inc(atualProvado ? "ciclos_sem_fusao"
                    : "ciclos_pausados_gtfs_indisponivel");
                return new FusaoFontesResumoCiclo(false,
                    atualProvado ? gtfs.Observations.Count : 0, 0, 0);
            }
            Inc("leituras_its");
            Inc("tempo_leitura_its_ms_soma",
                (long)Math.Round(its.Duration.TotalMilliseconds));
            if (its.Reused) Inc("its_reutilizado");
            RegistrarFeed("its", its, agora, _baseIts,
                ref _ultimoStatusIts, ref _ultimoVazioItsEm,
                ref _ultimoAnomaloItsEm, ref _veiculosUltimoIts);
            if (its.Status is not (StatusFonteGps.Sucesso
                or StatusFonteGps.Vazio))
            {
                Inc("ciclos_sem_fusao");
                return new FusaoFontesResumoCiclo(false,
                    atualProvado ? gtfs.Observations.Count : 0, 0, 0);
            }
            if (!atualProvado)
            {
                Inc("ciclos_its_sem_gtfs");
                return Fundir(gtfs, its, agora, atualConhecido: false);
            }
            if (gtfs.Observations.Count == 0)
                Inc("ciclos_gtfs_vazio_com_fusao");
            return Fundir(gtfs, its, agora, atualConhecido: true);
        }
    }

    private void RegistrarFeed(string feed, GpsSourceReadResult leitura,
        DateTimeOffset agora, Queue<int> baseRecente,
        ref string? ultimoStatus, ref DateTimeOffset? ultimoVazioEm,
        ref DateTimeOffset? ultimoAnomaloEm, ref int veiculosUltimo)
    {
        var veiculos = leitura.Observations.Count;
        ultimoStatus = leitura.Status.ToString();
        veiculosUltimo = veiculos;
        Inc($"feed_{feed}_ciclos");
        var vazio = leitura.Status == StatusFonteGps.Vazio
            || (leitura.Status == StatusFonteGps.Sucesso && veiculos == 0);
        if (vazio)
        {
            Inc($"feed_{feed}_vazio");
            ultimoVazioEm = agora;
        }
        if (leitura.Status == StatusFonteGps.Falha)
            Inc($"feed_{feed}_falha");
        if (leitura.Status == StatusFonteGps.Parcial)
            Inc($"feed_{feed}_parcial");

        // Anomalia de queda: compara com a mediana dos ultimos ciclos
        // bons do proprio feed, com base minima para nao gritar em feed
        // pequeno. A base so aprende com ciclo de sucesso nao anomalo.
        var anomalo = false;
        // Queda so em ciclo de sucesso: vazio/falha ja tem contador
        // proprio e nao deve contar duas vezes como anomalia.
        if (leitura.Status == StatusFonteGps.Sucesso
            && baseRecente.Count >= 3)
        {
            var mediana = Mediana(baseRecente);
            if (mediana >= 100
                && veiculos < mediana * (100 - options.QuedaAnomalaPercentual) / 100.0)
            {
                Inc($"feed_{feed}_anomalo_queda");
                anomalo = true;
            }
        }
        if (leitura.Status == StatusFonteGps.Sucesso && veiculos > 0)
        {
            var idades = leitura.Observations
                .Select(x => (agora - x.GpsTimestamp).TotalSeconds)
                .Order().ToArray();
            if (idades[idades.Length / 2] > options.IdadeMedianaMaximaSegundos)
            {
                Inc($"feed_{feed}_anomalo_idade");
                anomalo = true;
            }
        }
        if (anomalo) ultimoAnomaloEm = agora;
        if (leitura.Status == StatusFonteGps.Sucesso && !anomalo && veiculos > 0)
        {
            baseRecente.Enqueue(veiculos);
            while (baseRecente.Count > 12) baseRecente.Dequeue();
        }
    }

    private static double Mediana(Queue<int> valores)
    {
        var ordenados = valores.Order().ToArray();
        var meio = ordenados.Length / 2;
        return ordenados.Length % 2 == 1
            ? ordenados[meio]
            : (ordenados[meio - 1] + ordenados[meio]) / 2.0;
    }

    private FusaoFontesResumoCiclo Fundir(GpsSourceReadResult gtfs,
        GpsSourceReadResult its, DateTimeOffset agora, bool atualConhecido)
    {
        var porFornecedor = its.ObservationsByProvider ?? its.Observations;
        var observacoesGtfs = atualConhecido ? gtfs.Observations : [];
        Inc("registros_gtfs", observacoesGtfs.Count);
        Inc("registros_zirix",
            porFornecedor.Count(x => x.Provider == "ZIRIX"));
        Inc("registros_conecta",
            porFornecedor.Count(x => x.Provider == "CONECTA"));
        Inc("registros_processados",
            observacoesGtfs.Count + porFornecedor.Count);

        var atualPorId = new Dictionary<string, GpsObservation>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var obs in observacoesGtfs)
            if (!atualPorId.TryGetValue(obs.VehicleId, out var anterior)
                || obs.GpsTimestamp > anterior.GpsTimestamp)
                atualPorId[obs.VehicleId] = obs;

        var candidatosPorId = new Dictionary<string, List<Candidato>>(
            StringComparer.OrdinalIgnoreCase);
        void AdicionarCandidato(string origem, int prioridade,
            GpsObservation obs)
        {
            var idade = (agora - obs.GpsTimestamp).TotalSeconds;
            if (idade > options.IdadeMaximaCampoSegundos)
            {
                Inc("candidatos_excluidos_idade");
                return;
            }
            // Sentinela nao apaga o veiculo: velocidade invalida e direcao
            // ausente/invalida so tiram o campo da fusao, contados por
            // origem.
            if (!obs.SpeedReliable) Inc($"sentinela_velocidade_{origem}");
            if (obs.Bearing is null) Inc($"sentinela_direcao_{origem}");
            if (!candidatosPorId.TryGetValue(obs.VehicleId, out var lista))
                candidatosPorId[obs.VehicleId] = lista = [];
            lista.Add(new Candidato(origem, prioridade, obs));
        }
        foreach (var obs in atualPorId.Values)
            AdicionarCandidato("gtfs", 0, obs);
        foreach (var obs in porFornecedor)
            AdicionarCandidato(
                obs.Provider == "ZIRIX" ? "zirix" : "conecta",
                obs.Provider == "ZIRIX" ? 1 : 2, obs);

        // Universo do ciclo com teto: atual primeiro, depois so-fusao mais
        // novo. Overflow e contado, nunca silencioso.
        var ids = new List<string>(atualPorId.Keys);
        var soFusaoIds = candidatosPorId.Keys
            .Where(id => !atualPorId.ContainsKey(id))
            .OrderByDescending(id => candidatosPorId[id]
                .Max(c => c.Obs.GpsTimestamp))
            .ToList();
        ids.AddRange(soFusaoIds);
        if (ids.Count > options.MaxVeiculos)
        {
            Inc("descartes_overflow", ids.Count - options.MaxVeiculos);
            ids = ids.Take(options.MaxVeiculos).ToList();
        }

        var fusaoPorId = new Dictionary<string, VeiculoFusao>(
            StringComparer.OrdinalIgnoreCase);
        foreach (var id in ids)
        {
            if (!candidatosPorId.TryGetValue(id, out var candidatos)
                || candidatos.Count == 0)
                continue;
            fusaoPorId[id] = FundirVeiculo(id, candidatos, agora);
        }

        if (!atualConhecido)
        {
            ContarItsSemGtfs(fusaoPorId);
            return new FusaoFontesResumoCiclo(true, 0,
                fusaoPorId.Count, 0);
        }
        ContarCobertura(atualPorId, fusaoPorId);
        var recuperadoPosicao = ContarRecuperados(atualPorId, fusaoPorId);
        AtualizarEpisodios(atualPorId, fusaoPorId, agora);
        return new FusaoFontesResumoCiclo(true, atualPorId.Count,
            fusaoPorId.Count, recuperadoPosicao);
    }

    private VeiculoFusao FundirVeiculo(string id,
        List<Candidato> candidatos, DateTimeOffset agora)
    {
        var veiculo = new VeiculoFusao { Id = id };
        // Campo a campo: vence o candidato mais novo que tem o campo;
        // empate de GPS desempata pela prioridade da origem.
        CampoFusao? Escolher(Func<GpsObservation, string?> campo)
        {
            Candidato? melhor = null;
            string? valor = null;
            foreach (var candidato in candidatos)
            {
                var v = campo(candidato.Obs);
                if (string.IsNullOrWhiteSpace(v)) continue;
                if (melhor is null
                    || candidato.Obs.GpsTimestamp > melhor.Obs.GpsTimestamp
                    || (candidato.Obs.GpsTimestamp == melhor.Obs.GpsTimestamp
                        && candidato.Prioridade < melhor.Prioridade))
                {
                    melhor = candidato;
                    valor = v.Trim();
                }
            }
            return melhor is null ? null : new CampoFusao(valor,
                melhor.Origem,
                Math.Max(0, (agora - melhor.Obs.GpsTimestamp).TotalSeconds));
        }

        void Registrar(string campo, CampoFusao? escolhido)
        {
            if (escolhido is null) return;
            veiculo.Campos[campo] = escolhido;
            Inc($"origem_{campo}_{escolhido.Origem}");
            Inc($"idade_{campo}_soma_segundos",
                (long)Math.Round(escolhido.IdadeSegundos));
            Inc($"idade_{campo}_amostras");
        }

        Registrar("posicao", Escolher(_ => "presente"));
        Registrar("servico", Escolher(x => x.ServiceCode));
        // Sentido: DirectionId e texto da ITS sao representacoes
        // diferentes do mesmo campo; guarda as duas para comparar so o
        // que e comparavel no retorno.
        var sentido = Escolher(x => x.DirectionId ?? x.SentidoTexto);
        Registrar("sentido", sentido);
        if (sentido is not null)
        {
            var fonte = candidatos.First(c => c.Origem == sentido.Origem
                && (c.Obs.DirectionId ?? c.Obs.SentidoTexto) is not null);
            veiculo.SentidoDirectionId = fonte.Obs.DirectionId;
            veiculo.SentidoTexto = fonte.Obs.SentidoTexto;
        }
        Registrar("route", Escolher(x => x.RouteId));
        Registrar("trip", Escolher(x => x.TripId));
        Registrar("shape", Escolher(x => x.ShapeId));
        Registrar("velocidade", Escolher(x => x.SpeedReliable
            ? x.SpeedKmh.ToString("0.0",
                System.Globalization.CultureInfo.InvariantCulture)
            : null));
        Registrar("direcao", Escolher(x => x.Bearing?.ToString("0",
            System.Globalization.CultureInfo.InvariantCulture)));
        return veiculo;
    }

    // GTFS em falha/parcial: atual desconhecido. Conta a cobertura que a
    // ITS entrega sozinha, sem so_fusao/recuperado/episodio, porque nao ha
    // denominador atual provado para comparar nem ausencia para julgar.
    private void ContarItsSemGtfs(
        Dictionary<string, VeiculoFusao> fusaoPorId)
    {
        Inc("its_sem_gtfs_veiculos", fusaoPorId.Count);
        foreach (var campo in Campos.Skip(1))
            Inc(campo == "velocidade"
                    ? "its_sem_gtfs_velocidade_valida"
                    : $"its_sem_gtfs_{campo}",
                fusaoPorId.Values.Count(x => x.TemCampo(campo)));
        foreach (var linha in LinhasPiloto)
        {
            var fusaoLinha = fusaoPorId.Values.Where(x =>
                string.Equals(
                    x.Campos.GetValueOrDefault("servico")?.Valor, linha,
                    StringComparison.OrdinalIgnoreCase)).ToList();
            Inc($"linha_{linha}_its_sem_gtfs_veiculos", fusaoLinha.Count);
            Inc($"linha_{linha}_its_sem_gtfs_sentido",
                fusaoLinha.Count(x => x.TemCampo("sentido")));
        }
    }

    private void ContarCobertura(
        Dictionary<string, GpsObservation> atualPorId,
        Dictionary<string, VeiculoFusao> fusaoPorId)
    {
        Inc("atual_veiculos", atualPorId.Count);
        Inc("atual_servico",
            atualPorId.Values.Count(x => !string.IsNullOrWhiteSpace(x.ServiceCode)));
        Inc("atual_sentido",
            atualPorId.Values.Count(x => x.DirectionId is not null));
        Inc("atual_route",
            atualPorId.Values.Count(x => x.RouteId is not null));
        Inc("atual_trip",
            atualPorId.Values.Count(x => x.TripId is not null));
        Inc("atual_shape",
            atualPorId.Values.Count(x => x.ShapeId is not null));
        Inc("atual_velocidade_valida",
            atualPorId.Values.Count(x => x.SpeedReliable));
        Inc("atual_direcao",
            atualPorId.Values.Count(x => x.Bearing is not null));

        Inc("fusao_veiculos", fusaoPorId.Count);
        foreach (var campo in Campos.Skip(1))
            Inc(campo == "velocidade"
                    ? "fusao_velocidade_valida" : $"fusao_{campo}",
                fusaoPorId.Values.Count(x => x.TemCampo(campo)));
        Inc("em_ambos", atualPorId.Keys.Count(fusaoPorId.ContainsKey));
        Inc("so_atual", atualPorId.Keys.Count(id => !fusaoPorId.ContainsKey(id)));
        Inc("so_fusao", fusaoPorId.Keys.Count(id => !atualPorId.ContainsKey(id)));

        foreach (var (id, fusao) in fusaoPorId)
        {
            if (!atualPorId.TryGetValue(id, out var atual)) continue;
            var linhaAtual = atual.ServiceCode?.Trim();
            var linhaFusao = fusao.Campos.GetValueOrDefault("servico")?.Valor;
            if (!string.IsNullOrWhiteSpace(linhaAtual)
                && !string.IsNullOrWhiteSpace(linhaFusao)
                && !string.Equals(linhaAtual, linhaFusao,
                    StringComparison.OrdinalIgnoreCase))
                Inc("divergencia_servico");
            if (atual.DirectionId is not null && fusao.TemCampo("sentido"))
            {
                if (fusao.SentidoDirectionId is not null)
                {
                    if (!string.Equals(atual.DirectionId,
                            fusao.SentidoDirectionId, StringComparison.Ordinal))
                        Inc("divergencia_sentido");
                }
                else Inc("sentido_incomparavel");
            }
        }

        foreach (var linha in LinhasPiloto)
        {
            var atualLinha = atualPorId.Values.Where(x =>
                string.Equals(x.ServiceCode?.Trim(), linha,
                    StringComparison.OrdinalIgnoreCase)).ToList();
            var fusaoLinha = fusaoPorId.Values.Where(x =>
                string.Equals(
                    x.Campos.GetValueOrDefault("servico")?.Valor, linha,
                    StringComparison.OrdinalIgnoreCase)).ToList();
            Inc($"linha_{linha}_atual_veiculos", atualLinha.Count);
            Inc($"linha_{linha}_fusao_veiculos", fusaoLinha.Count);
            Inc($"linha_{linha}_atual_sentido",
                atualLinha.Count(x => x.DirectionId is not null));
            Inc($"linha_{linha}_fusao_sentido",
                fusaoLinha.Count(x => x.TemCampo("sentido")));
        }
    }

    private int ContarRecuperados(
        Dictionary<string, GpsObservation> atualPorId,
        Dictionary<string, VeiculoFusao> fusaoPorId)
    {
        var recuperadoPosicao = 0;
        foreach (var (id, fusao) in fusaoPorId)
        {
            atualPorId.TryGetValue(id, out var atual);
            var linha = fusao.Campos.GetValueOrDefault("servico")?.Valor;
            var piloto = linha is not null && LinhasPiloto.Contains(linha);
            foreach (var campo in Campos)
            {
                if (!fusao.TemCampo(campo)) continue;
                var atualTem = atual is not null && campo switch
                {
                    "posicao" => true,
                    "servico" => !string.IsNullOrWhiteSpace(atual.ServiceCode),
                    "sentido" => atual.DirectionId is not null,
                    "route" => atual.RouteId is not null,
                    "trip" => atual.TripId is not null,
                    "shape" => atual.ShapeId is not null,
                    "velocidade" => atual.SpeedReliable,
                    "direcao" => atual.Bearing is not null,
                    _ => false,
                };
                if (atualTem) continue;
                Inc($"recuperado_{campo}");
                if (campo == "posicao") recuperadoPosicao++;
                if (piloto && campo is "posicao" or "sentido")
                    Inc($"linha_{linha}_recuperado_{campo}");
            }
        }
        return recuperadoPosicao;
    }

    private void AtualizarEpisodios(
        Dictionary<string, GpsObservation> atualPorId,
        Dictionary<string, VeiculoFusao> fusaoPorId, DateTimeOffset agora)
    {
        var universo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var id in atualPorId.Keys) universo.Add(id);
        foreach (var id in fusaoPorId.Keys) universo.Add(id);

        foreach (var id in universo)
        {
            if (!_veiculos.TryGetValue(id, out var estado))
            {
                if (_veiculos.Count >= options.MaxVeiculos)
                {
                    Inc("descartes_overflow");
                    continue;
                }
                estado = new EstadoVeiculo();
                _veiculos[id] = estado;
            }
            estado.UltimaObservacaoEm = agora;
            if (atualPorId.TryGetValue(id, out var atual))
            {
                if (estado.AusenteDesde is not null
                    && estado.CiclosAusente >= 1)
                    JulgarRetorno(estado, atual);
                estado.AusenteDesde = null;
                estado.CiclosAusente = 0;
                estado.FusaoViuAusente = false;
                estado.FusaoLinha = null;
                estado.FusaoSentidoDirectionId = null;
                estado.FusaoSentidoTexto = null;
                estado.JaEsteveAtual = true;
                estado.PresenteAtual = true;
            }
            else if (fusaoPorId.TryGetValue(id, out var fusao))
            {
                estado.AusenteDesde ??= agora;
                estado.CiclosAusente++;
                estado.FusaoViuAusente = true;
                estado.FusaoLinha =
                    fusao.Campos.GetValueOrDefault("servico")?.Valor
                    ?? estado.FusaoLinha;
                if (fusao.TemCampo("sentido"))
                {
                    estado.FusaoSentidoDirectionId = fusao.SentidoDirectionId;
                    estado.FusaoSentidoTexto = fusao.SentidoTexto;
                }
                estado.PresenteAtual = false;
            }
        }

        // Quem sumiu dos dois: abre episodio de ausencia (denominador do
        // retorno sem fusao) e expira episodio vencido como sem retorno.
        var remover = new List<string>();
        foreach (var (id, estado) in _veiculos)
        {
            if (universo.Contains(id)) continue;
            if (estado.PresenteAtual && estado.AusenteDesde is null)
            {
                estado.AusenteDesde = agora;
                estado.CiclosAusente = 1;
            }
            else if (estado.AusenteDesde is not null)
                estado.CiclosAusente++;
            estado.PresenteAtual = false;
            var expirou = estado.AusenteDesde is { } desde
                && agora - desde > TimeSpan.FromMinutes(
                    options.ExpiracaoEpisodioMinutos);
            var estadoVelho = agora - estado.UltimaObservacaoEm
                > TimeSpan.FromMinutes(options.ExpiracaoEpisodioMinutos);
            if (expirou)
            {
                if (estado.FusaoViuAusente)
                {
                    Inc("retorno_sem_retorno");
                    if (estado.FusaoLinha is { } linha
                        && LinhasPiloto.Contains(linha))
                        Inc($"linha_{linha}_retorno_sem_retorno");
                }
                else Inc("episodios_expirados_sem_fusao");
                estado.AusenteDesde = null;
                estado.CiclosAusente = 0;
                estado.FusaoViuAusente = false;
            }
            if (estadoVelho && estado.AusenteDesde is null)
                remover.Add(id);
        }
        foreach (var id in remover) _veiculos.Remove(id);
    }

    private void JulgarRetorno(EstadoVeiculo estado, GpsObservation atual)
    {
        var linhaAtual = atual.ServiceCode?.Trim();
        var piloto = estado.FusaoLinha is { } linhaPiloto
            && LinhasPiloto.Contains(linhaPiloto) ? linhaPiloto : null;
        if (!estado.FusaoViuAusente)
        {
            // Voltou sem a fusao ter visto: erro do atual que a fusao
            // tambem nao cobria. Denominador honesto da cobertura.
            Inc("retorno_sem_fusao");
            return;
        }
        var estreia = !estado.JaEsteveAtual;
        var prefixo = estreia ? "estreia" : "retorno";
        Inc($"{prefixo}_julgados");
        if (!estreia)
            Inc("retorno_ciclos_ausente_soma", estado.CiclosAusente);
        if (piloto is not null && !estreia)
            Inc($"linha_{piloto}_retorno_julgados");

        var erradaLinha = estado.FusaoLinha is not null
            && !string.IsNullOrWhiteSpace(linhaAtual)
            && !string.Equals(estado.FusaoLinha, linhaAtual,
                StringComparison.OrdinalIgnoreCase);
        var erradaSentido = false;
        if (!erradaLinha && atual.DirectionId is not null)
        {
            if (estado.FusaoSentidoDirectionId is not null)
                erradaSentido = !string.Equals(
                    estado.FusaoSentidoDirectionId, atual.DirectionId,
                    StringComparison.Ordinal);
            else if (estado.FusaoSentidoTexto is not null)
                Inc("retorno_sentido_incomparavel");
        }
        if (erradaLinha)
        {
            Inc($"{prefixo}_fusao_errada_linha");
            if (piloto is not null && !estreia)
                Inc($"linha_{piloto}_retorno_fusao_errada");
        }
        else if (erradaSentido)
        {
            Inc($"{prefixo}_fusao_errada_sentido");
            if (piloto is not null && !estreia)
                Inc($"linha_{piloto}_retorno_fusao_errada");
        }
        else
        {
            Inc($"{prefixo}_fusao_correta");
            if (piloto is not null && !estreia)
                Inc($"linha_{piloto}_retorno_fusao_correta");
        }
    }

    public FusaoFontesEstado Estado()
    {
        lock (_gate)
        {
            var medidores = new Dictionary<string, long>(StringComparer.Ordinal)
            {
                ["estado_veiculos"] = _veiculos.Count,
                ["episodios_abertos"] = _veiculos.Values
                    .Count(x => x.AusenteDesde is not null),
                ["tempo_ciclo_ms_maximo"] = _tempoCicloMaximoMs,
                ["feed_gtfs_veiculos_maximo_hora"] = _veiculosUltimoGtfs,
                ["feed_its_veiculos_maximo_hora"] = _veiculosUltimoIts,
            };
            return new FusaoFontesEstado(
                Ativo, options.Enabled,
                options.Valid() && !options.ConfiguracaoInvalida,
                _iniciadoEm, _ultimoCicloEm,
                _ultimoStatusGtfs, _ultimoStatusIts,
                _ultimoVazioGtfsEm, _ultimoVazioItsEm,
                _ultimoAnomaloGtfsEm, _ultimoAnomaloItsEm,
                _veiculosUltimoGtfs, _veiculosUltimoIts,
                new Dictionary<string, long>(_contadores, StringComparer.Ordinal),
                medidores);
        }
    }
}

// Worker da sombra: serializado, fora do ciclo do polling. Le GTFS e ITS
// a cada cadencia, inclusive com GTFS vazio/falho; a ITS reusa a ultima
// aquisicao operacional recente e, sem ela, faz no maximo uma leitura
// completa por cadencia na mesma fila serializada da fonte. Falha aqui
// nunca derruba o operacional.
public sealed class FusaoFontesShadowWorker(
    FusaoFontesShadowService service,
    IEnumerable<IGpsSource> sources,
    ILogger<FusaoFontesShadowWorker>? logger = null) : BackgroundService
{
    private readonly GtfsRealtimeGpsSource? _gtfs = sources
        .OfType<GtfsRealtimeGpsSource>()
        .FirstOrDefault(x => x.Name == GpsSourceNames.GtfsRealtimeBus);
    private readonly ItsCurrentGpsSource? _its = sources
        .OfType<ItsCurrentGpsSource>().FirstOrDefault();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var cadencia = TimeSpan.FromSeconds(
                Math.Clamp(service.Options.CadenciaSegundos, 30, 300));
            try
            {
                if (service.Ativo && _gtfs is not null && _its is not null)
                    await ExecutarCicloAsync(stoppingToken);
            }
            catch (OperationCanceledException)
                when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                logger?.LogWarning(ex,
                    "Fusao de fontes shadow: ciclo falhou; operacional intacto.");
            }
            try { await Task.Delay(cadencia, stoppingToken); }
            catch (OperationCanceledException) { break; }
        }
    }

    internal async Task ExecutarCicloAsync(CancellationToken stoppingToken)
    {
        var cronometro = Stopwatch.StartNew();
        var gtfs = await LerAsync(
            ct => _gtfs!.ReadShadowAsync(ct), stoppingToken);
        var its = await LerAsync(
            ct => _its!.ReadShadowAsync(ct), stoppingToken);
        cronometro.Stop();
        var resumo = service.ObservarCiclo(gtfs, its, DateTimeOffset.UtcNow,
            cronometro.ElapsedMilliseconds);
        logger?.LogInformation(
            "Fusao fontes shadow: fusao={fusao} atual={atual} fusao_veiculos={fusaoVeiculos} recuperado_posicao={recuperado} duracao_ms={duracao}",
            resumo.FusaoRealizada, resumo.AtualVeiculos,
            resumo.FusaoVeiculos, resumo.RecuperadoPosicao,
            cronometro.ElapsedMilliseconds);
    }

    private async Task<GpsSourceReadResult> LerAsync(
        Func<CancellationToken, Task<GpsSourceReadResult>> leitura,
        CancellationToken stoppingToken)
    {
        using var timeout = new CancellationTokenSource(
            TimeSpan.FromSeconds(service.Options.TimeoutLeituraSegundos));
        using var ligado = CancellationTokenSource.CreateLinkedTokenSource(
            stoppingToken, timeout.Token);
        try { return await leitura(ligado.Token); }
        catch (OperationCanceledException)
            when (stoppingToken.IsCancellationRequested) { throw; }
        catch (OperationCanceledException)
        {
            return new GpsSourceReadResult(StatusFonteGps.Falha, [],
                TimeSpan.FromSeconds(service.Options.TimeoutLeituraSegundos),
                "shadow_timeout");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return new GpsSourceReadResult(StatusFonteGps.Falha, [],
                TimeSpan.Zero, "shadow_unavailable");
        }
    }
}
