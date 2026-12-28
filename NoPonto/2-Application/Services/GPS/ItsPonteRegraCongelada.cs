namespace NoPonto.Application.GPS;

// Regra congelada da ponte ITS em sombra: recorte fixo definido antes da
// coleta, sem ajuste posterior de limiar. Se o recorte mudar, e outra
// regra e a contagem recomeca; nao se mexe nos numeros abaixo para fazer
// o resultado passar. Nada aqui publica posicao nem alimenta ETA, Radar,
// frequencia ou historico: e so medicao sobre as pontes ja criadas pela
// coleta direcionada existente, julgadas no retorno do GTFS.
//
// Entrada, todos obrigatorios, avaliados na consulta:
// - ausencia do episodio entre 61s e 180s (sumiu ou sem sentido);
// - progresso anterior conhecido e abaixo de 80% da rota (perto do
//   terminal o sentido pode virar, entao o fim da rota fica fora);
// - mesma linha: servico da ITS ja mapeado (SN884 vira 884) igual a
//   linha que o veiculo tinha antes de sumir;
// - sentido zirix presente e igual ao direction anterior conhecido;
// - GPS da ITS com idade de no maximo 60s e sem GPS futuro.
//
// Criterios de promocao, julgados sobre os desfechos fechados:
// - amostra minima de 1000 julgadas (correta + errada);
// - no maximo 11 erros por 1000 julgadas;
// - sem retorno de no maximo 10% dos desfechos fechados
//   (correta + errada + sem retorno);
// - cobertura (entradas sobre avaliadas) sempre reportada ao lado,
//   para erro baixo com cobertura irrisoria nao parecer sucesso;
// - parada antecipada: o 12o erro antes de 1000 julgadas reprova na
//   hora, sem esperar a amostra fechar.
public enum ItsPonteCongeladaRecusa
{
    Nenhuma,
    Ausencia,
    Linha,
    Sentido,
    Progresso,
    Gps,
}

public sealed record ItsPonteCongeladaCandidata(
    double AusenciaSegundos,
    string LinhaEsperada, string? ServicoIts,
    string? DirectionAnterior, bool SentidoAnteriorConhecido,
    string? SentidoIts, double? ProgressoAnterior,
    DateTimeOffset GpsItsEm, DateTimeOffset Agora);

public sealed record ItsPonteCongeladaEstado(
    long Avaliadas, long Entradas,
    long RecusadaAusencia, long RecusadaLinha, long RecusadaSentido,
    long RecusadaProgresso, long RecusadaGps,
    int Pendentes, long Correta, long Errada,
    long ErradaLinha, long ErradaSentido,
    long ErradaProgresso, long ErradaDistancia,
    long SemRetorno)
{
    public long Julgadas => Correta + Errada;
    public long Desfechos => Julgadas + SemRetorno;
    public double? ErrosPor1000Julgadas => Julgadas == 0
        ? null : Math.Round(Errada * 1000.0 / Julgadas, 2);
    public double? SemRetornoPercentual => Desfechos == 0
        ? null : Math.Round(SemRetorno * 100.0 / Desfechos, 2);
    public double? CoberturaPercentual => Avaliadas == 0
        ? null : Math.Round(Entradas * 100.0 / Avaliadas, 2);
    public bool AmostraMinimaAtingida =>
        Julgadas >= ItsPonteRegraCongelada.JulgadasMinimas;
    public bool CriterioErrosAtendido => AmostraMinimaAtingida
        && Errada * 1000 <= ItsPonteRegraCongelada.ErrosMaximosPor1000 * Julgadas;
    public bool CriterioSemRetornoAtendido => AmostraMinimaAtingida
        && Desfechos > 0
        && SemRetorno * 100
            <= ItsPonteRegraCongelada.SemRetornoMaximoPercentual * Desfechos;
    public bool ReprovadaAntecipada => !AmostraMinimaAtingida
        && Errada > ItsPonteRegraCongelada.ErrosMaximosPor1000;
    // coletando: ainda sem amostra para julgar; aprovada so com a
    // amostra minima fechada. Reprovada tambem sai antes, na parada
    // antecipada do 12o erro.
    public string Veredito => ReprovadaAntecipada ? "reprovada"
        : !AmostraMinimaAtingida ? "coletando"
        : CriterioErrosAtendido && CriterioSemRetornoAtendido
            ? "aprovada" : "reprovada";
}

public static class ItsPonteRegraCongelada
{
    public const double AusenciaMinimaSegundos = 61;
    public const double AusenciaMaximaSegundos = 180;
    public const double ProgressoMaximoExclusivo = 0.80;
    public const int GpsMaxSegundos = 60;
    public const long JulgadasMinimas = 1000;
    public const long ErrosMaximosPor1000 = 11;
    public const long SemRetornoMaximoPercentual = 10;

    // Primeiro motivo de recusa, na ordem ausencia, linha, sentido,
    // progresso e GPS, para o funil somar sem dupla contagem.
    public static ItsPonteCongeladaRecusa Avaliar(
        ItsPonteCongeladaCandidata candidata)
    {
        if (!double.IsFinite(candidata.AusenciaSegundos)
            || candidata.AusenciaSegundos < AusenciaMinimaSegundos
            || candidata.AusenciaSegundos > AusenciaMaximaSegundos)
            return ItsPonteCongeladaRecusa.Ausencia;
        if (string.IsNullOrWhiteSpace(candidata.ServicoIts)
            || !string.Equals(candidata.ServicoIts.Trim(),
                candidata.LinhaEsperada.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return ItsPonteCongeladaRecusa.Linha;
        if (!candidata.SentidoAnteriorConhecido
            || candidata.DirectionAnterior is null
            || candidata.SentidoIts is null
            || candidata.SentidoIts != candidata.DirectionAnterior)
            return ItsPonteCongeladaRecusa.Sentido;
        if (candidata.ProgressoAnterior is not { } progresso
            || !double.IsFinite(progresso)
            || progresso < 0 || progresso >= ProgressoMaximoExclusivo)
            return ItsPonteCongeladaRecusa.Progresso;
        var idade = (candidata.Agora - candidata.GpsItsEm).TotalSeconds;
        if (idade > GpsMaxSegundos || idade < -5)
            return ItsPonteCongeladaRecusa.Gps;
        return ItsPonteCongeladaRecusa.Nenhuma;
    }
}
