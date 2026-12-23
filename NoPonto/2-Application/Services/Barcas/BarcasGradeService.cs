using System.Text.Json;

namespace NoPonto.Application.Barcas;

// Grade versionada das barcas: horário programado curado da operadora,
// sem posição em tempo real. Faixas de intervalo (Arariboia, Charitas
// com pausa no meio do dia) e horários fixos (Paquetá, Cocotá) viram
// saídas concretas por dia de serviço no fuso do Rio.
// Grade completa de um dia de servico, para a tela de linhas mostrar
// todos os horarios com destaque na proxima saida.
public sealed record BarcasGradeDia(string CodigoLinha, string OrigemParadaCodigo,
    string DestinoParadaCodigo, DateOnly DataLocal, string TipoDia,
    IReadOnlyList<DateTimeOffset> SaidasUtc, int DuracaoMinutos);

public sealed record BarcasViagem(string CodigoLinha, string OrigemParadaCodigo,
    string DestinoParadaCodigo, DateTimeOffset SaidaUtc, DateTimeOffset ChegadaPrevistaUtc,
    int DuracaoMinutos);

public sealed class BarcasGradeService
{
    public const string Fonte = "grade_programada";
    private static readonly TimeZoneInfo Zona = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
    private static readonly Lazy<Grade> Carregada = new(Load);

    private sealed record Grade(string Versao, string Vigencia, string Fonte, string Observacao, List<LinhaGrade> Linhas);
    private sealed record LinhaGrade(string Codigo, int DuracaoMinutos, List<SentidoGrade> Sentidos);
    private sealed record SentidoGrade(string OrigemParadaCodigo, string DestinoParadaCodigo,
        Dictionary<string, DiaGrade> Dias);
    private sealed record DiaGrade(List<FaixaGrade> Faixas, List<string> Horarios);
    private sealed record FaixaGrade(string Inicio, string Fim, int IntervaloMinutos);

    public string Versao => Carregada.Value.Versao;
    public string Vigencia => Carregada.Value.Vigencia;
    public string FonteGrade => Carregada.Value.Fonte;
    public string Observacao => Carregada.Value.Observacao;
    public IReadOnlyList<string> CodigosLinhas => Carregada.Value.Linhas.Select(x => x.Codigo).ToArray();

