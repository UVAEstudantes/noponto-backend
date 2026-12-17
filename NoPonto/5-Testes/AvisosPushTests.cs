using System.Text.Json;
using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;
using NoPonto.Application.Radar;
using Xunit;

namespace NoPonto.Tests;

public sealed class AvisosPushTests
{
    private static readonly DateTimeOffset Agora = new(2026, 12, 15, 23, 0, 0, TimeSpan.Zero);
    private const string Token = "ExpoPushToken[abcdefghijklmnopqrstuv]";

    private sealed class FakeGateway : IExpoPushGateway
    {
        public List<ExpoRadarMessage> Mensagens { get; } = [];
        public string Status { get; set; } = "ticket";
        public bool Lancar { get; set; }

        public async Task<ExpoResult> EnviarAsync(
            ExpoRadarMessage message, Func<CancellationToken, Task<bool>> authorize, CancellationToken ct)
        {
            if (Lancar)
                throw new InvalidOperationException("falha simulada");
            if (!await authorize(ct))
                return new("stale_or_limited");
            Mensagens.Add(message);
            return new(Status, Status == "ticket" ? "ticket-1" : null);
        }

        public Task<IReadOnlyList<ExpoReceiptResult>> ReceiptsAsync(
            IReadOnlyList<string> ids, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeStore : IAvisosPushTokenStore
    {
        public List<AvisosPushToken> Tokens { get; } = [];
        public bool Autoriza { get; set; } = true;
        public bool Pausou { get; private set; }
        public List<Guid> Removidos { get; } = [];
        public List<string> Registrados { get; } = [];
        public List<string> RemovidosProprios { get; } = [];
        public Dictionary<Guid, string> Vinculos { get; } = [];
        public List<(Guid InstalacaoId, string TicketId)> Receipts { get; } = [];

        public Task<IReadOnlyList<AvisosPushToken>> ListarAsync(CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<AvisosPushToken>>(Tokens);
        public Task<bool> AutorizarEnvioAsync(CancellationToken ct) => Task.FromResult(Autoriza);
        public Task PausarPorCredenciaisAsync(CancellationToken ct)
        {
            Pausou = true;
            return Task.CompletedTask;
        }
        public Task RemoverTokenAsync(AvisosPushToken token, CancellationToken ct)
        {
            Removidos.Add(token.InstalacaoId);
            return Task.CompletedTask;
        }
        public Task RegistrarProprioAsync(
            string criptografado, string fingerprint, string plataforma, string versaoApp,
            CancellationToken ct)
        {
            Registrados.Add(fingerprint);
            Tokens.Add(new AvisosPushToken(Guid.Empty, criptografado, fingerprint, true, Proprio: true));
            return Task.CompletedTask;
        }
        public Task RemoverProprioAsync(string fingerprint, CancellationToken ct)
        {
            RemovidosProprios.Add(fingerprint);
            Tokens.RemoveAll(t => t.Proprio && t.Fingerprint == fingerprint);
            return Task.CompletedTask;
        }
        public Task VincularInstalacaoAsync(Guid instalacaoId, string fingerprint, CancellationToken ct)
        {
            Vinculos[instalacaoId] = fingerprint;
            return Task.CompletedTask;
        }
        public Task<AvisosPushToken?> ObterTokenRadarAsync(Guid instalacaoId, CancellationToken ct) =>
            Task.FromResult(Tokens.FirstOrDefault(t => !t.Proprio && t.InstalacaoId == instalacaoId));
        public Task RegistrarReceiptAsync(AvisosPushToken token, string ticketId, CancellationToken ct)
        {
            Receipts.Add((token.InstalacaoId, ticketId));
            return Task.CompletedTask;
        }
        public Task<AvisosPushToken?> ObterPorInstalacaoAsync(Guid instalacaoId, CancellationToken ct) =>
            Task.FromResult(Vinculos.TryGetValue(instalacaoId, out var fingerprint)
                ? Tokens.FirstOrDefault(t => t.Proprio && t.Fingerprint == fingerprint) is { } token
                    ? token with { InstalacaoId = instalacaoId }
                    : null
                : null);
    }

    private static RadarPushPolicy Politica(bool habilitada = true) => new(
        new PushEnvironment("Testing"),
        Options.Create(new RadarPushOptions { ControlledTestsEnabled = habilitada }));

    private static (AvisosPushService Servico, FakeGateway Gateway, FakeStore Store, RadarTokenProtector Protector)
        Montar(bool habilitada = true)
    {
        var gateway = new FakeGateway();
        var store = new FakeStore();
        var protector = new RadarTokenProtector(Options.Create(new RadarPushOptions()));
        var servico = new AvisosPushService(
            store, gateway, Politica(habilitada), protector,
            new RelogioFixo(Agora));
        return (servico, gateway, store, protector);
    }

    private sealed class RelogioFixo(DateTimeOffset agora) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => agora;
    }

    private static AvisosPushToken Registro(RadarTokenProtector protector, bool confirmado = true) =>
        new(Guid.NewGuid(), protector.Protect(Token),
            RadarTokenProtector.Fingerprint(Token), confirmado);

    [Fact]
    public async Task EnviaParaTokensRegistradosSemDuplicar()
    {
        var (servico, gateway, store, protector) = Montar();
        store.Tokens.Add(Registro(protector));
        store.Tokens.Add(Registro(protector));

        var resultado = await servico.EnviarAsync(
            "Titulo", "Mensagem",
            new { mode = "aviso", url = "https://exemplo.invalid" }, null, default);

        Assert.Equal("enviado", resultado.Status);
        Assert.Equal(1, resultado.Destinatarios);
        Assert.Equal(1, resultado.Enviados);
        var mensagem = Assert.Single(gateway.Mensagens);
        Assert.Equal(Token, mensagem.To);
        Assert.Equal("Titulo", mensagem.Title);
        Assert.Null(mensagem.ChannelId);
        Assert.Equal("noponto-aviso", mensagem.Tag);
        Assert.Contains("https://exemplo.invalid", JsonSerializer.Serialize(mensagem.Data));
    }

    [Fact]
    public async Task PoliticaDesabilitadaBloqueiaSemEnviar()
    {
        var (servico, gateway, store, protector) = Montar(habilitada: false);
        store.Tokens.Add(Registro(protector));

        var resultado = await servico.EnviarAsync("T", "M", new { }, null, default);

        Assert.Equal("bloqueado", resultado.Status);
        Assert.Empty(gateway.Mensagens);
    }

    [Fact]
    public async Task FalhaDoGatewayNaoPropaga()
    {
        var (servico, gateway, store, protector) = Montar();
        gateway.Lancar = true;
        store.Tokens.Add(Registro(protector));

        var resultado = await servico.EnviarAsync("T", "M", new { }, null, default);

        Assert.Equal("falhou", resultado.Status);
        Assert.Equal(1, resultado.Falhas);
    }

    [Fact]
    public async Task CredenciaisRecusadasPausamPush()
    {
        var (servico, gateway, store, protector) = Montar();
        gateway.Status = "credentials";
        store.Tokens.Add(Registro(protector));

        var resultado = await servico.EnviarAsync("T", "M", new { }, null, default);

        Assert.Equal(1, resultado.Falhas);
        Assert.True(store.Pausou);
    }

    [Fact]
    public async Task AparelhoNaoRegistradoRemoveToken()
    {
        var (servico, gateway, store, protector) = Montar();
        gateway.Status = "device_unregistered";
        var registro = Registro(protector);
        store.Tokens.Add(registro);

        await servico.EnviarAsync("T", "M", new { }, null, default);

        Assert.Equal([registro.InstalacaoId], store.Removidos);
    }

    [Fact]
    public async Task EnrollmentProprioRegistraERecebePushSemRadar()
    {
        var (servico, gateway, store, protector) = Montar();
        var dispositivos = new AvisosDispositivoService(store, protector);

        Assert.True(await dispositivos.RegistrarAsync(Token, "android", "1.6.0-beta", default));
        Assert.False(await dispositivos.RegistrarAsync("token-qualquer", "android", "1.6.0", default));

        var resultado = await servico.EnviarAsync("T", "M", new { mode = "aviso" }, null, default);
        Assert.Equal("enviado", resultado.Status);
        Assert.Equal(Token, Assert.Single(gateway.Mensagens).To);

        Assert.True(await dispositivos.RemoverAsync(Token, default));
        Assert.Empty(store.Tokens);
    }

    [Fact]
    public async Task TokenProprioEDoRadarNaoDuplicam()
    {
        var (servico, gateway, store, protector) = Montar();
        store.Tokens.Add(Registro(protector));
        var dispositivos = new AvisosDispositivoService(store, protector);
        await dispositivos.RegistrarAsync(Token, "android", "1.6.0-beta", default);

        var resultado = await servico.EnviarAsync("T", "M", new { mode = "aviso" }, null, default);

        Assert.Equal(1, resultado.Destinatarios);
        Assert.Single(gateway.Mensagens);
    }

    [Fact]
    public async Task AnuncioUsaVersaoConfigurada()
    {
        var gateway = new FakeGateway();
        var store = new FakeStore();
        var protector = new RadarTokenProtector(Options.Create(new RadarPushOptions()));
        store.Tokens.Add(Registro(protector));
        var dispatcher = new AvisosPushService(
            store, gateway, Politica(), protector, new RelogioFixo(Agora));
        var servico = new AvisosService(
            Options.Create(new AppVersaoOptions
            {
                VersaoRecente = "1.6.1-beta",
                UrlAtualizacao = "https://exemplo.invalid/releases",
            }),
            Options.Create(new List<AvisoOptions>()),
            new RelogioFixo(Agora),
            push: dispatcher);

        var anuncio = await servico.AnunciarAtualizacaoAsync();

        Assert.NotNull(anuncio);
        Assert.Equal("enviado", anuncio.PushStatus);
        Assert.Equal(1, anuncio.PushEnviados);
        var mensagem = Assert.Single(gateway.Mensagens);
        Assert.Contains("1.6.1-beta", mensagem.Body);
        Assert.Contains("atualizacao", JsonSerializer.Serialize(mensagem.Data));
    }

    [Fact]
    public async Task AnuncioSemVersaoConfiguradaRetornaNulo()
    {
        var servico = new AvisosService(
            Options.Create(new AppVersaoOptions()),
            Options.Create(new List<AvisoOptions>()),
            TimeProvider.System);
        Assert.Null(await servico.AnunciarAtualizacaoAsync());
    }

    [Fact]
    public async Task EnviaParaTokenDoRadarDaInstalacaoComRotuloProprio()
    {
        var (servico, gateway, store, protector) = Montar();
        var registro = Registro(protector);
        store.Tokens.Add(registro);
        store.Tokens.Add(Registro(protector));

        var resultado = await servico.EnviarParaInstalacaoRadarAsync(
            registro.InstalacaoId, "Trabalho · 08:00", "Radar Programado começa em 30 min",
            new
            {
                mode = "radar-aviso-previo",
                titulo = "Trabalho · 08:00",
                mensagem = "Radar Programado começa em 30 min",
                categoryId = "radar_aviso_previo",
                channelId = "radar-aviso-previo-v1",
                rotulo = "radar-aviso-teste"
            }, Agora.AddMinutes(30),
            "radar-aviso-teste", default, somenteDados: true, prioridadeAlta: true);

        Assert.Equal("enviado", resultado.Status);
        Assert.Equal(1, resultado.Destinatarios);
        var mensagem = Assert.Single(gateway.Mensagens);
        Assert.Equal(1800, mensagem.Ttl);
        Assert.Equal("high", mensagem.Priority);
        // Somente dados, como o push nativo do Radar: sem titulo/corpo/canal/
        // categoria/rotulo na mensagem Expo, senao o FCM posta direto na
        // bandeja em segundo plano e os botoes da categoria nao aparecem.
        // Titulo, mensagem, categoria, canal e rotulo viajam nos dados.
        Assert.Null(mensagem.Title);
        Assert.Null(mensagem.Body);
        Assert.Null(mensagem.Categoria);
        Assert.Null(mensagem.ChannelId);
        Assert.Null(mensagem.Tag);
        Assert.Null(mensagem.CollapseId);
        var json = JsonSerializer.Serialize(mensagem);
        Assert.DoesNotContain("\"title\"", json);
        Assert.DoesNotContain("\"body\"", json);
        Assert.DoesNotContain("\"tag\"", json);
        Assert.Contains("\"priority\":\"high\"", json);
        var dados = JsonSerializer.Serialize(mensagem.Data);
        Assert.Contains("\"titulo\":", dados);
        Assert.Contains("\"mensagem\":", dados);
        Assert.Contains("\"categoryId\":\"radar_aviso_previo\"", dados);
        Assert.Contains("\"channelId\":\"radar-aviso-previo-v1\"", dados);
        Assert.Contains("\"rotulo\":\"radar-aviso-teste\"", dados);
        // Ticket guardado para o worker de receipts acompanhar e limpar
        // token morto (DeviceNotRegistered) sem esperar o proximo envio.
        Assert.Equal([(registro.InstalacaoId, "ticket-1")], store.Receipts);
        // Instalacao sem token do Radar nao recebe nada.
        var semToken = await servico.EnviarParaInstalacaoRadarAsync(
            Guid.NewGuid(), "T", "M", new { }, Agora.AddMinutes(30), "x", default);
        Assert.Equal("sem_destinatarios", semToken.Status);
        Assert.Single(gateway.Mensagens);
    }

    [Fact]
    public async Task EnviaSomenteParaInstalacaoVinculada()
    {
        var (servico, gateway, store, protector) = Montar();
        var instalacao = Guid.NewGuid();
        var fingerprint = RadarTokenProtector.Fingerprint(Token);
        store.Tokens.Add(new AvisosPushToken(
            Guid.Empty, protector.Protect(Token), fingerprint, true, Proprio: true));
        store.Vinculos[instalacao] = fingerprint;

        var resultado = await servico.EnviarParaInstalacoesAsync(
            [instalacao, Guid.NewGuid()], "Resposta", "Corrigido",
            new { mode = "reporte-resposta" }, default);

        Assert.Equal("enviado", resultado.Status);
        Assert.Equal(1, resultado.Destinatarios);
        Assert.Single(gateway.Mensagens);
        // Token proprio de avisos nao tem dono na fila de receipts do Radar.
        Assert.Empty(store.Receipts);
    }
}
