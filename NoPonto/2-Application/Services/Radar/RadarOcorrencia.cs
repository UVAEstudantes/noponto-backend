using NoPonto.Domain.Entities;

namespace NoPonto.Application.Radar;

// Resultado de uma ocorrencia gravado na linha de execucao existente,
// sem migration. Estados nao finais carregam tentativa e proxima
// tentativa no proprio texto, no mesmo padrao do aviso previo:
// "aguardando_sessao:{n}:{proximaUnix}" e
// "aguardando_retry:{n}:{proximaUnix}:{motivo}". Finais novos sao
// codigos curtos e estaveis ("nao_executada_sessao_ativa",
// "falhou_credencial_invalida"); os legados seguem lidos.
public static class RadarOcorrenciaResultado
{
    public const string MotivoSessaoAtiva = "sessao_ativa";
    public const string MotivoCredencialInvalida = "credencial_invalida";
    public const string MotivoTransitorio = "transitorio";

    // Nao iniciar com menos de 5 min restantes ate o fim original.
    public static readonly TimeSpan RestanteMinimo = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan DuracaoOcorrencia = TimeSpan.FromHours(1);
    // Retencao das linhas de execucao: 90 dias depois da ocorrencia.
    public static readonly TimeSpan RetencaoExecucoes = TimeSpan.FromDays(90);

    private static readonly TimeSpan[] EsperasRetry =
        [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(2),
         TimeSpan.FromMinutes(4), TimeSpan.FromMinutes(8)];

    public static TimeSpan EsperaRetry(int tentativas)
        => EsperasRetry[Math.Clamp(tentativas - 1, 0, EsperasRetry.Length - 1)];

    // Ultimo instante em que a ocorrencia ainda pode comecar: dentro da
    // janela de validade configurada e com pelo menos o restante minimo
    // ate o fim original, que nunca muda.
    public static DateTimeOffset PrazoInicio(DateTimeOffset ocorrencia, int janelaMinutos)
    {
        var pelaJanela = ocorrencia.AddMinutes(Math.Clamp(janelaMinutos, 1, 55));
        var peloRestante = ocorrencia + DuracaoOcorrencia - RestanteMinimo;
        return pelaJanela < peloRestante ? pelaJanela : peloRestante;
    }

    public static bool EhAguardando(string? resultado)
        => resultado is not null && resultado.StartsWith("aguardando_");

    public static bool EhNaoFinal(string? resultado)
        => RadarProgramacoesExecutor.EhEstadoAvisoPrevio(resultado) || EhAguardando(resultado);

    public static bool EhFinal(string? resultado)
        => resultado is not null && !EhNaoFinal(resultado);

    public static string AguardandoSessao(int tentativas, DateTimeOffset proximaTentativa)
        => $"aguardando_sessao:{tentativas}:{proximaTentativa.ToUnixTimeSeconds()}";

    public static string AguardandoRetry(int tentativas, DateTimeOffset proximaTentativa, string motivo)
        => $"aguardando_retry:{tentativas}:{proximaTentativa.ToUnixTimeSeconds()}:{motivo}";

    public static bool TentarLerAguardando(string? resultado, out bool sessaoAtiva,
        out int tentativas, out DateTimeOffset proximaTentativa, out string motivo)
    {
        sessaoAtiva = false;
        tentativas = 0;
        proximaTentativa = default;
        motivo = "";
        if (!EhAguardando(resultado)) return false;
        var partes = resultado!.Split(':');
        if (partes.Length < 3 || !int.TryParse(partes[1], out tentativas)
            || !long.TryParse(partes[2], out var unix))
            return false;
        sessaoAtiva = partes[0] == "aguardando_sessao";
        motivo = sessaoAtiva ? MotivoSessaoAtiva
            : partes.Length > 3 ? partes[3] : MotivoTransitorio;
        proximaTentativa = DateTimeOffset.FromUnixTimeSeconds(unix);
        return true;
    }

    public static string MotivoAguardando(bool sessaoAtiva, string motivo)
        => sessaoAtiva
            ? "Aguardando o monitoramento atual terminar"
            : motivo == MotivoCredencialInvalida
                ? "Tentando novamente: credencial da instalação inválida"
                : "Tentando novamente após falha temporária";

