using System.Text.Json;
using Microsoft.Extensions.Options;
using NoPonto.Application.Avisos;

namespace NoPonto.Application.Radar;

// Aviso 10 min antes do fim da sessao, com acoes Estender e Parar
// funcionando com o app fechado pelos tokens assinados nos dados do
// push. A reserva atomica no store marca a sessao por fim vigente:
// estender muda o fim e gera aviso novo na janela seguinte; falha
// definitiva repete com espera dentro da janela, no maximo 3 vezes, e
// falha ambigua nao repete para nao duplicar a notificacao.
public sealed class RadarFimProximoService(IRadarStore store,
    RadarTokenProtector protector, TimeProvider clock,
    ILogger<RadarFimProximoService> logger,
    IAvisosPushDispatcher? push = null,
    IOptions<RadarOptions>? options = null)
{
    internal const string Categoria = "radar_fim_proximo";
    internal const string Canal = "radar-fim-proximo-v1";
    internal const int MaxTentativas = 3;
    private static readonly TimeSpan[] Esperas =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(3)];

    internal sealed record Claim(Guid InstalacaoId, Guid SessaoId, string Origem,
        Guid? ProgramacaoId, long InicioMs, long FimMs, string Reserva);

    public async Task<int> AvisarAsync(CancellationToken ct)
    {
        if (push is null || options is { Value.PushEnabled: false }) return 0;
        var resultado = await store.ExecutarAsync(
            new("end-warning-claim", Guid.Empty, ""), ct);
        if (resultado.Status >= 400) throw RadarService.Erro(resultado);
        var claims = JsonSerializer.Deserialize<Claim[]>(resultado.Payload,
            RadarService.Json) ?? [];
        var enviados = 0;
        foreach (var claim in claims)
        {
            var fim = DateTimeOffset.FromUnixTimeMilliseconds(claim.FimMs);
            var inicio = DateTimeOffset.FromUnixTimeMilliseconds(claim.InicioMs);
            var agora = clock.GetUtcNow();
            if (fim <= agora) continue;
            var podeEstender = fim < inicio.AddHours(4);
            var minutos = (int)Math.Ceiling((fim - agora).TotalMinutes);
            var (titulo, mensagem) = RadarPushText.FormatFimProximo(minutos, podeEstender);
            var rotulo = $"radar-fim-{claim.SessaoId:N}";
            AvisosPushResultado envio;
            try
            {
                envio = await push.EnviarParaInstalacaoRadarAsync(
                    claim.InstalacaoId, titulo, mensagem,
                    new
                    {
                        tipo = "radar_fim_proximo",
                        mode = "radar_fim_proximo",
                        sessaoId = claim.SessaoId,
                        origem = claim.Origem,
                        programacaoId = claim.ProgramacaoId,
                        inicioUtc = inicio,
                        fimUtc = fim,
                        podeEstender,
                        titulo,
                        mensagem,
                        categoryId = Categoria,
                        channelId = Canal,
                        rotulo,
                        // Acoes com o processo morto: estender idempotente
                        // por esta janela e parar ate o fim vigente.
                        estenderToken = RadarEstenderToken.Criar(
                            protector, claim.InstalacaoId, claim.SessaoId, fim),
                        pararToken = RadarPararToken.Criar(
                            protector, claim.InstalacaoId, claim.SessaoId, fim)
                    },
                    fim, rotulo, ct, somenteDados: true, prioridadeAlta: true);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning(
                    "Radar aviso de fim sessao {SessaoId}: envio ambiguo ({Categoria}).",
                    claim.SessaoId, e.GetType().Name);
                envio = new("falhou", 1, 0, 1, Ambiguo: true);
            }
            var entregue = envio.Enviados > 0 || envio.Ambiguo;
            if (entregue) enviados++;
            var tentativa = Tentativa(claim.Reserva);
            string estadoFinal;
            if (entregue || tentativa >= MaxTentativas)
                estadoFinal = $"enviado:{claim.FimMs}";
            else
            {
                var proxima = agora + Esperas[Math.Clamp(tentativa - 1, 0, Esperas.Length - 1)];
                if (proxima > fim.AddMinutes(-1)) proxima = fim.AddMinutes(-1);
                estadoFinal = proxima <= agora
                    ? $"enviado:{claim.FimMs}"
                    : $"falha:{claim.FimMs}:{tentativa}:{proxima.ToUnixTimeSeconds()}";
            }
            try
            {
                await store.ExecutarAsync(new("end-warning-result",
                    claim.InstalacaoId, "",
                    JsonSerializer.Serialize(new
                    {
                        sessaoId = claim.SessaoId,
                        reserva = claim.Reserva,
                        estadoFinal
                    }, RadarService.Json)), ct);
            }
            catch (RadarException e)
            {
                // A reserva vence sozinha e a proxima tentativa usa o
                // mesmo rotulo, substituindo a notificacao anterior.
                logger.LogWarning(
                    "Radar aviso de fim sessao {SessaoId}: resultado nao gravado ({Codigo}).",
                    claim.SessaoId, e.Codigo);
            }
            logger.LogInformation(
                "Radar aviso de fim sessao {SessaoId} fim {FimUtc} tentativa {Tentativa}: {Status}.",
                claim.SessaoId, fim, tentativa, envio.Status);
        }
        return enviados;
    }

    private static int Tentativa(string reserva)
    {
        var partes = reserva.Split(':');
        return partes.Length >= 4 && int.TryParse(partes[3], out var tentativa)
            ? tentativa : 1;
    }
}