    private static Grade Load()
    {
        var asm = typeof(BarcasGradeService).Assembly;
        var name = asm.GetManifestResourceNames()
            .Single(x => x.EndsWith("barcas-grade.json", StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(name)!;
        return JsonSerializer.Deserialize<Grade>(stream,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Grade das barcas vazia.");
    }

    internal static string TipoDia(DateOnly data) => data.DayOfWeek switch
    {
        DayOfWeek.Saturday => "sabado",
        DayOfWeek.Sunday => "domingo",
        _ => "util",
    };

    // Viagens de um sentido com saída no intervalo [deUtc, ateUtc].
    // Varre dias de serviço vizinhos para cobrir a saída 24:00 do dia
    // anterior e a primeira saída do dia seguinte.
    public IReadOnlyList<BarcasViagem> Viagens(string codigoLinha, string origemParadaCodigo,
        DateTimeOffset deUtc, DateTimeOffset ateUtc)
    {
        var linha = Carregada.Value.Linhas.FirstOrDefault(x => x.Codigo == codigoLinha);
        var sentido = linha?.Sentidos.FirstOrDefault(x => x.OrigemParadaCodigo == origemParadaCodigo);
        if (linha is null || sentido is null) return [];

        var primeiroDia = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(deUtc, Zona).DateTime).AddDays(-1);
        var ultimoDia = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(ateUtc, Zona).DateTime).AddDays(1);
        var viagens = new List<BarcasViagem>();
        for (var dia = primeiroDia; dia <= ultimoDia; dia = dia.AddDays(1))
        {
            if (!sentido.Dias.TryGetValue(TipoDia(dia), out var gradeDia)) continue;
            foreach (var minutos in MinutosSaida(gradeDia))
            {
                var saidaLocal = dia.ToDateTime(TimeOnly.MinValue).AddMinutes(minutos);
                var saidaUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(saidaLocal, DateTimeKind.Unspecified), Zona), TimeSpan.Zero);
                if (saidaUtc < deUtc || saidaUtc > ateUtc) continue;
                viagens.Add(new(linha.Codigo, sentido.OrigemParadaCodigo, sentido.DestinoParadaCodigo,
                    saidaUtc, saidaUtc.AddMinutes(linha.DuracaoMinutos), linha.DuracaoMinutos));
            }
        }
        return viagens.OrderBy(x => x.SaidaUtc).ToArray();
    }

    // Próximas saídas a partir de agora, atravessando fim de semana sem
    // operação (Charitas e Cocotá só rodam em dia útil).
    public IReadOnlyList<BarcasViagem> ProximasSaidas(string codigoLinha, string origemParadaCodigo,
        DateTimeOffset agoraUtc, int quantidade = 5)
        => Viagens(codigoLinha, origemParadaCodigo, agoraUtc, agoraUtc.AddDays(5))
            .Take(Math.Clamp(quantidade, 1, 50)).ToArray();

    // Próximas chegadas programadas numa estação de destino, incluindo
    // viagem que já saiu da origem e ainda está na travessia.
    public IReadOnlyList<BarcasViagem> ProximasChegadas(string codigoLinha, string destinoParadaCodigo,
        DateTimeOffset agoraUtc, int quantidade = 5)
    {
        var linha = Carregada.Value.Linhas.FirstOrDefault(x => x.Codigo == codigoLinha);
        var sentido = linha?.Sentidos.FirstOrDefault(x => x.DestinoParadaCodigo == destinoParadaCodigo);
        if (linha is null || sentido is null) return [];
        return Viagens(codigoLinha, sentido.OrigemParadaCodigo,
                agoraUtc.AddMinutes(-linha.DuracaoMinutos), agoraUtc.AddDays(5))
            .Where(x => x.ChegadaPrevistaUtc >= agoraUtc)
            .Take(Math.Clamp(quantidade, 1, 50)).ToArray();
    }

    // Viagens em andamento no instante: saíram e ainda não chegaram pela
    // duração média. Fora do horário de operação, nenhuma.
    public IReadOnlyList<BarcasViagem> EmAndamento(DateTimeOffset agoraUtc)
    {
        var viagens = new List<BarcasViagem>();
        foreach (var linha in Carregada.Value.Linhas)
        foreach (var sentido in linha.Sentidos)
            viagens.AddRange(Viagens(linha.Codigo, sentido.OrigemParadaCodigo,
                    agoraUtc.AddMinutes(-linha.DuracaoMinutos), agoraUtc)
                .Where(x => x.SaidaUtc <= agoraUtc && agoraUtc < x.ChegadaPrevistaUtc));
        return viagens.OrderBy(x => x.CodigoLinha).ThenBy(x => x.SaidaUtc).ToArray();
    }

    // Grade do dia de servico que contem o instante; sem operacao hoje
    // (Charitas e Cocota no fim de semana), devolve o proximo dia com
    // grade, para a tela nunca ficar vazia sem explicacao.
    public BarcasGradeDia? GradeDoDia(string codigoLinha, string origemParadaCodigo,
        DateTimeOffset agoraUtc)
    {
        var linha = Carregada.Value.Linhas.FirstOrDefault(x => x.Codigo == codigoLinha);
        var sentido = linha?.Sentidos.FirstOrDefault(x => x.OrigemParadaCodigo == origemParadaCodigo);
        if (linha is null || sentido is null) return null;
        var hoje = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(agoraUtc, Zona).DateTime);
        for (var dia = hoje; dia <= hoje.AddDays(7); dia = dia.AddDays(1))
        {
            if (!sentido.Dias.TryGetValue(TipoDia(dia), out var gradeDia)) continue;
            var saidas = MinutosSaida(gradeDia).Select(minutos =>
            {
                var local = dia.ToDateTime(TimeOnly.MinValue).AddMinutes(minutos);
                return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(
                    DateTime.SpecifyKind(local, DateTimeKind.Unspecified), Zona), TimeSpan.Zero);
            }).ToArray();
            if (saidas.Length == 0) continue;
            return new(linha.Codigo, sentido.OrigemParadaCodigo,
                sentido.DestinoParadaCodigo, dia, TipoDia(dia), saidas, linha.DuracaoMinutos);
        }
        return null;
    }

    private static IEnumerable<int> MinutosSaida(DiaGrade dia)
    {
        var minutos = new SortedSet<int>();
        foreach (var faixa in dia.Faixas)
            for (var m = ParseMinutos(faixa.Inicio); m <= ParseMinutos(faixa.Fim); m += faixa.IntervaloMinutos)
                minutos.Add(m);
        foreach (var horario in dia.Horarios) minutos.Add(ParseMinutos(horario));
        return minutos;
    }

    // "24:00" fecha o dia de serviço (meia-noite seguinte).
    private static int ParseMinutos(string horario)
    {
        var partes = horario.Split(':');
        return int.Parse(partes[0]) * 60 + int.Parse(partes[1]);
    }
}
