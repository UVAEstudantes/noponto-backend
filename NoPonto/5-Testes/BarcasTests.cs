using System.Text.Json;
using NetTopologySuite.Geometries;
using NoPonto.Application.Barcas;
using NoPonto.Application.GPS;
using NoPonto.Application.LegacyCompatibility.DTOs;
using Xunit;

namespace NoPonto.Tests;

// Barcas: grade versionada (intervalo, pausa, horários fixos), objeto
// estimado interpolado e snapshot curado da estrutura. 2026-12-22 é
// terça; horários locais do Rio são UTC-3.
public sealed class BarcasTests
{
    private readonly BarcasGradeService _grade = new();
    private static DateTimeOffset Rio(int dia, int hora, int minuto = 0)
        => new DateTimeOffset(2026, 12, dia, 0, 0, 0, TimeSpan.Zero)
            .AddHours(hora + 3).AddMinutes(minuto);

    [Fact]
    public void CharitasTemPausaNoMeioDoDiaUtil()
    {
        var proximas = _grade.ProximasSaidas("BARCA-CHARITAS", "BARCA:praca-xv", Rio(22, 12, 30));
        Assert.Equal(Rio(22, 16), proximas[0].SaidaUtc);
        Assert.Equal(Rio(22, 16, 28), proximas[0].ChegadaPrevistaUtc);
    }

    [Fact]
    public void CharitasNaoOperaFimDeSemana()
    {
        // Sexta 21:30, depois da última saída: próxima é segunda 07:00.
        var proximas = _grade.ProximasSaidas("BARCA-CHARITAS", "BARCA:praca-xv", Rio(25, 21, 30));
        Assert.Equal(Rio(28, 7), proximas[0].SaidaUtc);
    }

    [Fact]
    public void CocotaTemTresSaidasPorSentidoEmDiaUtil()
    {
        var ida = _grade.Viagens("BARCA-COCOTA", "BARCA:praca-xv", Rio(22, 0, 1), Rio(23, 0));
        var volta = _grade.Viagens("BARCA-COCOTA", "BARCA:cocota", Rio(22, 0, 1), Rio(23, 0));
        Assert.Equal([Rio(22, 17, 30), Rio(22, 18, 40), Rio(22, 19, 50)],
            ida.Select(x => x.SaidaUtc).ToArray());
        Assert.Equal([Rio(22, 7), Rio(22, 8), Rio(22, 9, 20)],
            volta.Select(x => x.SaidaUtc).ToArray());
        Assert.Empty(_grade.Viagens("BARCA-COCOTA", "BARCA:praca-xv", Rio(26, 0, 1), Rio(27, 0)));
    }

    [Fact]
    public void PaquetaGradeFixaMudaNoFimDeSemana()
    {
        var util = _grade.ProximasSaidas("BARCA-PAQUETA", "BARCA:praca-xv", Rio(22, 0, 1), 1);
        var sabado = _grade.ProximasSaidas("BARCA-PAQUETA", "BARCA:praca-xv", Rio(26, 0, 1), 1);
        Assert.Equal(Rio(22, 5, 10), util[0].SaidaUtc);
        Assert.Equal(Rio(26, 4, 30), sabado[0].SaidaUtc);
        Assert.Equal(81, util[0].DuracaoMinutos);
    }

    [Fact]
    public void ArariboiaIntervaloPorTipoDeDia()
    {
        var sabado = _grade.Viagens("BARCA-ARARIBOIA", "BARCA:praca-xv", Rio(26, 6), Rio(26, 8));
        var domingo = _grade.Viagens("BARCA-ARARIBOIA", "BARCA:praca-xv", Rio(27, 6), Rio(27, 8));
        Assert.Equal([Rio(26, 6), Rio(26, 6, 30), Rio(26, 7), Rio(26, 7, 30), Rio(26, 8)],
            sabado.Select(x => x.SaidaUtc).ToArray());
        Assert.Equal([Rio(27, 6), Rio(27, 7), Rio(27, 8)],
            domingo.Select(x => x.SaidaUtc).ToArray());
    }

    [Fact]
    public void ForaDeOperacaoNenhumaViagemEmAndamento()
    {
        Assert.Empty(_grade.EmAndamento(Rio(22, 3)));
        var emAndamento = _grade.EmAndamento(Rio(22, 18, 10));
        Assert.NotEmpty(emAndamento);
        Assert.All(emAndamento, x =>
        {
            Assert.True(x.SaidaUtc <= Rio(22, 18, 10));
            Assert.True(x.ChegadaPrevistaUtc > Rio(22, 18, 10));
        });
    }

