using Microsoft.EntityFrameworkCore;

namespace NoPonto.Application.TremSchedule;

// Grade publica do trem a partir da RailSchedule ativa da linha: saidas
// programadas de uma estacao num sentido, no mesmo contrato da grade das
// barcas. Sem versao ativa nao ha grade publicada e a resposta e 404;
// horario nunca e inventado a partir de primeiro/ultimo trem.
public sealed record TremGradeSaida(DateTimeOffset SaidaUtc,
    DateTimeOffset ChegadaPrevistaUtc, Guid DestinoParadaId,
    string? DestinoParadaCodigo, Guid? PadraoVersaoId, int DuracaoMinutos);

public sealed record TremGradeDia(string CodigoLinha, string NomeLinha,
    string OrigemParadaCodigo, string? DestinoParadaCodigo,
    IReadOnlyList<string> DestinosParadaCodigos, DateOnly DataLocal,
    string TipoDia, IReadOnlyList<TremGradeSaida> Saidas,
    int DuracaoMinutos, int DuracaoMinimaMinutos, int DuracaoMaximaMinutos,
    Guid GradeVersaoId, string GradeFonte, DateTimeOffset GradeImportadaEmUtc);

public enum TremGradeStatus { Ok, NaoEncontrada, Ambiguo }

public sealed record TremGradeResultado(TremGradeStatus Status,
    TremGradeDia? Grade, string? Mensagem)
{
    public static TremGradeResultado NaoEncontrada(string mensagem) =>
        new(TremGradeStatus.NaoEncontrada, null, mensagem);
    public static TremGradeResultado Ambiguo(string mensagem) =>
        new(TremGradeStatus.Ambiguo, null, mensagem);
}

public interface ITremGradeService
{
    Task<TremGradeResultado> GradeAsync(string linha, string origem,
        Guid? padraoVersaoId, Guid? sentidoId, DateTimeOffset agoraUtc,
        CancellationToken ct = default);
}

