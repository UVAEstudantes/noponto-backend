namespace NoPonto.Application.Jae;

// Perfil de embarques do Jaé (bilhetagem) agregado por
// serviço/modo/sentido/tipo de dia/hora numa janela de 8 semanas,
// coletado fora de produção do relatório público e importado pela
// rota admin. É demanda histórica (D-1 validado), não tempo real e
// não é ocupação: lotação aqui é tendência inferida cruzando
// embarques por dia com a frequência observada por GPS, sempre
// rotulada como inferida. Serviço presente no perfil também é a
// evidência de aceitação do Jaé como pagamento (inferido, não
// curado): linha sem embarque na janela não aparece.
public sealed record JaeCelula(
    string Servico, string Modo, string Descricao, string Sentido,
    string TipoDia, int Hora, long Passageiros, int Dias);

public sealed record JaeImportacao(
    DateOnly JanelaInicio, DateOnly JanelaFim,
    IReadOnlyList<JaeCelula> Perfil);

public sealed record JaeImportacaoResultado(
    DateOnly JanelaInicio, DateOnly JanelaFim, int Celulas,
    int Servicos, int EstacoesBrt, long Passageiros);

public static class JaePerfil
{
    public static readonly string[] TiposDia =
        ["util", "sabado", "domingo", "feriado"];

    // Teto da importação: a coleta completa de 8 semanas tem ~100 mil
    // células; o dobro ainda é agregado pequeno, acima disso é erro
    // de coleta e não entra.
    public const int MaxCelulas = 250_000;

    public static string? Validar(JaeImportacao importacao)
    {
        if (importacao.JanelaFim < importacao.JanelaInicio)
            return "Janela inválida: fim antes do início.";
        if (importacao.JanelaFim.DayNumber - importacao.JanelaInicio.DayNumber > 366)
            return "Janela maior que um ano não é perfil, é histórico bruto.";
        if (importacao.Perfil.Count == 0)
            return "Perfil vazio não substitui o anterior.";
        if (importacao.Perfil.Count > MaxCelulas)
            return $"Perfil com {importacao.Perfil.Count} células passa do teto de {MaxCelulas}.";
        var chaves = new HashSet<(string, string, string, string, int)>();
        foreach (var celula in importacao.Perfil)
        {
            if (string.IsNullOrWhiteSpace(celula.Servico)
                || string.IsNullOrWhiteSpace(celula.Modo))
                return "Célula sem serviço ou modo.";
            if (!TiposDia.Contains(celula.TipoDia))
                return $"Tipo de dia desconhecido: {celula.TipoDia}.";
            if (celula.Hora is < 0 or > 23)
                return $"Hora fora de 0-23: {celula.Hora}.";
            if (celula.Passageiros < 0 || celula.Dias <= 0)
                return "Passageiros negativos ou dias zerados.";
            if (!chaves.Add((celula.Servico, celula.Modo, celula.Sentido,
                    celula.TipoDia, celula.Hora)))
                return $"Célula duplicada: {celula.Servico}/{celula.Sentido}/{celula.TipoDia}/{celula.Hora}h.";
        }
        return null;
    }

    // Estação BRT no Jaé é serviço de código não numérico do modo BRT
    // (ex.: TBTIG Terminal Intermodal Gentileza); linha BRT é numérica
    // (67, 68, 28). O embarque da estação é o da catraca dela.
    public static bool EhEstacaoBrt(string modo, string servico) =>
        string.Equals(modo, "BRT", StringComparison.OrdinalIgnoreCase)
        && servico.Any(char.IsLetter);

    // Faixa qualitativa de lotação inferida. Com frequência GPS,
    // embarques por viagem ao longo do trajeto (não ocupação do
    // veículo num ponto): abaixo de 15 tranquilo, 35 moderado,
    // 60 movimentado, acima cheio. Sem frequência, cai para a
    // posição relativa ao pico do próprio serviço no tipo de dia.
    public static string FaixaLotacao(double? embarquesPorViagem,
        double embarquesDia, double picoEmbarquesDia)
    {
        if (embarquesPorViagem is { } porViagem)
            return porViagem switch
            {
                < 15 => "tranquilo",
                < 35 => "moderado",
                < 60 => "movimentado",
                _ => "cheio"
            };
        if (picoEmbarquesDia <= 0) return "tranquilo";
        var relativo = embarquesDia / picoEmbarquesDia;
        return relativo switch
        {
            < 0.25 => "tranquilo",
            < 0.5 => "moderado",
            < 0.8 => "movimentado",
            _ => "cheio"
        };
    }
}
