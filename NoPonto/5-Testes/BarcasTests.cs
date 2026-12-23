using System.Text.Json;
using NetTopologySuite.Geometries;
using NoPonto.Application.Barcas;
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
        Assert.Equal(5, modal.GetProperty("paradas").GetArrayLength());
        var linhas = modal.GetProperty("linhas").EnumerateArray().ToArray();
        Assert.Equal(["BARCA-ARARIBOIA", "BARCA-CHARITAS", "BARCA-PAQUETA", "BARCA-COCOTA"],
            linhas.Select(x => x.GetProperty("codigo").GetString()!).ToArray());
        Assert.Equal([5.00m, 7.70m, 5.00m, 5.00m],
            linhas.Select(x => x.GetProperty("tarifa").GetDecimal()).ToArray());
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
}