public sealed class TremGradeService(TransporteDbContext db,
    IExpectedRunService expectedRuns) : ITremGradeService
{
    public const string Fonte = "grade_programada";
    public const string Observacao =
        "Horarios programados da grade ativa da linha; nao e tempo real " +
        "e nao considera feriados nem alteracoes operacionais.";
    private static readonly TimeZoneInfo Zona =
        TimeZoneInfo.FindSystemTimeZoneById(ExpectedRunService.TimeZoneId);

    public async Task<TremGradeResultado> GradeAsync(string linha, string origem,
        Guid? padraoVersaoId, Guid? sentidoIdInformado, DateTimeOffset agoraUtc,
        CancellationToken ct = default)
    {
        var linhaBusca = linha.Trim().ToUpperInvariant();
        var linhaTrem = await db.Linhas.AsNoTracking()
            .Where(x => x.Modal.Nome == "Trem"
                && (x.Codigo == linhaBusca || x.Codigo == "TREM-" + linhaBusca
                    || x.Nome.ToUpper() == linhaBusca))
            .Select(x => new { x.Id, x.Codigo, x.Nome })
            .FirstOrDefaultAsync(ct);
        if (linhaTrem is null)
            return TremGradeResultado.NaoEncontrada(
                $"Sem grade para a linha {linha} saindo de {origem}.");

        var origemBusca = origem.Trim().ToUpperInvariant();
        var estacao = await db.Paradas.AsNoTracking()
            .Where(x => x.Codigo.ToUpper() == origemBusca)
            .OrderByDescending(x => x.Modal != null && x.Modal.Nome == "Trem")
            .Select(x => new { x.Id, x.Codigo })
            .FirstOrDefaultAsync(ct);
        if (estacao is null)
            return TremGradeResultado.NaoEncontrada(
                $"Sem grade para a linha {linha} saindo de {origem}.");

        // O padrao selecionado na tela resolve o sentido; a grade traz
        // todas as saidas da estacao nesse sentido (parador, expresso e
        // partida curta), que e o intervalo real de quem esta na estacao.
        Guid? sentidoId = null;
        if (padraoVersaoId is { } padraoId)
        {
            var padrao = await db.PadroesVersoes.AsNoTracking()
                .Where(x => x.Id == padraoId)
                .Select(x => new
                {
                    x.PadraoOperacional.SentidoId,
                    x.PadraoOperacional.Sentido.LinhaId,
                })
                .FirstOrDefaultAsync(ct);
            if (padrao is null || padrao.LinhaId != linhaTrem.Id)
                return TremGradeResultado.NaoEncontrada(
                    $"Sem grade para a linha {linha} saindo de {origem}.");
            sentidoId = padrao.SentidoId;
        }
        if (sentidoIdInformado is { } sentidoInformado)
        {
            var sentidoDaLinha = await db.Sentidos.AsNoTracking()
                .AnyAsync(x => x.Id == sentidoInformado
                    && x.LinhaId == linhaTrem.Id, ct);
            if (!sentidoDaLinha)
                return TremGradeResultado.NaoEncontrada(
                    $"Sem grade para a linha {linha} saindo de {origem}.");
            if (sentidoId is { } doPadrao && doPadrao != sentidoInformado)
                return TremGradeResultado.Ambiguo(
                    "padraoVersaoId e sentidoId apontam para sentidos " +
                    "diferentes; informe apenas um deles.");
            sentidoId = sentidoInformado;
        }

        var versao = await db.RailScheduleVersions.AsNoTracking()
            .Where(x => x.LineId == linhaTrem.Id && x.IsActive)
            .Select(x => new { x.Id, x.SourceName, x.ImportedAtUtc })
            .FirstOrDefaultAsync(ct);
        if (versao is null)
            return TremGradeResultado.NaoEncontrada(
                $"Sem grade publicada para a linha {linhaTrem.Codigo}.");

        // Dia de servico de hoje no fuso do Rio; sem saida hoje, o proximo
        // dia com grade, como nas barcas.
        var hoje = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(agoraUtc, Zona).DateTime);
        for (var dia = hoje; dia <= hoje.AddDays(7); dia = dia.AddDays(1))
        {
            var materializado = await expectedRuns
                .MaterializeServiceDayAsync(linhaTrem.Id, dia, ct);
            if (materializado is null) break;
            var (status, saidas) = SelecionarSaidas(
                materializado.Runs, estacao.Id, sentidoId);
            if (status == TremGradeStatus.Ambiguo)
                return TremGradeResultado.Ambiguo(
                    $"A estacao {origem} tem saidas nos dois sentidos da " +
                    $"linha {linhaTrem.Codigo}; informe padraoVersaoId " +
                    "ou sentidoId para escolher o sentido.");
            if (saidas.Count == 0) continue;

            var destinoIds = saidas.Select(x => x.DestinoParadaId)
                .Distinct().ToArray();
            var codigosDestino = await db.Paradas.AsNoTracking()
                .Where(x => destinoIds.Contains(x.Id))
                .Select(x => new { x.Id, x.Codigo })
                .ToDictionaryAsync(x => x.Id, x => x.Codigo, ct);
            var saidasComDestino = saidas.Select(x => x with
            {
                DestinoParadaCodigo = codigosDestino.GetValueOrDefault(
                    x.DestinoParadaId),
            }).ToArray();
            var destinos = saidasComDestino
                .Select(x => x.DestinoParadaCodigo)
                .Where(x => x is not null).Select(x => x!)
                .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .ToArray();
            var duracoes = saidasComDestino.Select(x => x.DuracaoMinutos)
                .Order().ToArray();
            return new(TremGradeStatus.Ok, new TremGradeDia(
                linhaTrem.Codigo, linhaTrem.Nome, estacao.Codigo,
                destinos.Length == 1 ? destinos[0] : null, destinos,
                dia, TipoDia(dia), saidasComDestino,
                Mediana(duracoes), duracoes[0], duracoes[^1],
                versao.Id, versao.SourceName, versao.ImportedAtUtc), null);
        }
        return TremGradeResultado.NaoEncontrada(
            $"Sem grade para a linha {linha} saindo de {origem}.");
    }

    // Saidas da estacao: parada programada nela que nao e o terminal da
    // viagem. Sem sentido definido, so aceita quando as saidas sao de um
    // sentido so (estacao terminal); estacao intermediaria nos dois
    // sentidos e ambigua e pede o padrao selecionado.
    internal static (TremGradeStatus Status, IReadOnlyList<TremGradeSaida> Saidas)
        SelecionarSaidas(IReadOnlyList<ExpectedRun> runs, Guid estacaoId,
            Guid? sentidoId)
    {
        var candidatas = new List<(Guid SentidoId, TremGradeSaida Saida)>();
        foreach (var run in runs)
        {
            if (sentidoId is { } sentido && run.SentidoId != sentido) continue;
            var parada = run.Stops.FirstOrDefault(
                x => x.ParadaId == estacaoId && !x.IsTerminal);
            if (parada is null) continue;
            candidatas.Add((run.SentidoId, new TremGradeSaida(
                parada.ExpectedAt.ToUniversalTime(),
                run.ExpectedArrivalAt.ToUniversalTime(),
                run.TerminalStationId, null, run.MappedPadraoVersaoId,
                Math.Max(0, (int)Math.Round(
                    (run.ExpectedArrivalAt - parada.ExpectedAt).TotalMinutes)))));
        }
        if (sentidoId is null
            && candidatas.Select(x => x.SentidoId).Distinct().Count() > 1)
            return (TremGradeStatus.Ambiguo, []);
        return (TremGradeStatus.Ok, candidatas.Select(x => x.Saida)
            .OrderBy(x => x.SaidaUtc).ToArray());
    }

    internal static string TipoDia(DateOnly data) => data.DayOfWeek switch
    {
        DayOfWeek.Saturday => "sabado",
        DayOfWeek.Sunday => "domingo",
        _ => "util",
    };

    private static int Mediana(int[] ordenadas) => ordenadas.Length % 2 == 1
        ? ordenadas[ordenadas.Length / 2]
        : (int)Math.Round(
            (ordenadas[ordenadas.Length / 2 - 1]
                + ordenadas[ordenadas.Length / 2]) / 2.0);
}
