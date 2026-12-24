namespace NoPonto.Application.GPS;

// Filtro seguro da ponte ITS em sombra: subgrupo conservador das pontes
// ja criadas (achado util), avaliado na hora da consulta, antes de saber
// o retorno do GTFS. Serve para medir se esse recorte acerta o bastante
// para um dia ser exibido; hoje nada aqui publica posicao nem alimenta
// ETA, Radar, frequencia ou historico. Fora do subgrupo a ponte continua
// existindo e julgada nas metricas gerais, so nao entra nestas.
//
// Criterios, todos obrigatorios:
// - mesma linha: servico da ITS (ja mapeado, SN884 vira 884) igual a
//   linha que o veiculo tinha antes de sumir;
// - mesmo sentido: sentido zirix presente e igual ao direction anterior,
//   com sentido anterior conhecido (sem sentido anterior nao ha o que
//   confirmar, episodio sem_sentido fica fora);
// - progresso coerente e avancando: progresso anterior conhecido e fora
//   do fim da rota (perto do terminal o sentido pode virar), GPS da ITS
//   mais novo que o ultimo GPS do GTFS e deslocamento desde a ultima
//   posicao conhecida entre o minimo de movimento e o teto compativel
//   com o tempo decorrido. Sem projecao na rota na sombra, deslocamento
//   coerente e o substituto honesto de avanco: parado ou salto nao entra;
// - GPS novo: idade na consulta de no maximo 60s (o achado util aceita
//   ate 90s; o subgrupo seguro e mais exigente) e sem GPS futuro.
public enum ItsPonteRecusa
{
    Nenhuma,
    Linha,
    Sentido,
    Progresso,
    Gps,
}

public sealed record ItsPonteCandidata(
    string LinhaEsperada, string? ServicoIts,
    string? DirectionAnterior, bool SentidoAnteriorConhecido,
    string? SentidoIts, double? ProgressoAnterior,
    double LatitudeAnterior, double LongitudeAnterior,
    DateTimeOffset GpsAnteriorEm,
    double LatitudeIts, double LongitudeIts, DateTimeOffset GpsItsEm,
    DateTimeOffset Agora);

public sealed record ItsPonteSeguraEstado(
    long Avaliadas, long Seguras,
    long RecusadaLinha, long RecusadaSentido,
    long RecusadaProgresso, long RecusadaGps,
    int Pendentes, long Correta, long Errada,
    long ErradaLinha, long ErradaSentido,
    long ErradaProgresso, long ErradaDistancia,
    long SemRetorno);

public static class ItsPonteFiltroSeguro
{
    public const int GpsMaxSegundos = 60;
    public const double ProgressoMaximo = 0.95;
    public const double DeslocamentoMinimoMetros = 30;
    // Teto de deslocamento: folga fixa mais velocidade plausivel de
    // onibus urbano (20 m/s = 72 km/h), bem abaixo do teto do achado util.
    public const double FolgaDeslocamentoMetros = 300;
    public const double VelocidadeMaximaMetrosPorSegundo = 20;

    // Devolve o primeiro motivo de recusa, na ordem linha, sentido,
    // progresso e GPS, para o funil do painel somar sem dupla contagem.
    public static ItsPonteRecusa Avaliar(ItsPonteCandidata candidata)
    {
        if (string.IsNullOrWhiteSpace(candidata.ServicoIts)
            || !string.Equals(candidata.ServicoIts.Trim(),
                candidata.LinhaEsperada.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return ItsPonteRecusa.Linha;
        if (!candidata.SentidoAnteriorConhecido
            || candidata.DirectionAnterior is null
            || candidata.SentidoIts is null
            || candidata.SentidoIts != candidata.DirectionAnterior)
            return ItsPonteRecusa.Sentido;
        if (candidata.ProgressoAnterior is not { } progresso
            || !double.IsFinite(progresso)
            || progresso is < 0 or > ProgressoMaximo
            || candidata.GpsItsEm <= candidata.GpsAnteriorEm)
            return ItsPonteRecusa.Progresso;
        var decorrido = (candidata.GpsItsEm
            - candidata.GpsAnteriorEm).TotalSeconds;
        var deslocamento = ItsDirecionadaShadowService.DistanciaMetros(
            candidata.LatitudeAnterior, candidata.LongitudeAnterior,
            candidata.LatitudeIts, candidata.LongitudeIts);
        if (!double.IsFinite(deslocamento)
            || deslocamento < DeslocamentoMinimoMetros
            || deslocamento > FolgaDeslocamentoMetros
                + decorrido * VelocidadeMaximaMetrosPorSegundo)
            return ItsPonteRecusa.Progresso;
        var idade = (candidata.Agora - candidata.GpsItsEm).TotalSeconds;
        if (idade > GpsMaxSegundos || idade < -5)
            return ItsPonteRecusa.Gps;
        return ItsPonteRecusa.Nenhuma;
    }
}
