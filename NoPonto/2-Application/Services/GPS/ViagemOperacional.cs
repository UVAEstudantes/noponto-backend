using System.Globalization;
using System.Text.Json.Serialization;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.GPS;

public enum EstadoViagem { Ativa, PossivelFim, Finalizada }

public sealed record CandidatoViagem(Guid PadraoVersaoId, Guid SentidoId, Guid LinhaId,
    DateTimeOffset Timestamp, double Posicao, double? LatitudeInicial = null,
    double? LongitudeInicial = null);

public sealed record ViagemOperacionalState(ViagemObservadaState Observada, string CodigoLinha,
    Guid LinhaId, Guid SentidoId, EstadoViagem Estado = EstadoViagem.Ativa,
    int ConfirmacoesPosTerminal = 0, DateTimeOffset? TimestampFim = null,
    CandidatoViagem? Candidato = null)
{
    // Extensão durável independente do snapshot de 27 posições.
    internal IntegridadeCircular? Integridade { get; init; }
}

public sealed record EstruturaViagem(Guid PadraoVersaoId, Guid LinhaId, Guid SentidoId,
    string CodigoLinha, bool SentidoInequivoco, Guid PadraoOperacionalId = default,
    string Topologia = TopologiasPadrao.Linear)
{
    // false = parte PostGIS (candidatos/azimute) ainda não calculada;
    // SentidoInequivoco não pode ser consumido nesse estado.
    internal bool SentidoInequivocoCalculado { get; init; } = true;
}

