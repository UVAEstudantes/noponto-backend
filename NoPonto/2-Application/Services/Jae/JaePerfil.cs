using System.Globalization;
using System.Text;

namespace NoPonto.Application.Jae;

// Perfil de embarques do Jaé (bilhetagem) agregado por
// serviço/modo/sentido/tipo de dia/hora numa janela móvel recente
// de 8 a 12 semanas, coletado fora de produção do relatório público
// e importado pela rota admin. É demanda histórica (D-1 validado),
// não tempo real e não é ocupação: o índice aqui é movimento de
// embarque por viagem, cruzando os embarques da janela apenas com
// viagens GPS observadas nas mesmas datas da janela. Sem viagens
// nessas datas, sem amostra ou com cobertura GPS baixa, a célula
// mostra só embarques, sem índice nem faixa. Serviço presente no
// perfil também é a evidência de aceitação do Jaé como pagamento
// (inferido, não curado): linha sem embarque na janela não aparece.
public sealed record JaeCelula(
    string Servico, string Modo, string Descricao, string Sentido,
    string TipoDia, int Hora, long Passageiros, int Dias);

public sealed record JaeImportacao(
    DateOnly JanelaInicio, DateOnly JanelaFim,
    IReadOnlyList<JaeCelula> Perfil);

public sealed record JaeImportacaoResultado(
    DateOnly JanelaInicio, DateOnly JanelaFim, int Celulas,
    int Servicos, int EstacoesBrt, long Passageiros);

// Viagens GPS de uma célula tipo de dia/hora somadas só das datas
// dentro da janela Jaé (tabela diária da frequência): total de
// viagens observadas e em quantas datas distintas elas apareceram.
public sealed record JaeViagensCelula(
    string TipoDia, int Hora, long ViagensTotal, int DiasObservados);

// Limiares absolutos de embarques por viagem por modal: abaixo do
// primeiro é pouco movimento, entre os dois é movimento moderado,
// acima do segundo é muito movimento.
public sealed record JaeLimiaresModal(
    string Modal, double ModeradoAPartirDe, double MuitoAPartirDe);

// Resultado da avaliação do índice de movimento de uma célula.
// FaixaMovimento e os números do índice só vêm quando todas as
// réguas passam; senão MotivoSemIndice diz qual régua barrou e a
// leitura mostra só os embarques.
public sealed record JaeIndiceMovimento(
    string? FaixaMovimento, double? EmbarquesPorViagem,
    double? ViagensPorHora, double? CoberturaGps,
    long AmostraViagens, int AmostraDiasGps, string? MotivoSemIndice);

public static class JaePerfil
{
    public static readonly string[] TiposDia =
        ["util", "sabado", "domingo", "feriado"];

    // Teto da importação: a coleta completa tem ~100 mil células; o
    // dobro ainda é agregado pequeno, acima disso é erro de coleta
    // e não entra.
    public const int MaxCelulas = 250_000;

    // Janela móvel recente: 8 a 12 semanas. Janela mais longa mistura
    // sazonalidade e serviço que já mudou (medido: 6 meses -7,6% e
    // 12 meses -10,4% contra as 8 semanas); mais curta deixa sábado,
    // domingo e feriado sem amostra. O fim da janela é o último dia
    // validado (D-1), então importação com fim velho não é janela
    // móvel, é perfil esquecido: tolerância de 14 dias na importação.
    public const int JanelaMinDias = 56;
    public const int JanelaMaxDias = 84;
    public const int JanelaFimMaxIdadeDias = 14;

    // Amostra mínima do índice: total de viagens observadas na
    // célula (não viagens por hora, que excluiria linha de intervalo
    // maior que 20 min) e dias distintos por tipo de dia viáveis na
    // janela de 8 a 12 semanas (sábado/domingo têm 8 a 12 datas,
    // feriado poucas). Abaixo disso a célula fica sem faixa.
    public const long MinViagensTotal = 20;
    public const double CoberturaMinimaGps = 0.70;

    public static int MinDiasGps(string tipoDia) => tipoDia switch
    {
        "util" => 5,
        "sabado" or "domingo" => 3,
        _ => 2
    };

