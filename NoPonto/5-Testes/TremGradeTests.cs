using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using NoPonto.API.Controllers;
using NoPonto.Application.TremSchedule;
using Xunit;

namespace NoPonto.Tests;

// Grade publica do trem: saidas programadas da estacao no sentido, a
// partir dos runs da RailSchedule ativa. 2026-12-23 e quarta; horarios
// locais do Rio sao UTC-3.
public sealed class TremGradeTests
{
    private static readonly Guid Central = Guid.NewGuid();
    private static readonly Guid CampoGrande = Guid.NewGuid();
    private static readonly Guid SantaCruz = Guid.NewGuid();
    private static readonly Guid Ida = Guid.NewGuid();
    private static readonly Guid Volta = Guid.NewGuid();

    private static DateTimeOffset Rio(int hora, int minuto = 0) =>
        new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero)
            .AddHours(hora + 3).AddMinutes(minuto);

    private static ExpectedRun Run(Guid sentido, params (Guid Estacao, int Hora, int Minuto)[] paradas)
    {
        var stops = paradas.Select((parada, indice) => new ExpectedStop(
            Guid.NewGuid(), parada.Estacao, indice + 1, indice + 1,
            Rio(parada.Hora, parada.Minuto), indice == 0,
            indice == paradas.Length - 1)).ToArray();
        return new ExpectedRun(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), sentido, new DateOnly(2026, 12, 23),
            stops[0].ExpectedAt, stops[^1].ExpectedAt,
            paradas[0].Estacao, paradas[^1].Estacao, false, false,
            Guid.NewGuid(), "EXACT", ExpectedRunService.ExpectedState, stops);
    }

    [Fact]
    public void TerminalSoTrazSaidasDoSentidoQueParteDele()
    {
        // Central: ida parte dela; volta termina nela e nao e saida.
        var runs = new[]
        {
            Run(Ida, (Central, 6, 0), (CampoGrande, 6, 40), (SantaCruz, 7, 10)),
            Run(Ida, (Central, 6, 20), (SantaCruz, 7, 5)),
            Run(Volta, (SantaCruz, 5, 30), (CampoGrande, 6, 0), (Central, 6, 45)),
        };
        var (status, saidas) = TremGradeService.SelecionarSaidas(runs, Central, null);
        Assert.Equal(TremGradeStatus.Ok, status);
        Assert.Equal([Rio(6), Rio(6, 20)], saidas.Select(x => x.SaidaUtc).ToArray());
        Assert.All(saidas, x => Assert.Equal(SantaCruz, x.DestinoParadaId));
        Assert.Equal([70, 45], saidas.Select(x => x.DuracaoMinutos).ToArray());
    }

    [Fact]
    public void EstacaoIntermediariaSemSentidoEhAmbigua()
    {
        var runs = new[]
        {
            Run(Ida, (Central, 6, 0), (CampoGrande, 6, 40), (SantaCruz, 7, 10)),
            Run(Volta, (SantaCruz, 6, 0), (CampoGrande, 6, 30), (Central, 7, 15)),
        };
        var (status, saidas) =
            TremGradeService.SelecionarSaidas(runs, CampoGrande, null);
        Assert.Equal(TremGradeStatus.Ambiguo, status);
        Assert.Empty(saidas);

        // Com o sentido do padrao selecionado, so as saidas dele, com o
        // horario programado na estacao e duracao ate o terminal.
        var (statusIda, saidasIda) =
            TremGradeService.SelecionarSaidas(runs, CampoGrande, Ida);
        Assert.Equal(TremGradeStatus.Ok, statusIda);
        var saida = Assert.Single(saidasIda);
        Assert.Equal(Rio(6, 40), saida.SaidaUtc);
        Assert.Equal(30, saida.DuracaoMinutos);
    }

    [Fact]
    public void PartidaCurtaEntraComDestinoProprio()
    {
        var runs = new[]
        {
            Run(Ida, (Central, 6, 0), (CampoGrande, 6, 40), (SantaCruz, 7, 10)),
            Run(Ida, (Central, 6, 10), (CampoGrande, 6, 50)),
        };
        var (status, saidas) = TremGradeService.SelecionarSaidas(runs, Central, null);
        Assert.Equal(TremGradeStatus.Ok, status);
        Assert.Equal([SantaCruz, CampoGrande],
            saidas.Select(x => x.DestinoParadaId).ToArray());
    }

    [Theory]
    [InlineData(2026, 12, 23, "util")]
    [InlineData(2026, 12, 26, "sabado")]
    [InlineData(2026, 12, 27, "domingo")]
    public void TipoDiaSegueContratoDasBarcas(int ano, int mes, int dia, string tipo) =>
        Assert.Equal(tipo, TremGradeService.TipoDia(new DateOnly(ano, mes, dia)));

    private sealed class GradeFake(TremGradeResultado resultado) : ITremGradeService
    {
        public Task<TremGradeResultado> GradeAsync(string linha, string origem,
            Guid? padraoVersaoId, Guid? sentidoId, DateTimeOffset agoraUtc,
            CancellationToken ct = default) => Task.FromResult(resultado);
    }

    private static TremController Controller(TremGradeResultado resultado) =>
        new(new GradeFake(resultado), TimeProvider.System);

    [Fact]
    public async Task ContratoIgualAoDasBarcasComExtras()
    {
        var grade = new TremGradeDia("TREM-SANTA-CRUZ", "Santa Cruz",
            "TREM-central", "TREM-santa-cruz", ["TREM-santa-cruz"],
            new DateOnly(2026, 12, 23), "util",
            [new TremGradeSaida(Rio(6), Rio(7, 10), SantaCruz,
                "TREM-santa-cruz", Guid.NewGuid(), 70)],
            70, 70, 70, Guid.NewGuid(), "Santa Cruz reconstructed schedule V1",
            Rio(0));
        var resposta = await Controller(new(TremGradeStatus.Ok, grade, null))
            .Grade("TREM-SANTA-CRUZ", "TREM-central", null, null, default);
        var ok = Assert.IsType<OkObjectResult>(resposta);
        var json = JsonSerializer.Serialize(ok.Value,
            new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var documento = JsonDocument.Parse(json);
        var raiz = documento.RootElement;
        Assert.Equal("2026-12-23", raiz.GetProperty("dataLocal").GetString());
        Assert.Equal("util", raiz.GetProperty("tipoDia").GetString());
        Assert.Equal(70, raiz.GetProperty("duracaoMinutos").GetInt32());
        Assert.Equal(Rio(6), raiz.GetProperty("saidasUtc")[0].GetDateTimeOffset());
        Assert.False(string.IsNullOrWhiteSpace(
            raiz.GetProperty("observacao").GetString()));
        Assert.Equal("grade_programada", raiz.GetProperty("fonte").GetString());
    }

    [Fact]
    public async Task SemGradePublicadaResponde404EAmbiguo400()
    {
        var naoEncontrada = await Controller(
                TremGradeResultado.NaoEncontrada("Sem grade publicada."))
            .Grade("TREM-JAPERI", "TREM-central", null, null, default);
        Assert.IsType<NotFoundObjectResult>(naoEncontrada);

        var ambiguo = await Controller(
                TremGradeResultado.Ambiguo("Informe padraoVersaoId."))
            .Grade("TREM-SANTA-CRUZ", "TREM-campo-grande", null, null, default);
        Assert.IsType<BadRequestObjectResult>(ambiguo);

        var semParametro = await Controller(
                TremGradeResultado.NaoEncontrada("x"))
            .Grade(" ", "TREM-central", null, null, default);
        Assert.IsType<BadRequestObjectResult>(semParametro);
    }
}
