using Microsoft.Extensions.Logging;
using NoPonto.Application.Radar;

namespace NoPonto.Application.Avisos;

// Token de push criptografado. Proprio = registrado pelo enrollment de
// avisos (sem instalacao do Radar); caso contrario veio do Radar.
// O valor em claro nunca sai do dispatcher nem vai para log.
public sealed record AvisosPushToken(
    Guid InstalacaoId, string Criptografado, string Fingerprint, bool Confirmado,
    bool Proprio = false, long Revisao = 0,
    // So o enrollment proprio guarda plataforma, versao e atualizacao;
    // token vindo do Radar fica sem esses campos.
    string? Plataforma = null, string? VersaoApp = null,
    DateTimeOffset? AtualizadoEm = null);

// Acesso aos tokens e as travas compartilhadas de push (halt e limite global).
// Implementado sobre o Redis do Radar, sem alterar o fluxo dele.
public interface IAvisosPushTokenStore
{
    Task<IReadOnlyList<AvisosPushToken>> ListarAsync(CancellationToken ct);
    // Reserva uma unidade do limite global de push; falso se pausado ou no teto do minuto.
    Task<bool> AutorizarEnvioAsync(CancellationToken ct);
    Task PausarPorCredenciaisAsync(CancellationToken ct);
    Task RemoverTokenAsync(AvisosPushToken token, CancellationToken ct);
    // Enrollment proprio de avisos: guarda o token protegido com TTL longo.
    Task RegistrarProprioAsync(
        string criptografado, string fingerprint, string plataforma, string versaoApp,
        CancellationToken ct);
    Task RemoverProprioAsync(string fingerprint, CancellationToken ct);
    // Vincula a instalacao do app ao token proprio registrado.
    Task VincularInstalacaoAsync(Guid instalacaoId, string fingerprint, CancellationToken ct);
    // Token proprio vinculado a instalacao, ou null se nao houver.
    Task<AvisosPushToken?> ObterPorInstalacaoAsync(Guid instalacaoId, CancellationToken ct);
    // Token do enrollment do Radar da instalacao (chaveado por ela), ou null.
    Task<AvisosPushToken?> ObterTokenRadarAsync(Guid instalacaoId, CancellationToken ct);
    // Guarda o ticket Expo na mesma fila de receipts do Radar ativo: o
    // worker de receipts consulta o provedor e, em DeviceNotRegistered,
    // remove o token morto se ele ainda for o mesmo (fingerprint+revisao).
    Task RegistrarReceiptAsync(AvisosPushToken token, string ticketId, CancellationToken ct);
}

// Ambiguo: o provedor pode ter aceito o envio antes da falha (rede no
// meio do POST). Quem chama nao repete nesse caso, para nao duplicar.
public sealed record AvisosPushResultado(
    string Status, int Destinatarios, int Enviados, int Falhas, bool Ambiguo = false)
{
    public static AvisosPushResultado Bloqueado() => new("bloqueado", 0, 0, 0);
}

public interface IAvisosPushDispatcher
{
    Task<AvisosPushResultado> EnviarAsync(
        string titulo, string mensagem, object dados,
        DateTimeOffset? validoAte, CancellationToken ct);
    // Push direcionado as instalacoes informadas (resposta a reporte, devs).
    Task<AvisosPushResultado> EnviarParaInstalacoesAsync(
        IReadOnlyCollection<Guid> instalacoes, string titulo, string mensagem,
        object dados, CancellationToken ct);
    // Push para o token do Radar de uma instalacao (aviso previo de
    // programacao), valido ate o instante informado. Com somenteDados o
    // titulo/mensagem nao vao na mensagem Expo (so dentro dos dados, junto
    // de categoria/canal/rotulo): com titulo/corpo o FCM posta a
    // notificacao direto na bandeja em segundo plano, sem passar pelo
    // builder do expo-notifications, e os botoes da categoria nao aparecem.
    // Quem monta a notificacao e o servico FCM do app, como no Radar ativo.
    // prioridadeAlta iguala a entrega a do Radar ativo.
    Task<AvisosPushResultado> EnviarParaInstalacaoRadarAsync(
        Guid instalacaoId, string titulo, string mensagem,
        object dados, DateTimeOffset validoAte, string rotulo, CancellationToken ct,
        bool somenteDados = false, bool prioridadeAlta = false);
}