    // Limiares congelados e versionados, calibrados uma única vez
    // em 2026-12-23 e nunca recalculados na importação: recalcular
    // por percentil a cada importação moveria a régua e sempre
    // haveria ~10% de células na faixa mais alta, mesmo com a
    // demanda da cidade caindo. Revisão é deliberada e troca a
    // versão. Base da calibração: distribuição de embarques/hora
    // em dia útil do perfil de 8 semanas então vigente (células
    // serviço/hora, sentidos somados: ônibus p50 125, p75 333,
    // p90 643; BRT linha p50 105, p75 330, p90 526; VLT linha p50
    // 496, p75 1089; van p50 45, p75 107), os limiares de ônibus
    // já em uso (15/35/60) colapsados nas três faixas de movimento
    // e a capacidade típica por modal (ônibus básico ~70, BRT
    // articulado 130-170, van ~20) como conferência de sanidade,
    // sem fingir ocupação: embarque por viagem ao longo do trajeto
    // passa da capacidade em linha longa por rotatividade.
    public const string LimiaresVersao = "2026-12-23-v1";

    public static readonly IReadOnlyList<JaeLimiaresModal> Limiares =
    [
        new("onibus", 20, 45),
        new("brt", 30, 70),
        new("vlt", 60, 140),
        new("van", 8, 18),
        new("metro", 150, 350)
    ];

    // Modal sem limiar calibrado não ganha faixa chutada.
    public static JaeLimiaresModal? LimiaresDoModal(string? modal)
    {
        var chave = NormalizarModal(modal);
        return Limiares.FirstOrDefault(l => l.Modal == chave);
    }