    [Fact]
    public void ProximasChegadasIncluiViagemJaSaida()
    {
        // Paquetá saiu 17:30, chega 18:51: às 18:10 ela é a próxima chegada.
        var chegadas = _grade.ProximasChegadas("BARCA-PAQUETA", "BARCA:paqueta", Rio(22, 18, 10));
        Assert.Equal(Rio(22, 18, 51), chegadas[0].ChegadaPrevistaUtc);
    }

    [Fact]
    public void InterpolacaoNoMeioDaPolilinha()
    {
        var coords = new[] { new Coordinate(0, 0), new Coordinate(0.01, 0), new Coordinate(0.02, 0) };
        var (lon, lat, bearing) = BarcasVeiculosService.Interpolar(coords, 0.5);
        Assert.Equal(0.01, lon, 6);
        Assert.Equal(0, lat, 6);
        Assert.Equal(90, bearing, 3);
        Assert.Equal(0, BarcasVeiculosService.Interpolar(coords, -1).Lon, 6);
        Assert.Equal(0.02, BarcasVeiculosService.Interpolar(coords, 2).Lon, 6);
    }

    [Fact]
    public void OrdemEstimadaDistingueSentidosComSaidaNoMesmoMinuto()
    {
        // Ida e volta da Arariboia saem no mesmo minuto por intervalo:
        // sem a origem na ordem, as duas barcas colapsavam numa só no
        // cliente, que deduplica por ordem.
        var saida = Rio(22, 18);
        var ida = new BarcasViagem("BARCA-ARARIBOIA", "BARCA:praca-xv",
            "BARCA:praca-arariboia", saida, saida.AddMinutes(22), 22);
        var volta = new BarcasViagem("BARCA-ARARIBOIA", "BARCA:praca-arariboia",
            "BARCA:praca-xv", saida, saida.AddMinutes(22), 22);
        Assert.Equal("estimado:BARCA-ARARIBOIA:praca-xv:202612222100",
            BarcasVeiculosService.OrdemEstimada(ida));
        Assert.NotEqual(BarcasVeiculosService.OrdemEstimada(ida),
            BarcasVeiculosService.OrdemEstimada(volta));
        // Estável entre ciclos: mesma viagem, mesma ordem.
        Assert.Equal(BarcasVeiculosService.OrdemEstimada(ida),
            BarcasVeiculosService.OrdemEstimada(ida with { }));
    }