// Dispara push de aviso para todos os tokens confirmados registrados pelo
// enrollment do Radar, reaproveitando gateway, politica e protecao de token.
// Falha de push nunca propaga: vira contagem e log sem dado sensivel.
public sealed class AvisosPushService(
    IAvisosPushTokenStore tokens,
    IExpoPushGateway gateway,
    RadarPushPolicy policy,
    RadarTokenProtector protector,
    TimeProvider clock,
    ILogger<AvisosPushService>? logger = null) : IAvisosPushDispatcher
{
    private static readonly TimeSpan TtlMaximo = TimeSpan.FromHours(24);

    public async Task<AvisosPushResultado> EnviarAsync(
        string titulo, string mensagem, object dados,
        DateTimeOffset? validoAte, CancellationToken ct)
    {
        if (!policy.Enabled)
        {
            logger?.LogWarning("Push de aviso bloqueado: politica de push desabilitada.");
            return AvisosPushResultado.Bloqueado();
        }

        IReadOnlyList<AvisosPushToken> registrados;
        try
        {
            registrados = await tokens.ListarAsync(ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger?.LogError("Push de aviso falhou ao listar tokens: {Categoria}.", e.GetType().Name);
            return new("indisponivel", 0, 0, 0);
        }

        // Token do Radar: confirmado e permitido pela politica. Token proprio
        // de avisos: vale no modo publico/sandbox, sem depender do Radar.
        var destinatarios = registrados
            .Where(t => t.Proprio
                ? policy.Public || policy.Sandbox
                : policy.Allows(t.InstalacaoId) && (!policy.NetworkEnabled || t.Confirmado))
            .GroupBy(t => t.Fingerprint)
            .Select(g => g.First())
            .ToList();

        return await EnviarParaDestinatariosAsync(
            destinatarios, titulo, mensagem, dados, validoAte, ct);
    }

    public async Task<AvisosPushResultado> EnviarParaInstalacoesAsync(
        IReadOnlyCollection<Guid> instalacoes, string titulo, string mensagem,
        object dados, CancellationToken ct)
    {
        if (!policy.Enabled)
        {
            logger?.LogWarning("Push direcionado bloqueado: politica de push desabilitada.");
            return AvisosPushResultado.Bloqueado();
        }
        // Token proprio so vale no modo publico/sandbox, como no broadcast.
        if (!policy.Public && !policy.Sandbox)
            return AvisosPushResultado.Bloqueado();

        var destinatarios = new List<AvisosPushToken>();
        try
        {
            foreach (var instalacao in instalacoes.Distinct())
            {
                var token = await tokens.ObterPorInstalacaoAsync(instalacao, ct);
                if (token is not null)
                    destinatarios.Add(token);
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger?.LogError("Push direcionado falhou ao buscar tokens: {Categoria}.", e.GetType().Name);
            return new("indisponivel", 0, 0, 0);
        }
        destinatarios = destinatarios
            .GroupBy(t => t.Fingerprint).Select(g => g.First()).ToList();
        return await EnviarParaDestinatariosAsync(
            destinatarios, titulo, mensagem, dados, null, ct);
    }

    public async Task<AvisosPushResultado> EnviarParaInstalacaoRadarAsync(
        Guid instalacaoId, string titulo, string mensagem,
        object dados, DateTimeOffset validoAte, string rotulo, CancellationToken ct,
        bool somenteDados = false, bool prioridadeAlta = false)
    {
        if (!policy.Enabled || !policy.Allows(instalacaoId))
            return AvisosPushResultado.Bloqueado();
        AvisosPushToken? token;
        try
        {
            token = await tokens.ObterTokenRadarAsync(instalacaoId, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger?.LogError("Push para instalacao do Radar falhou ao buscar token: {Categoria}.", e.GetType().Name);
            return new("indisponivel", 0, 0, 0);
        }
        if (token is null || policy.NetworkEnabled && !token.Confirmado)
            return new("sem_destinatarios", 0, 0, 0);
        return await EnviarParaDestinatariosAsync(
            [token], titulo, mensagem, dados, validoAte, ct, rotulo, somenteDados, prioridadeAlta);
    }

    private async Task<AvisosPushResultado> EnviarParaDestinatariosAsync(
        IReadOnlyList<AvisosPushToken> destinatarios, string titulo, string mensagem,
        object dados, DateTimeOffset? validoAte, CancellationToken ct, string rotulo = "noponto-aviso",
        bool somenteDados = false, bool prioridadeAlta = false)
    {
        var agora = clock.GetUtcNow();
        var expira = validoAte is { } fim && fim < agora + TtlMaximo ? fim : agora + TtlMaximo;
        var ttl = Math.Max(1, (int)(expira - agora).TotalSeconds);

        var enviados = 0;
        var falhas = 0;
        var ambiguo = false;
        foreach (var destinatario in destinatarios)
        {
            ct.ThrowIfCancellationRequested();
            string token;
            try
            {
                token = protector.Unprotect(destinatario.Criptografado);
            }
            catch (Exception)
            {
                falhas++;
                continue;
            }
            if (!RadarPushTokens.TokenValido(token))
            {
                falhas++;
                continue;
            }

            // Sem canal usa o padrao do Expo; rotulo proprio nao colapsa com
            // o Radar. Somente dados: sem titulo/corpo/canal/categoria/rotulo
            // na mensagem Expo, no mesmo formato do push nativo do Radar; o
            // app monta a notificacao a partir dos dados.
            var message = somenteDados
                ? new ExpoRadarMessage(token, null, null, ttl,
                    expira.ToUnixTimeSeconds(), dados, Canal: "", Rotulo: "",
                    PrioridadeAlta: prioridadeAlta)
                : new ExpoRadarMessage(token, titulo, mensagem, ttl,
                    expira.ToUnixTimeSeconds(), dados, Canal: "", Rotulo: rotulo,
                    PrioridadeAlta: prioridadeAlta);
            var resultado = await EnviarComEsperaAsync(message, ct);
            if (resultado.Status == "ticket")
            {
                enviados++;
                // Ticket nao era guardado: receipt nunca era consultado e
                // token morto (DeviceNotRegistered no receipt, o caminho
                // comum) ficava registrado para sempre. Token do Radar
                // entra na fila de receipts existente; token proprio de
                // avisos nao tem dono nessa fila e segue sem receipt.
                if (!destinatario.Proprio && destinatario.InstalacaoId != Guid.Empty
                    && !string.IsNullOrEmpty(resultado.TicketId))
                    await SeguroAsync(() =>
                        tokens.RegistrarReceiptAsync(destinatario, resultado.TicketId, ct));
                continue;
            }
            falhas++;
            if (resultado.Status == "unknown") ambiguo = true;
            if (resultado.Status == "credentials")
            {
                await SeguroAsync(() => tokens.PausarPorCredenciaisAsync(ct));
                logger?.LogError("Push de aviso pausado: credenciais recusadas pelo provedor.");
                break;
            }
            if (resultado.Status == "device_unregistered")
                await SeguroAsync(() => tokens.RemoverTokenAsync(destinatario, ct));
        }

        var status = destinatarios.Count == 0 ? "sem_destinatarios"
            : falhas == 0 ? "enviado"
            : enviados > 0 ? "parcial" : "falhou";
        logger?.LogInformation(
            "Push de aviso: status={Status} destinatarios={Destinatarios} enviados={Enviados} falhas={Falhas}.",
            status, destinatarios.Count, enviados, falhas);
        return new(status, destinatarios.Count, enviados, falhas, ambiguo);
    }

    // O limite global e compartilhado com o Radar: se o minuto encheu ou o
    // gateway esta ocupado, espera e tenta de novo poucas vezes.
    private async Task<ExpoResult> EnviarComEsperaAsync(ExpoRadarMessage message, CancellationToken ct)
    {
        for (var espera = 0; ; espera++)
        {
            ExpoResult resultado;
            try
            {
                resultado = await gateway.EnviarAsync(
                    message, token => tokens.AutorizarEnvioAsync(token), ct);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger?.LogError("Push de aviso falhou no gateway: {Categoria}.", e.GetType().Name);
                return new("unknown");
            }
            if (resultado.Status == "busy" && espera < 5)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), clock, ct);
                continue;
            }
            if (resultado.Status == "stale_or_limited" && espera < 3)
            {
                var agora = clock.GetUtcNow();
                var proximoMinuto = agora.AddSeconds(61 - agora.Second);
                if (proximoMinuto.ToUnixTimeSeconds() >= message.Expiration)
                    return resultado;
                await Task.Delay(proximoMinuto - agora, clock, ct);
                continue;
            }
            return resultado;
        }
    }

    private async Task SeguroAsync(Func<Task> acao)
    {
        try { await acao(); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger?.LogWarning("Push de aviso: manutencao de token falhou: {Categoria}.", e.GetType().Name);
        }
    }
}