public sealed record EventoViagem(
    [property: JsonPropertyName("event_id")] string EventId,
    [property: JsonPropertyName("tipo")] string Tipo,
    [property: JsonPropertyName("viagem_id")] Guid ViagemId,
    [property: JsonPropertyName("ordem_veiculo")] string OrdemVeiculo,
    [property: JsonPropertyName("codigo_linha")] string CodigoLinha,
    [property: JsonPropertyName("sentido_id")] Guid SentidoId,
    [property: JsonPropertyName("padrao_versao_id")] Guid PadraoVersaoId,
    [property: JsonPropertyName("timestamp_evento")] DateTimeOffset TimestampEvento,
    [property: JsonPropertyName("ocorrencia_parada_padrao_id")] Guid? OcorrenciaParadaPadraoId = null,
    [property: JsonPropertyName("parada_id")] Guid? ParadaId = null,
    [property: JsonPropertyName("ordem")] int? Ordem = null,
    [property: JsonPropertyName("posicao_linha")] double? PosicaoLinha = null,
    [property: JsonPropertyName("timestamp_passagem")] DateTimeOffset? TimestampPassagem = null,
    [property: JsonPropertyName("timestamp_gps")] DateTimeOffset? TimestampGps = null,
    [property: JsonPropertyName("velocidade_instantanea")] double? VelocidadeInstantanea = null,
    [property: JsonPropertyName("velocidade_media")] double? VelocidadeMedia = null,
    [property: JsonPropertyName("schema_version")] int SchemaVersion = 2,
    [property: JsonPropertyName("padrao_operacional_id")] Guid? PadraoOperacionalId = null,
    [property: JsonPropertyName("volta")] int? Volta = null,
    [property: JsonPropertyName("linha_id")] Guid? LinhaId = null,
    [property: JsonPropertyName("motivo_fim"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MotivoFim = null);

public sealed record DecisaoViagem(ViagemOperacionalState Estado, IReadOnlyList<EventoViagem> Eventos);

internal enum MotivoPersistenciaViagem { Nenhum, Semantica, Checkpoint }

/// <summary>
/// Breakdown observacional da escrita semântica: qual mudança forçou a
/// transação durável. Não altera a decisão de persistir, só classifica
/// para o log de performance. Prioridade: evento &gt; candidato &gt;
/// integridade &gt; confirmação isolada &gt; estado/cursor &gt; outro
/// (ex.: decisão de mudança operacional ou proteção forçada no
/// repositório sem mudança de estado visível aqui).
/// </summary>
internal enum MotivoSemanticoViagem { Evento, Candidato, Integridade, Estado, Confirmacao, Outro }

internal static class PersistenciaViagemOperacional
{
    internal static MotivoPersistenciaViagem DevePersistirDuravelmente(
        ViagemOperacionalState? anterior, ViagemOperacionalState atual,
        IReadOnlyList<EventoViagem> eventos, DateTimeOffset? ultimoCheckpointUtc,
        DateTimeOffset agoraUtc, TimeSpan intervaloCheckpoint)
    {
        if (anterior is null || eventos.Count != 0 || MudouSemanticamente(anterior, atual))
            return MotivoPersistenciaViagem.Semantica;
        var decorrido = ultimoCheckpointUtc is null
            ? TimeSpan.Zero
            : agoraUtc.ToUniversalTime() - ultimoCheckpointUtc.Value.ToUniversalTime();
        if (intervaloCheckpoint <= TimeSpan.Zero || ultimoCheckpointUtc is null
            || decorrido < TimeSpan.Zero || decorrido >= intervaloCheckpoint)
            return MotivoPersistenciaViagem.Checkpoint;
        return MotivoPersistenciaViagem.Nenhum;
    }

    internal static MotivoSemanticoViagem ClassificarSemantico(
        ViagemOperacionalState? anterior, ViagemOperacionalState atual,
        IReadOnlyList<EventoViagem> eventos)
    {
        if (eventos.Count != 0) return MotivoSemanticoViagem.Evento;
        if (anterior is null) return MotivoSemanticoViagem.Outro;
        if (anterior.Candidato != atual.Candidato) return MotivoSemanticoViagem.Candidato;
        if (anterior.Integridade != atual.Integridade) return MotivoSemanticoViagem.Integridade;
        // Confirmação só conta isolada: se estado/cursor também mudou, o
        // motivo dominante é estado, não a confirmação intermediária.
        if (anterior.ConfirmacoesPosTerminal != atual.ConfirmacoesPosTerminal
            && !MudouEstadoOuCursor(anterior, atual))
            return MotivoSemanticoViagem.Confirmacao;
        if (MudouEstadoOuCursor(anterior, atual)
            || anterior.ConfirmacoesPosTerminal != atual.ConfirmacoesPosTerminal)
            return MotivoSemanticoViagem.Estado;
        return MotivoSemanticoViagem.Outro;
    }

    private static bool MudouEstadoOuCursor(ViagemOperacionalState anterior, ViagemOperacionalState atual) =>
        anterior.Observada.ViagemId != atual.Observada.ViagemId
        || anterior.Observada.PadraoVersaoId != atual.Observada.PadraoVersaoId
        || anterior.Observada.UltimaOcorrenciaParadaPadraoId != atual.Observada.UltimaOcorrenciaParadaPadraoId
        || anterior.Observada.UltimaParadaOrdem != atual.Observada.UltimaParadaOrdem
        || anterior.Observada.PadraoOperacionalId != atual.Observada.PadraoOperacionalId
        || anterior.Observada.OcorrenciaCursorId != atual.Observada.OcorrenciaCursorId
        || anterior.Observada.OrdemCursor != atual.Observada.OrdemCursor
        || anterior.Observada.Volta != atual.Observada.Volta
        || anterior.Observada.Topologia != atual.Observada.Topologia
        || anterior.CodigoLinha != atual.CodigoLinha
        || anterior.LinhaId != atual.LinhaId
        || anterior.SentidoId != atual.SentidoId
        || anterior.Estado != atual.Estado
        || anterior.TimestampFim != atual.TimestampFim;

    // Mesma lista de campos da classificação acima: uma fonte só para
    // decisão e breakdown não divergirem.
    private static bool MudouSemanticamente(ViagemOperacionalState anterior, ViagemOperacionalState atual) =>
        MudouEstadoOuCursor(anterior, atual)
        || anterior.ConfirmacoesPosTerminal != atual.ConfirmacoesPosTerminal
        || anterior.Candidato != atual.Candidato
        || anterior.Integridade != atual.Integridade;
}

/// <summary>Decisão pura para itinerários não circulares; nunca reinicia cursor por regressão.</summary>
public static partial class ViagemOperacionalRegra
{
    // Mesma semantica do deslocamento historicamente considerado confiavel para
    // bearing: tolerancia espacial contra jitter GPS, nao regra temporal de negocio.
    internal const double MovimentoMinimoMetros = 10.0;
    internal const double JanelaCandidatoSegundos = 180.0;

    public static DecisaoViagem Decidir(ViagemOperacionalState? anterior, EstruturaViagem estrutura,
        PosicaoVeiculoDto gps, TransicaoParadas transicao, Guid novaId, bool adocaoLegado = false,
        ProvaGeometricaCircular? provaCircular = null, GpsPollingOptions? opcoes = null)
    {
        var decisao = DecidirInterno(anterior, estrutura, gps, transicao, novaId, adocaoLegado, provaCircular, opcoes);
        GpsCommitPerformanceContext.DiagnosticCurrent?.RegistrarDecisaoRegra(
            anterior, estrutura, gps, transicao, decisao, adocaoLegado);
        return decisao;
    }

    private static DecisaoViagem DecidirInterno(ViagemOperacionalState? anterior, EstruturaViagem estrutura,
        PosicaoVeiculoDto gps, TransicaoParadas transicao, Guid novaId, bool adocaoLegado = false,
        ProvaGeometricaCircular? provaCircular = null, GpsPollingOptions? opcoes = null)
    {
        if (transicao.Status != ViagemObservadaStatus.Updated || gps.PadraoVersaoId != estrutura.PadraoVersaoId
            || gps.PosicaoNaRota is not { } p || !double.IsFinite(p) || p is < 0 or > 1)
            throw new InvalidOperationException("Matching/estrutura inválidos.");
        var eventos = new List<EventoViagem>();
        if (anterior is null)
        {
            var inicial = new ViagemOperacionalState(new(novaId, gps.Ordem, estrutura.PadraoVersaoId,
                gps.TimestampGps, gps.TimestampGps, p, transicao.UltimaId, transicao.UltimaOrdem,
                estrutura.PadraoOperacionalId, transicao.UltimaId,
                transicao.UltimaOrdem == 0 ? null : transicao.UltimaOrdem, transicao.Volta,
                p * (gps.ComprimentoRotaMetros ?? 0), estrutura.Topologia),
                estrutura.CodigoLinha, estrutura.LinhaId, estrutura.SentidoId);
            inicial = AtualizarAncoraCircular(inicial, estrutura, gps, opcoes);
            eventos.Add(Evento(inicial, "ViagemIniciada", gps.TimestampGps));
            return new(inicial, eventos);
        }
        var obs = anterior.Observada;
        if (gps.TimestampGps <= obs.TimestampUltimaAtualizacao)
            throw new InvalidOperationException("Timestamp não crescente.");
        var integridade = DecidirIntegridadeCircular(anterior, estrutura, gps, transicao,
            novaId, adocaoLegado, provaCircular, opcoes ?? new());
        if (integridade is not null) return integridade;
        if (anterior.Estado == EstadoViagem.PossivelFim
            && (estrutura.LinhaId != anterior.LinhaId || estrutura.PadraoVersaoId != obs.PadraoVersaoId
                || estrutura.SentidoId != anterior.SentidoId))
            return new(anterior with {
                Observada = obs with { TimestampUltimaAtualizacao = gps.TimestampGps },
                Candidato = null }, eventos);
        if (anterior.Estado == EstadoViagem.Finalizada)
            return DecidirAposFinalizada(anterior, estrutura, gps, transicao, novaId);
        if (estrutura.LinhaId != anterior.LinhaId)
            return new(anterior with { Observada = obs with { TimestampUltimaAtualizacao = gps.TimestampGps }, Candidato = null }, eventos);
        if (estrutura.PadraoVersaoId != obs.PadraoVersaoId)
        {
            return new(anterior with {
                Observada = obs with { TimestampUltimaAtualizacao = gps.TimestampGps },
                Candidato = null }, eventos);
        }
        var atual = anterior with { Observada = obs with { TimestampUltimaAtualizacao = gps.TimestampGps,
            PosicaoNaRotaConfirmada = p, UltimaOcorrenciaParadaPadraoId = transicao.UltimaId,
            UltimaParadaOrdem = transicao.UltimaOrdem, OcorrenciaCursorId = transicao.UltimaId,
            OrdemCursor = transicao.UltimaOrdem == 0 ? null : transicao.UltimaOrdem,
            Volta = transicao.Volta,
            ProgressoAbsolutoMetros = transicao.Volta * (gps.ComprimentoRotaMetros ?? 0)
                + p * (gps.ComprimentoRotaMetros ?? 0) }, Candidato = null };
        if (!adocaoLegado)
            foreach (var parada in transicao.HouveWrap
                ? transicao.Ultrapassadas.AsEnumerable()
                : transicao.Ultrapassadas.OrderBy(o => o.Ordem).ThenBy(o => o.Id))
            {
                var passagem = TimestampPassagem(obs, gps, parada.PosicaoLinha);
                eventos.Add(Evento(atual, "PassagemParada", passagem) with {
                    EventId = $"passagem:{obs.ViagemId:D}:{parada.Id:D}:{parada.Volta}",
                    OcorrenciaParadaPadraoId = parada.Id, Volta = parada.Volta,
                    ParadaId = parada.ParadaId, Ordem = parada.Ordem, PosicaoLinha = parada.PosicaoLinha,
                    TimestampPassagem = passagem, TimestampGps = gps.TimestampGps.ToUniversalTime(),
                    VelocidadeInstantanea = gps.Velocidade, VelocidadeMedia = gps.VelocidadeMedia });
            }
        var permaneceTerminal = transicao.Terminal is { } ultima
            && transicao.UltimaId == ultima.Id && transicao.Proxima is null && transicao.Ultrapassadas.Count == 0;
        if (estrutura.Topologia != TopologiasPadrao.Circular
            && anterior.Estado == EstadoViagem.Ativa && !adocaoLegado && transicao.Terminal is { } terminal
            && (transicao.Ultrapassadas.Any(o => o.Id == terminal.Id) || permaneceTerminal))
            atual = atual with { Estado = EstadoViagem.PossivelFim, ConfirmacoesPosTerminal = 0 };
        else if (anterior.Estado == EstadoViagem.PossivelFim && permaneceTerminal)
        {
            var contador = anterior.ConfirmacoesPosTerminal + 1;
            atual = atual with { ConfirmacoesPosTerminal = contador };
            if (contador == 2)
            {
                atual = atual with { Estado = EstadoViagem.Finalizada, TimestampFim = gps.TimestampGps };
                eventos.Add(Evento(atual, "ViagemFinalizada", gps.TimestampGps));
            }
        }
        else if (anterior.Estado == EstadoViagem.PossivelFim)
            atual = atual with { Estado = EstadoViagem.Ativa, ConfirmacoesPosTerminal = 0 };
        return new(AtualizarAncoraCircular(atual, estrutura, gps, opcoes), eventos);
    }

    private static DecisaoViagem DecidirAposFinalizada(ViagemOperacionalState anterior,
        EstruturaViagem estrutura, PosicaoVeiculoDto gps, TransicaoParadas transicao, Guid novaId)
    {
        var obs = anterior.Observada;
        var semInicio = anterior with {
            Observada = obs with { TimestampUltimaAtualizacao = gps.TimestampGps }
        };
        var candidato = anterior.Candidato;
        var compativel = candidato is not null
            && candidato.PadraoVersaoId == estrutura.PadraoVersaoId
            && candidato.SentidoId == estrutura.SentidoId
            && candidato.LinhaId == estrutura.LinhaId;
        var dentroDaJanela = compativel
            && candidato!.LatitudeInicial.HasValue
            && candidato.LongitudeInicial.HasValue
            && (gps.TimestampGps - candidato!.Timestamp).TotalSeconds <= JanelaCandidatoSegundos;

        if (!estrutura.SentidoInequivoco)
            return new(semInicio with { Candidato = null }, []);

        if (dentroDaJanela && EvidenciaInicioSuficiente(candidato!, gps))
        {
            var inicio = new ViagemOperacionalState(new(novaId, gps.Ordem, estrutura.PadraoVersaoId,
                gps.TimestampGps, gps.TimestampGps, gps.PosicaoNaRota!.Value,
                transicao.UltimaId, transicao.UltimaOrdem, estrutura.PadraoOperacionalId,
                transicao.UltimaId,
                transicao.UltimaOrdem == 0 ? null : transicao.UltimaOrdem, transicao.Volta,
                gps.PosicaoNaRota.Value * (gps.ComprimentoRotaMetros ?? 0), estrutura.Topologia),
                estrutura.CodigoLinha, estrutura.LinhaId, estrutura.SentidoId);
            return new(inicio, [Evento(inicio, "ViagemIniciada", gps.TimestampGps)]);
        }

        if (dentroDaJanela)
            return new(semInicio, []); // Mantem a primeira evidencia para acumular deslocamento.

        if (!GpsLeituraValidator.CoordenadaValida(gps.Latitude, gps.Longitude))
            return new(semInicio with { Candidato = null }, []);

        return new(semInicio with { Candidato = new(estrutura.PadraoVersaoId,
            estrutura.SentidoId, estrutura.LinhaId, gps.TimestampGps,
            gps.PosicaoNaRota!.Value, gps.Latitude, gps.Longitude) }, []);
    }

    private static bool EvidenciaInicioSuficiente(CandidatoViagem candidato, PosicaoVeiculoDto gps)
    {
        if (candidato.LatitudeInicial is not { } latitudeInicial
            || candidato.LongitudeInicial is not { } longitudeInicial
            || !GpsLeituraValidator.CoordenadaValida(latitudeInicial, longitudeInicial)
            || !GpsLeituraValidator.CoordenadaValida(gps.Latitude, gps.Longitude)
            || gps.ComprimentoRotaMetros is not { } comprimento
            || !double.IsFinite(comprimento) || comprimento <= 0
            || gps.PosicaoNaRota is not { } posicaoAtual)
            return false;

        var deslocamento = HaversineMetros(latitudeInicial, longitudeInicial,
            gps.Latitude, gps.Longitude);
        var progressoMetros = (posicaoAtual - candidato.Posicao) * comprimento;
        return deslocamento >= MovimentoMinimoMetros
            && progressoMetros >= MovimentoMinimoMetros;
    }

    private static double HaversineMetros(double lat1, double lon1, double lat2, double lon2)
    {
        const double raioTerraMetros = 6_371_000;
        static double Rad(double graus) => graus * Math.PI / 180.0;
        var dLat = Rad(lat2 - lat1);
        var dLon = Rad(lon2 - lon1);
        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
              + Math.Cos(Rad(lat1)) * Math.Cos(Rad(lat2))
              * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);
        return raioTerraMetros * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    public static DateTimeOffset TimestampPassagem(ViagemObservadaState anterior, PosicaoVeiculoDto gps, double parada)
    {
        var p = gps.PosicaoNaRota;
        var segundos = (gps.TimestampGps - anterior.TimestampUltimaAtualizacao).TotalSeconds;
        if (gps.PadraoVersaoId != anterior.PadraoVersaoId || p is null || !double.IsFinite(p.Value)
            || !double.IsFinite(anterior.PosicaoNaRotaConfirmada) || !double.IsFinite(parada)
            || segundos <= 0 || segundos > 180 || p <= anterior.PosicaoNaRotaConfirmada
            || parada < anterior.PosicaoNaRotaConfirmada || parada > p)
            return gps.TimestampGps;
        var fracao = (parada - anterior.PosicaoNaRotaConfirmada) / (p.Value - anterior.PosicaoNaRotaConfirmada);
        var ticks = (long)Math.Round(fracao * (gps.TimestampGps.UtcTicks - anterior.TimestampUltimaAtualizacao.UtcTicks));
        return anterior.TimestampUltimaAtualizacao.AddTicks(ticks);
    }

    private static EventoViagem Evento(ViagemOperacionalState state, string tipo, DateTimeOffset ts) => new(
        $"{(tipo == "ViagemIniciada" ? "inicio" : tipo == "ViagemFinalizada" ? "fim" : "passagem")}:{state.Observada.ViagemId:D}",
        tipo, state.Observada.ViagemId, state.Observada.OrdemVeiculo, state.CodigoLinha,
        state.SentidoId, state.Observada.PadraoVersaoId, ts.ToUniversalTime(),
        SchemaVersion: 2, PadraoOperacionalId: state.Observada.PadraoOperacionalId,
        OcorrenciaParadaPadraoId: state.Observada.CursorEstruturalId == Guid.Empty
            ? null : state.Observada.CursorEstruturalId,
        Volta: state.Observada.Volta, LinhaId: state.LinhaId);
}
