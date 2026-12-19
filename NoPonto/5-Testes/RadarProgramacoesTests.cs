using NoPonto.Application.Radar;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

public sealed class RadarProgramacoesTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-16T00:00:00Z");
    private static RadarAgendaHorario Weekly(int hour, int minute = 0, DayOfWeek day = DayOfWeek.Monday,
        string zone = "America/Sao_Paulo") => new(zone, new(hour, minute), null, [day]);

    [Fact]
    public void RecorrenciaPreservaHoraLocalEPulaOcorrenciaJaExecutada()
    {
        var agenda = Weekly(8);
        var first = agenda.Proxima(Now);
        Assert.Equal(DateTimeOffset.Parse("2026-11-16T11:00:00Z"), first);
        Assert.Equal(DateTimeOffset.Parse("2026-11-23T11:00:00Z"), agenda.Proxima(first!.Value));
    }

    [Fact]
    public void DataUnicaNaoRepete()
    {
        var agenda = new RadarAgendaHorario("America/Sao_Paulo", new(8, 0), new(2026, 11, 16), []);
        Assert.Equal(DateTimeOffset.Parse("2026-11-16T11:00:00Z"), agenda.Proxima(Now));
        Assert.Null(agenda.Proxima(DateTimeOffset.Parse("2026-11-16T11:00:00Z")));
    }

    [Theory]
    [InlineData("2027-03-14", "02:30", null)]
    [InlineData("2027-11-07", "01:30", "2027-11-07T05:30:00Z")]
    public void HorarioDeVeraoPulaInexistenteEEscolhePrimeiraOcorrencia(string day, string hour, string? expected)
    {
        var agenda = new RadarAgendaHorario("America/New_York", TimeOnly.Parse(hour), DateOnly.Parse(day), []);
        Assert.Equal(expected is null ? (DateTimeOffset?)null : DateTimeOffset.Parse(expected), agenda.Proxima(Now));
    }

    [Fact]
    public void CalendarioRejeitaFusoEDiasInvalidos()
    {
        Assert.Equal(400, Assert.Throws<RadarException>(() => Weekly(8, zone: "inexistente").Proxima(Now)).Status);
        Assert.Throws<RadarException>(() => (Weekly(8) with { Dias = [] }).Proxima(Now));
        Assert.Throws<RadarException>(() => (Weekly(8) with { Dias = [(DayOfWeek)7] }).Proxima(Now));
        Assert.Throws<RadarException>(() => (Weekly(8) with { Dias = [DayOfWeek.Monday, DayOfWeek.Monday] }).Proxima(Now));
    }

    [Theory]
    [InlineData(8, 59, true)]
    [InlineData(9, 0, false)]
    [InlineData(7, 1, true)]
    [InlineData(7, 0, false)]
    public void SobreposicaoRespeitaJanelaAbertaDeUmaHora(int hour, int minute, bool overlaps)
        => Assert.Equal(overlaps, RadarAgendaConflitos.Sobrepoe(Weekly(8), Weekly(hour, minute), Now));

    [Fact]
    public void SobreposicaoCruzaMeiaNoiteESemana()
    {
        Assert.True(RadarAgendaConflitos.Sobrepoe(Weekly(23, 45, DayOfWeek.Sunday), Weekly(0, 15), Now));
        Assert.False(RadarAgendaConflitos.Sobrepoe(Weekly(23, 45, DayOfWeek.Sunday), Weekly(0, 45), Now));
    }

    [Fact]
    public void DataUnicaComparaInstantesEntreFusos()
    {
        var unica = new RadarAgendaHorario("Etc/UTC", new(11, 30), new(2026, 11, 16), []);
        Assert.True(RadarAgendaConflitos.Sobrepoe(unica, Weekly(8), Now));
        Assert.False(RadarAgendaConflitos.Sobrepoe(unica with { Hora = new(12, 0) }, Weekly(8), Now));
        Assert.False(RadarAgendaConflitos.Sobrepoe(unica, Weekly(8, day: DayOfWeek.Tuesday), Now));
    }

    [Fact]
    public void IdentidadeDaOcorrenciaEstavelEIndependenteDoOffset()
    {
        var programacao = Guid.NewGuid();
        var first = RadarProgramacoesExecutor.SessaoId(programacao, Now);
        Assert.Equal(first, RadarProgramacoesExecutor.SessaoId(programacao, Now.ToOffset(TimeSpan.FromHours(-3))));
        Assert.NotEqual(first, RadarProgramacoesExecutor.SessaoId(programacao, Now.AddDays(7)));
        Assert.NotEqual(first, RadarProgramacoesExecutor.SessaoId(Guid.NewGuid(), Now));
    }

    [Fact]
    public void PrazoDeInicioRespeitaJanelaERestanteMinimo()
    {
        var ocorrencia = Now.AddHours(1);
        Assert.Equal(ocorrencia.AddMinutes(15),
            RadarOcorrenciaResultado.PrazoInicio(ocorrencia, 15));
        // Janela maior que o restante util: nao inicia com menos de 5 min.
        Assert.Equal(ocorrencia.AddMinutes(55),
            RadarOcorrenciaResultado.PrazoInicio(ocorrencia, 55));
        Assert.Equal(TimeSpan.FromMinutes(1), RadarOcorrenciaResultado.EsperaRetry(1));
        Assert.Equal(TimeSpan.FromMinutes(2), RadarOcorrenciaResultado.EsperaRetry(2));
        Assert.Equal(TimeSpan.FromMinutes(4), RadarOcorrenciaResultado.EsperaRetry(3));
        Assert.Equal(TimeSpan.FromMinutes(8), RadarOcorrenciaResultado.EsperaRetry(9));
    }

    [Fact]
    public void EstadoOcorrenciaDerivaAguardandoExecutandoEFalha()
    {
        var ocorrencia = Now.AddMinutes(-5);
        var p = new RadarProgramacao
        {
            Id = Guid.NewGuid(), Estado = "ativa",
            ProximaExecucaoUtc = ocorrencia, UltimaOcorrenciaUtc = ocorrencia,
        };
        var aguardando = RadarOcorrenciaEstado.Derivar(p,
            RadarOcorrenciaResultado.AguardandoSessao(1, Now.AddSeconds(30)),
            null, Now, 15);
        Assert.Equal("aguardando", aguardando.Estado);
        Assert.Contains("monitoramento atual", aguardando.Motivo);
        Assert.Equal(ocorrencia.AddHours(1), aguardando.FimOcorrenciaUtc);
        // Passada a janela, o card ja mostra nao executada com motivo.
        var vencida = RadarOcorrenciaEstado.Derivar(p,
            RadarOcorrenciaResultado.AguardandoSessao(3, ocorrencia.AddMinutes(15)),
            null, ocorrencia.AddMinutes(16), 15);
        Assert.Equal("nao_executada", vencida.Estado);
        Assert.Null(vencida.FimOcorrenciaUtc);
        // Sessao da propria programacao: executando com o fim vigente.
        var r = RadarCatalog.Request();
        var sessao = new RadarSessaoResponse(Guid.NewGuid(), Guid.NewGuid(),
            r.ParadaId, r.Contextos, r.LinhasSelecionadas, [], 10, "ativa",
            ocorrencia, ocorrencia.AddHours(1), 1,
            "programada", p.Id, ocorrencia, ocorrencia.AddHours(1));
        var executando = RadarOcorrenciaEstado.Derivar(p, "ativada", sessao, Now, 15);
        Assert.Equal("executando", executando.Estado);
        Assert.Equal(ocorrencia.AddHours(1), executando.FimOcorrenciaUtc);
        // Sessao de outra origem nao marca esta programacao executando.
        var outra = sessao with { ProgramacaoId = Guid.NewGuid() };
        Assert.Equal("aguardando", RadarOcorrenciaEstado.Derivar(p,
            RadarOcorrenciaResultado.AguardandoSessao(1, Now), outra, Now, 15).Estado);
        // Agendada, concluida, cancelada e falhou derivam do resultado.
        p.ProximaExecucaoUtc = Now.AddDays(1);
        Assert.Equal("agendada",
            RadarOcorrenciaEstado.Derivar(p, null, null, Now, 15).Estado);
        p.Estado = "concluida"; p.ProximaExecucaoUtc = null;
        p.UltimoResultado = "ativada";
        Assert.Equal("concluida",
            RadarOcorrenciaEstado.Derivar(p, null, null, Now, 15).Estado);
        p.UltimoResultado = "pulada";
        Assert.Equal("cancelada",
            RadarOcorrenciaEstado.Derivar(p, null, null, Now, 15).Estado);
        p.UltimoResultado = "falhou_credencial_invalida";
        var falhou = RadarOcorrenciaEstado.Derivar(p, null, null, Now, 15);
        Assert.Equal("falhou", falhou.Estado);
        Assert.Contains("credencial", falhou.Motivo);
        p.Estado = "pausada"; p.UltimoResultado = null;
        Assert.Null(RadarOcorrenciaEstado.Derivar(p, null, null, Now, 15).Estado);
    }

    [Fact]
    public void TokenSilenciarValeSoParaAquelaOcorrenciaEAteUmaHoraDepois()
    {
        using var protector = new RadarTokenProtector();
        var instalacao = Guid.NewGuid();
        var programacao = Guid.NewGuid();
        var ocorrencia = Now.AddMinutes(30);
        var token = RadarAvisoPrevioToken.Criar(protector, instalacao, programacao, ocorrencia);
        Assert.Equal(instalacao, RadarAvisoPrevioToken.Validar(
            protector, token, programacao, ocorrencia, Now));
        // Outra programacao, outra ocorrencia ou outra chave: invalido.
        Assert.Null(RadarAvisoPrevioToken.Validar(
            protector, token, Guid.NewGuid(), ocorrencia, Now));
        Assert.Null(RadarAvisoPrevioToken.Validar(
            protector, token, programacao, ocorrencia.AddDays(7), Now));
        using var outraChave = new RadarTokenProtector();
        Assert.Null(RadarAvisoPrevioToken.Validar(
            outraChave, token, programacao, ocorrencia, Now));
        // Expira uma hora depois do inicio; adulteracao e lixo nao passam.
        Assert.Null(RadarAvisoPrevioToken.Validar(
            protector, token, programacao, ocorrencia, ocorrencia.AddHours(1)));
        Assert.Null(RadarAvisoPrevioToken.Validar(
            protector, token + "x", programacao, ocorrencia, Now));
        Assert.Null(RadarAvisoPrevioToken.Validar(
            protector, "lixo", programacao, ocorrencia, Now));
        Assert.Null(RadarAvisoPrevioToken.Validar(
            protector, null, programacao, ocorrencia, Now));
    }

    [Fact]
    public void TokenAnteciparNaoSilenciaETokenSilenciarNaoAntecipa()
    {
        using var protector = new RadarTokenProtector();
        var instalacao = Guid.NewGuid();
        var programacao = Guid.NewGuid();
        var ocorrencia = Now.AddMinutes(30);
        var silenciar = RadarAvisoPrevioToken.Criar(
            protector, instalacao, programacao, ocorrencia);
        var antecipar = RadarAvisoPrevioToken.Criar(
            protector, instalacao, programacao, ocorrencia,
            RadarAvisoPrevioToken.AcaoAntecipar);
        Assert.NotEqual(silenciar, antecipar);
        // Cada token so vale para a propria acao, na mesma ocorrencia.
        Assert.Equal(instalacao, RadarAvisoPrevioToken.Validar(
            protector, antecipar, programacao, ocorrencia, Now,
            RadarAvisoPrevioToken.AcaoAntecipar));
        Assert.Null(RadarAvisoPrevioToken.Validar(
            protector, antecipar, programacao, ocorrencia, Now));
        Assert.Null(RadarAvisoPrevioToken.Validar(
            protector, silenciar, programacao, ocorrencia, Now,
            RadarAvisoPrevioToken.AcaoAntecipar));
        // Token antigo de silenciar (sem acao explicita) segue valendo.
        Assert.Equal(instalacao, RadarAvisoPrevioToken.Validar(
            protector, silenciar, programacao, ocorrencia, Now));
    }

    [Fact]
    public void TokenPararSoEncerraAPropriaSessaoDentroDaValidade()
    {
        using var protector = new RadarTokenProtector();
        var instalacao = Guid.NewGuid();
        var sessao = Guid.NewGuid();
        var expira = Now.AddHours(1);
        var token = RadarPararToken.Criar(protector, instalacao, sessao, expira);
        Assert.Equal(instalacao, RadarPararToken.Validar(protector, token, sessao, Now));
        // Outra sessao, outra chave, expirado ou adulterado: invalido.
        Assert.Null(RadarPararToken.Validar(protector, token, Guid.NewGuid(), Now));
        using var outraChave = new RadarTokenProtector();
        Assert.Null(RadarPararToken.Validar(outraChave, token, sessao, Now));
        Assert.Null(RadarPararToken.Validar(protector, token, sessao, expira));
        Assert.Null(RadarPararToken.Validar(protector, token + "x", sessao, Now));
        Assert.Null(RadarPararToken.Validar(protector, null, sessao, Now));
        // Token do aviso previo nao para sessao, mesmo com os mesmos ids.
        var silenciar = RadarAvisoPrevioToken.Criar(protector, instalacao, sessao, Now);
        Assert.Null(RadarPararToken.Validar(protector, silenciar, sessao, Now));
    }

    [Fact]
    public void TokenEstenderValeSoParaAquelaSessaoEJanela()
    {
        using var protector = new RadarTokenProtector();
        var instalacao = Guid.NewGuid();
        var sessao = Guid.NewGuid();
        var fim = Now.AddHours(1);
        var token = RadarEstenderToken.Criar(protector, instalacao, sessao, fim);
        var validado = RadarEstenderToken.Validar(protector, token, sessao, Now);
        Assert.Equal(instalacao, validado!.Value.InstalacaoId);
        Assert.Equal(fim.ToUnixTimeMilliseconds(), validado.Value.BaseFimMs);
        Assert.Null(RadarEstenderToken.Validar(protector, token, Guid.NewGuid(), Now));
        using var outraChave = new RadarTokenProtector();
        Assert.Null(RadarEstenderToken.Validar(outraChave, token, sessao, Now));
        Assert.Null(RadarEstenderToken.Validar(protector, token, sessao, fim));
        Assert.Null(RadarEstenderToken.Validar(protector, token + "x", sessao, Now));
        Assert.Null(RadarEstenderToken.Validar(protector, null, sessao, Now));
        // Token de parar nao estende e token de estender nao para.
        var parar = RadarPararToken.Criar(protector, instalacao, sessao, fim);
        Assert.Null(RadarEstenderToken.Validar(protector, parar, sessao, Now));
        Assert.Null(RadarPararToken.Validar(protector, token, sessao, Now));
    }
}