    // Estado e motivo legivel de um resultado final, incluindo os
    // codigos legados gravados antes da sessao unica.
    public static (string Estado, string? Motivo) EstadoFinal(string resultado)
    {
        if (resultado is "ativada" or "antecipada")
            return ("concluida", null);
        if (resultado is "ativada_sem_push" or "antecipada_sem_push")
            return ("concluida", "Monitorou sem token de push para avisar");
        if (resultado == "pulada")
            return ("cancelada", "Cancelada nesta ocorrência");
        if (resultado is "perdida" or "nao_executada_janela_expirada"
            or "ocorrencia_fora_da_janela")
            return ("nao_executada", "Não executada: janela de validade vencida");
        if (resultado is "sessao_ja_ativa" or "nao_executada_sessao_ativa")
            return ("nao_executada",
                "Não executada: outro monitoramento estava ativo");
        if (resultado == "nao_executada_prazo_curto")
            return ("nao_executada", "Não executada: restavam menos de 5 min");
        if (resultado is "credencial_invalida" or "falhou_credencial_invalida")
            return ("falhou", "Falhou: credencial da instalação inválida");
        if (resultado == "falhou_transitorio")
            return ("falhou", "Falhou: indisponibilidade temporária");
        return ("falhou", "Falhou: configuração incompatível com o catálogo atual");
    }
}

// Estado da ocorrencia relevante para o card da programacao, derivado
// da programacao, da linha da ocorrencia corrente e da sessao ativa,
// sem gravar nada novo.
public sealed record RadarEstadoOcorrencia(string? Estado, string? Motivo,
    DateTimeOffset? UltimaOcorrenciaUtc, DateTimeOffset? FimOcorrenciaUtc);

public static class RadarOcorrenciaEstado
{
    public static RadarEstadoOcorrencia Derivar(RadarProgramacao p,
        string? resultadoProxima, RadarSessaoResponse? sessao,
        DateTimeOffset agora, int janelaMinutos)
    {
        if (sessao is { Estado: "ativa" } && sessao.ProgramacaoId == p.Id)
            return new("executando",
                p.UltimoResultado?.EndsWith("_sem_push") == true
                    ? "Monitorando sem token de push para avisar" : null,
                p.UltimaOcorrenciaUtc, sessao.FimUtc);
        if (p.ProximaExecucaoUtc is { } proxima && proxima <= agora)
        {
            var prazo = RadarOcorrenciaResultado.PrazoInicio(proxima, janelaMinutos);
            if (RadarOcorrenciaResultado.TentarLerAguardando(resultadoProxima,
                    out var sessaoAtiva, out _, out _, out var motivo))
            {
                if (agora <= prazo)
                    return new("aguardando",
                        RadarOcorrenciaResultado.MotivoAguardando(sessaoAtiva, motivo),
                        proxima, proxima + RadarOcorrenciaResultado.DuracaoOcorrencia);
                var (estado, texto) = RadarOcorrenciaResultado.EstadoFinal(
                    sessaoAtiva ? "nao_executada_sessao_ativa"
                    : motivo == RadarOcorrenciaResultado.MotivoCredencialInvalida
                        ? "falhou_credencial_invalida" : "falhou_transitorio");
                return new(estado, texto, proxima, null);
            }
            if (RadarOcorrenciaResultado.EhFinal(resultadoProxima))
            {
                var (estado, texto) =
                    RadarOcorrenciaResultado.EstadoFinal(resultadoProxima!);
                return new(estado, texto, proxima, null);
            }
            // Vencida e ainda nao tentada: aguardando o executor, ou nao
            // executada se a janela ja venceu.
            return agora <= prazo
                ? new("aguardando", "Aguardando início", proxima,
                    proxima + RadarOcorrenciaResultado.DuracaoOcorrencia)
                : new("nao_executada",
                    "Não executada: janela de validade vencida", proxima, null);
        }
        if (p.Estado == "ativa" && p.ProximaExecucaoUtc > agora)
            return new("agendada", null, p.UltimaOcorrenciaUtc, null);
        if (p.UltimoResultado is { } ultimo
            && RadarOcorrenciaResultado.EhFinal(ultimo))
        {
            var (estado, texto) = RadarOcorrenciaResultado.EstadoFinal(ultimo);
            return new(estado, texto, p.UltimaOcorrenciaUtc, null);
        }
        if (p.Estado == "pausada"
            && RadarOcorrenciaResultado.EhAguardando(p.UltimoResultado))
            return new("cancelada", "Cancelada nesta ocorrência",
                p.UltimaOcorrenciaUtc, null);
        if (p.Estado == "erro")
            return new("falhou",
                "Falhou: configuração incompatível com o catálogo atual",
                p.UltimaOcorrenciaUtc, null);
        return new(null, null, p.UltimaOcorrenciaUtc, null);
    }
}