    [Fact]
    public void SignalRPreservaFonteEEstimadoDaBarca()
    {
        // O rotulo de estimativa precisa atravessar o SignalR: sem ele
        // a barca chegava ao mapa como se fosse posicao medida.
        var dto = FrontendLegacyPosicaoSignalRDto.From(new PosicaoVeiculoDto
        {
            Ordem = "estimado:BARCA-ARARIBOIA:praca-xv:202612222100",
            CodigoLinha = "BARCA-ARARIBOIA", TipoRota = "barca",
            Fonte = BarcasGradeService.Fonte, Estimado = true,
            TimestampGps = Rio(22, 18, 10), TimestampServidor = Rio(22, 18, 10),
        });
        Assert.Equal("grade_programada", dto.Fonte);
        Assert.True(dto.Estimado);
        var json = JsonSerializer.Serialize(dto, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Contains("\"fonte\":\"grade_programada\"", json);
        Assert.Contains("\"estimado\":true", json);

        var gps = FrontendLegacyPosicaoSignalRDto.From(new PosicaoVeiculoDto
        {
            Ordem = "A12345", CodigoLinha = "838", TipoRota = "onibus",
            TimestampGps = Rio(22, 18, 10), TimestampServidor = Rio(22, 18, 10),
        });
        Assert.Null(gps.Fonte);
        Assert.False(gps.Estimado);
    }

    [Fact]
    public void SnapshotTemModalLinhasEstacoesETarifasPorLinha()
    {
        var asm = typeof(BarcasGradeService).Assembly;
        var name = asm.GetManifestResourceNames()
            .Single(x => x.EndsWith("barcas.json", StringComparison.Ordinal));
        using var stream = asm.GetManifestResourceStream(name)!;
        using var doc = JsonDocument.Parse(stream);
        var modal = doc.RootElement.GetProperty("modais")[0];
        Assert.Equal("Barcas", modal.GetProperty("modal").GetString());
        Assert.Equal("barca", modal.GetProperty("tipoRota").GetString());
        Assert.Equal(8, modal.GetProperty("paradas").GetArrayLength());
        var linhas = modal.GetProperty("linhas").EnumerateArray().ToArray();
        Assert.Equal(["BARCA-ARARIBOIA", "BARCA-CHARITAS", "BARCA-PAQUETA", "BARCA-COCOTA",
                "BARCA-MANGARATIBA-ILHA-GRANDE", "BARCA-ANGRA-ILHA-GRANDE"],
            linhas.Select(x => x.GetProperty("codigo").GetString()!).ToArray());
        Assert.Equal([5.00m, 7.70m, 5.00m, 5.00m, 20.50m, 20.50m],
            linhas.Select(x => x.GetProperty("tarifa").GetDecimal()).ToArray());
        Assert.All(linhas.Skip(4), linha => Assert.Contains("(Turística)",
            linha.GetProperty("nome").GetString()));
        Assert.All(linhas, linha =>
        {
            var sentidos = linha.GetProperty("sentidos").EnumerateArray().ToArray();
            Assert.Equal(2, sentidos.Length);
            Assert.All(sentidos, sentido =>
            {
                Assert.Equal(2, sentido.GetProperty("paradas").GetArrayLength());
                Assert.True(sentido.GetProperty("geometria").GetArrayLength() >= 4);
            });
        });
    }

    [Fact]
    public void MangaratibaUmaSaidaPorDiaTodosOsDias()
    {
        // Turística da Costa Verde: 08:00 de Mangaratiba e 17:30 do
        // Abraão, dia útil e fim de semana, travessia de até 110 min.
        foreach (var dia in new[] { 22, 26, 27 })
        {
            var ida = _grade.ProximasSaidas("BARCA-MANGARATIBA-ILHA-GRANDE",
                "BARCA:mangaratiba", Rio(dia, 0, 1), 1);
            Assert.Equal(Rio(dia, 8), ida[0].SaidaUtc);
            Assert.Equal(Rio(dia, 9, 50), ida[0].ChegadaPrevistaUtc);
            Assert.Equal(110, ida[0].DuracaoMinutos);
            var volta = _grade.ProximasSaidas("BARCA-MANGARATIBA-ILHA-GRANDE",
                "BARCA:abraao", Rio(dia, 0, 1), 1);
            Assert.Equal(Rio(dia, 17, 30), volta[0].SaidaUtc);
            Assert.Equal("BARCA:mangaratiba", volta[0].DestinoParadaCodigo);
        }
        // Depois da saída das 08:00, a próxima é a do dia seguinte.
        var proxima = _grade.ProximasSaidas("BARCA-MANGARATIBA-ILHA-GRANDE",
            "BARCA:mangaratiba", Rio(22, 8, 1), 1);
        Assert.Equal(Rio(23, 8), proxima[0].SaidaUtc);
    }

    [Fact]
    public void AngraSaiMaisCedoNoFimDeSemana()
    {
        // Turística da Costa Verde: Angra 15:30 em dia útil e 13:30 no
        // fim de semana (feriado segue domingo); volta do Abraão às
        // 10:00 todos os dias.
        var util = _grade.ProximasSaidas("BARCA-ANGRA-ILHA-GRANDE",
            "BARCA:angra-dos-reis", Rio(22, 0, 1), 1);
        Assert.Equal(Rio(22, 15, 30), util[0].SaidaUtc);
        Assert.Equal(Rio(22, 17, 20), util[0].ChegadaPrevistaUtc);
        foreach (var dia in new[] { 26, 27 })
        {
            var fimDeSemana = _grade.ProximasSaidas("BARCA-ANGRA-ILHA-GRANDE",
                "BARCA:angra-dos-reis", Rio(dia, 0, 1), 1);
            Assert.Equal(Rio(dia, 13, 30), fimDeSemana[0].SaidaUtc);
        }
        foreach (var dia in new[] { 22, 26, 27 })
        {
            var volta = _grade.ProximasSaidas("BARCA-ANGRA-ILHA-GRANDE",
                "BARCA:abraao", Rio(dia, 0, 1), 1);
            Assert.Equal(Rio(dia, 10), volta[0].SaidaUtc);
            Assert.Equal("BARCA:angra-dos-reis", volta[0].DestinoParadaCodigo);
            Assert.Equal(110, volta[0].DuracaoMinutos);
        }
    }
}