    private static string NormalizarModal(string? modal)
    {
        if (string.IsNullOrWhiteSpace(modal)) return "";
        var semAcento = new string(modal.Trim()
            .Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c)
                != UnicodeCategory.NonSpacingMark)
            .ToArray()).ToLowerInvariant();
        return semAcento;
    }

    public static bool JanelaMovelValida(DateOnly inicio, DateOnly fim)
    {
        var dias = fim.DayNumber - inicio.DayNumber + 1;
        return dias is >= JanelaMinDias and <= JanelaMaxDias;
    }

    public static string? Validar(JaeImportacao importacao) =>
        Validar(importacao, DateOnly.FromDateTime(DateTime.UtcNow));

    public static string? Validar(JaeImportacao importacao, DateOnly hoje)
    {
        if (importacao.JanelaFim < importacao.JanelaInicio)
            return "Janela inválida: fim antes do início.";
        var janelaDias = importacao.JanelaFim.DayNumber
            - importacao.JanelaInicio.DayNumber + 1;
        if (janelaDias is < JanelaMinDias or > JanelaMaxDias)
            return $"Janela de {janelaDias} dias fora da janela móvel "
                + $"de {JanelaMinDias} a {JanelaMaxDias} dias (8 a 12 semanas).";
        if (importacao.JanelaFim > hoje)
            return "Janela termina no futuro: o último dia validado é D-1.";
        if (hoje.DayNumber - importacao.JanelaFim.DayNumber
                > JanelaFimMaxIdadeDias)
            return "Janela velha demais para importar: colete a janela "
                + "móvel recente de novo.";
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
            if (celula.Passageiros < 0 || celula.Dias <= 0
                || celula.Dias > janelaDias)
                return "Passageiros negativos ou dias fora da janela.";
            // Mesmos limites das colunas da tabela: texto maior que a
            // coluna é erro de coleta e responde 400 aqui, em vez de
            // estourar no COPY com 500.
            if (celula.Servico.Length > 32 || celula.Modo.Length > 32
                || (celula.Descricao?.Length ?? 0) > 256
                || (celula.Sentido?.Length ?? 0) > 32)
                return $"Texto maior que a coluna: {celula.Servico}.";
            if (!chaves.Add((celula.Servico, celula.Modo,
                    celula.Sentido ?? "", celula.TipoDia, celula.Hora)))
                return $"Célula duplicada: {celula.Servico}/{celula.Sentido}/{celula.TipoDia}/{celula.Hora}h.";
        }
        return null;
    }

    // Estação BRT no Jaé é serviço de catraca com código próprio do
    // modo BRT (ex.: TBTIG Terminal Intermodal Gentileza, PCPTA Pedro
    // Taques); linha BRT é numérica (67, 68, 28) e serviço especial
    // com letra (ESP01, SN908, B06TMG2) não é estação. O embarque da
    // estação é o da catraca dela.
    public static bool EhEstacaoBrt(string modo, string servico)
    {
        if (!string.Equals(modo, "BRT", StringComparison.OrdinalIgnoreCase))
            return false;
        var codigo = servico.Trim().ToUpperInvariant();
        return codigo.StartsWith("PCP", StringComparison.Ordinal)
            || (codigo.Length >= 2 && codigo[0] == 'T'
                && char.IsLetter(codigo[1]));
    }

    // Casa a parada BRT do app com a estação do Jaé pelo nome, que é
    // a única chave comum entre os dois cadastros. Compara conjuntos
    // de palavras sem acento/caixa e sem os prefixos genéricos
    // ("Estação", "Terminal", "Intermodal"): igualdade vence; sem
    // ela, um conjunto contido no outro só vale se for candidato
    // único. Ambíguo ou sem candidato responde null e a tela não
    // mostra lotação, em vez de atribuir a estação errada.
    public static string? CasarEstacaoBrt(string nomeParada,
        IEnumerable<(string Codigo, string Nome)> estacoes)
    {
        var alvo = PalavrasDoNome(nomeParada);
        if (alvo.Count == 0) return null;
        var lista = estacoes
            .Select(e => (e.Codigo, Palavras: PalavrasDoNome(e.Nome)))
            .Where(e => e.Palavras.Count > 0)
            .ToArray();
        var exatas = lista.Where(e => e.Palavras.SetEquals(alvo)).ToArray();
        if (exatas.Length == 1) return exatas[0].Codigo;
        if (exatas.Length > 1) return null;
        var contidas = lista
            .Where(e => e.Palavras.IsSubsetOf(alvo)
                || alvo.IsSubsetOf(e.Palavras))
            .ToArray();
        return contidas.Length == 1 ? contidas[0].Codigo : null;
    }


    // O mesmo serviço pode vir classificado em dois modos no Jaé:
    // alimentadora cadastrada como ônibus aparece como BRT (28, 67,
    // 68, com resíduo de 1-2 embarques no modo ônibus) e o ESP01,
    // cadastrado como ônibus, só existe como BRT. Filtrar só pelo
    // modal do cadastro deixava essas linhas sem perfil ou com o
    // resíduo zerado. Célula do outro modo (ônibus x BRT) só entra
    // quando é o mesmo serviço: com célula do modal do cadastro, a
    // descrição precisa ser a mesma dela; sem nenhuma, precisa
    // casar com o nome da linha. Código igual com descrição
    // diferente é outra linha (BRT 10 x ônibus 010, BRT 14 x 014)
    // e continua fora.
    public static IReadOnlyList<JaeCelula> CombinarCelulasLinha(
        string nomeLinha, IReadOnlyList<JaeCelula> doModal,
        IReadOnlyList<JaeCelula> doOutroModal)
    {
        if (doOutroModal.Count == 0) return doModal;
        var referencias = doModal.Count > 0
            ? doModal.Select(c => c.Descricao).Distinct().ToArray()
            : [nomeLinha];
        var doMesmoServico = doOutroModal
            .Where(c => referencias.Any(r =>
                MesmoServico(c.Descricao, r)))
            .ToArray();
        return doMesmoServico.Length == 0
            ? doModal
            : [.. doModal, .. doMesmoServico];
    }

    private static bool MesmoServico(string descricaoA, string descricaoB)
    {
        var a = PalavrasDoNome(descricaoA);
        var b = PalavrasDoNome(descricaoB);
        return a.Count > 0 && b.Count > 0
            && (a.IsSubsetOf(b) || b.IsSubsetOf(a));
    }

    private static HashSet<string> PalavrasDoNome(string nome)
    {
        // Parada de terminal no cadastro vem com a plataforma depois
        // de "::" ("Terminal Alvorada :: Plataforma A10"); a estação
        // do Jaé não tem plataforma, e o sufixo quebrava a contenção
        // justamente nos terminais (Alvorada, Deodoro, Paulo da
        // Portela, Aroldo Melodia), deixando o sentido que começa
        // neles sem série de lotação. Só o nome antes do "::" casa.
        var semPlataforma = nome.Split("::")[0];
        var semAcento = new string(semPlataforma.Normalize(NormalizationForm.FormD)
            .Where(c => CharUnicodeInfo.GetUnicodeCategory(c)
                != UnicodeCategory.NonSpacingMark)
            .ToArray()).ToLowerInvariant();
        var genericas = new HashSet<string>
        {
            "estacao", "terminal", "intermodal", "de", "da", "do",
            "das", "dos", "e"
        };
        var romanos = new Dictionary<string, string>
        {
            ["i"] = "1", ["ii"] = "2", ["iii"] = "3"
        };
        return semAcento
            .Split([' ', '-', '/', '(', ')', '.', ','],
                StringSplitOptions.RemoveEmptyEntries)
            .Select(p => romanos.GetValueOrDefault(p, p))
            .Where(p => !genericas.Contains(p))
            .ToHashSet();
    }

    // Faixa de movimento pelos limiares absolutos congelados do
    // modal. Linguagem é de movimento de embarque, nunca de
    // ocupação: embarques por viagem não diz quanta gente está
    // dentro do veículo num ponto do trajeto.
    public static string? FaixaMovimento(string? modal,
        double embarquesPorViagem)
    {
        var limiares = LimiaresDoModal(modal);
        if (limiares is null) return null;
        return embarquesPorViagem switch
        {
            var v when v < limiares.ModeradoAPartirDe => "pouco_movimento",
            var v when v < limiares.MuitoAPartirDe => "moderado_movimento",
            _ => "muito_movimento"
        };
    }

    // Compatibilidade com o contrato anterior (faixa/nivelLotacao):
    // mesmo significado qualitativo, nome antigo. Cliente novo usa
    // faixaMovimento.
    public static string? FaixaCompativel(string? faixaMovimento) =>
        faixaMovimento switch
        {
            "pouco_movimento" => "tranquilo",
            "moderado_movimento" => "moderado",
            "muito_movimento" => "cheio",
            _ => null
        };

    // Avalia o índice de uma célula. viagens só pode vir de datas
    // dentro da janela Jaé (quem consulta filtra); diasEsperados é
    // quantas datas daquele tipo de dia a janela tem segundo o
    // perfil, e a cobertura GPS é a fração dessas datas com viagem
    // observada na célula. Cobertura baixa esconde o índice:
    // viagem não detectada encolhe o denominador e inventaria
    // "muito movimento". Feriado não tem viagens classificadas por
    // feriado na coleta GPS (tipo de dia lá é util/sabado/domingo),
    // então feriado fica só com embarques.
    public static JaeIndiceMovimento AvaliarIndice(string? modal,
        string tipoDia, double embarquesDia, JaeViagensCelula? viagens,
        int diasEsperados)
    {
        JaeIndiceMovimento Sem(string motivo, double? cobertura = null) =>
            new(null, null, null, cobertura,
                viagens?.ViagensTotal ?? 0, viagens?.DiasObservados ?? 0,
                motivo);

        if (LimiaresDoModal(modal) is null)
            return Sem("sem_limiar_modal");
        if (tipoDia == "feriado")
            return Sem("sem_viagens_mesmas_datas");
        if (viagens is null || viagens.ViagensTotal <= 0
                || viagens.DiasObservados <= 0)
            return Sem("sem_viagens_mesmas_datas");
        var cobertura = diasEsperados > 0
            ? Math.Min(1.0, (double)viagens.DiasObservados / diasEsperados)
            : 0;
        if (viagens.ViagensTotal < MinViagensTotal
                || viagens.DiasObservados < MinDiasGps(tipoDia))
            return Sem("amostra_insuficiente", Math.Round(cobertura, 3));
        if (cobertura < CoberturaMinimaGps)
            return Sem("cobertura_gps_baixa", Math.Round(cobertura, 3));
        var viagensPorHora = (double)viagens.ViagensTotal
            / viagens.DiasObservados;
        var porViagem = embarquesDia / viagensPorHora;
        return new JaeIndiceMovimento(
            FaixaMovimento(modal, porViagem),
            Math.Round(porViagem, 1), Math.Round(viagensPorHora, 2),
            Math.Round(cobertura, 3),
            viagens.ViagensTotal, viagens.DiasObservados, null);
    }
}
