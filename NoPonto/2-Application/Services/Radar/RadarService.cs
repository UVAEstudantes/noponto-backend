using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using NoPonto.Application.DTOs.EstruturaV2;

namespace NoPonto.Application.Radar;

public sealed class RadarOptions
{
    public bool Enabled { get; set; } // opt-in: nenhuma atividade em background
    public int MaxLinhas { get; set; } = 20;
    public int MaxContextos { get; set; } = 40;
    public int MaxRegistrosPorDia { get; set; } = 500;
    public int MaxSessoesAtivas { get; set; } = 2000;
    public bool WorkerEnabled { get; set; }
    public bool PushEnabled { get; set; }
    public int IntervalSeconds { get; set; } = 30;
    public int MaxParadasPorCiclo { get; set; } = 20;
    public int MaxSessoesPorCiclo { get; set; } = 500;
    public int MaxSessoesPorParada { get; set; } = 200;
    public int MaxContextosPorParada { get; set; } = 80;
    public int MaxEventosPorParada { get; set; } = 500;
    public int MaxConcorrencia { get; set; } = 2;
    public int QueryTimeoutSeconds { get; set; } = 5;
    public int CandidateTtlSeconds { get; set; } = 45;
    // Janela em que a ocorrencia programada ainda pode comecar se a
    // sessao unica estiver ocupada ou a tentativa falhar de forma
    // transitoria; o fim original nunca muda.
    public int JanelaValidadeOcorrenciaMinutos { get; set; } = 15;
}

public sealed class RadarException(int status, string codigo) : Exception(codigo)
{
    public int Status { get; } = status;
    public string Codigo { get; } = codigo;
    // Motivo legivel e sessao ativa identificada, quando o erro e de
    // conflito com o monitoramento corrente (sessao unica).
    public string? Motivo { get; init; }
    public RadarSessaoAtivaInfo? SessaoAtiva { get; init; }
}

// Identificacao da sessao que ja ocupa a instalacao, devolvida na
// recusa de uma segunda ativacao para o app mostrar origem e fim sem
// precisar consultar a sessao de novo.
public sealed record RadarSessaoAtivaInfo(Guid SessaoId, string Origem,
    Guid? ProgramacaoId, DateTimeOffset InicioUtc, DateTimeOffset FimUtc);

// Erro estruturado do store: codigo estavel, motivo legivel e, no
// conflito de sessao unica, a sessao ativa identificada.
internal sealed record RadarErroStore(string Codigo, string? Motivo = null,
    RadarSessaoAtivaInfo? SessaoAtiva = null)
{
    public static RadarErroStore? TentarLer(string payload)
    {
        if (payload.Length == 0 || payload[0] != '{') return null;
        try
        {
            var erro = JsonSerializer.Deserialize<RadarErroStore>(payload, RadarService.Json);
            return string.IsNullOrEmpty(erro?.Codigo) ? null : erro;
        }
        catch (JsonException) { return null; }
    }
}

// Somente dados internos; nunca serializar este comando numa resposta ou log.
public sealed record RadarCommand(string Operacao, Guid InstalacaoId, string Verificador,
    string Payload = "", long Revisao = 0, Guid? SessaoId = null, int MaxRegistros = 500, int MaxSessoes = 2000,
    long OcorrenciaMs = 0, string Origem = "manual", Guid? ProgramacaoId = null,
    long BaseFimMs = 0);
public sealed record RadarStoreResult(int Status, string Payload);
internal sealed record RadarStoredSession(Guid SessaoId, Guid InstalacaoId, Guid ParadaId,
    RadarContexto[] Contextos, Guid[] LinhasSelecionadas, Guid[] LinhasPrioritarias,
    int AntecedenciaMinutos, string Estado, long CriadaEmMs, long ExpiraEmMs, long Revisao)
{
    // Campos da sessao unica; sessao gravada antes deles nao os tem e
    // vale como manual comecando na criacao.
    public string? Origem { get; init; }
    public Guid? ProgramacaoId { get; init; }
    public long? InicioEmMs { get; init; }
    public long? OcorrenciaMs { get; init; }
    public RadarSessaoResponse Response() => new(SessaoId, InstalacaoId, ParadaId, Contextos,
        LinhasSelecionadas, LinhasPrioritarias, AntecedenciaMinutos, Estado,
        DateTimeOffset.FromUnixTimeMilliseconds(CriadaEmMs), DateTimeOffset.FromUnixTimeMilliseconds(ExpiraEmMs), Revisao,
        Origem ?? "manual", ProgramacaoId,
        DateTimeOffset.FromUnixTimeMilliseconds(InicioEmMs ?? CriadaEmMs),
        DateTimeOffset.FromUnixTimeMilliseconds(ExpiraEmMs));
}
public interface IRadarStore
{
    Task<RadarStoreResult> ExecutarAsync(RadarCommand command, CancellationToken ct);
}

public interface IRadarService
{
    Task<RadarRegistroResponse> RegistrarAsync(CancellationToken ct);
    Task<RadarInstalacaoResponse> InstalacaoAsync(string authorization, bool renovar, CancellationToken ct);
    Task<RadarSessaoResponse?> ConsultarAsync(string authorization, CancellationToken ct);
    Task<RadarSessaoResponse> ConfigurarAsync(string authorization, RadarConfigurarRequest request, bool ativar, CancellationToken ct);
    Task EncerrarAsync(string authorization, Guid sessaoId, CancellationToken ct);
    // Estende a sessao ativa em 30 min, com teto total de 4h desde o
    // inicio; recusa com motivo sem sessao ou com o teto atingido.
    Task<RadarSessaoResponse> EstenderAsync(string authorization, CancellationToken ct);
    // Estender pelo botao do aviso de fim com o processo morto: token
    // assinado de escopo unico, idempotente pela janela do aviso.
    Task<RadarSessaoResponse> EstenderAssinadoAsync(Guid sessaoId, string? token, CancellationToken ct);
    // Parar radar pelo botao da notificacao com o processo morto: sem
    // credencial, o token assinado de escopo unico autoriza somente
    // encerrar esta sessao (ver RadarPararToken).
    Task EncerrarAssinadoAsync(Guid sessaoId, string? token, CancellationToken ct);
    // Interno: encerra somente a sessao deterministica de uma ocorrencia
    // silenciada pelo token assinado do aviso previo, sem credencial. Nunca
    // exposto por endpoint; quem chama ja verificou a assinatura.
    Task EncerrarSessaoProgramacaoAsync(Guid instalacaoId, Guid sessaoId, CancellationToken ct);
    Task RevogarAsync(string authorization, CancellationToken ct);
}

public sealed class RadarService(IRadarStore store, IEstruturaLeituraV2Repository catalogo,
    IOptions<RadarOptions> options, RadarTokenProtector? protector = null,
    TimeProvider? clock = null) : IRadarService
{
    internal static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<RadarRegistroResponse> RegistrarAsync(CancellationToken ct)
    {
        var id = Guid.NewGuid();
        var secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        var result = await Call(new("register", id, Hash(secret), MaxRegistros: options.Value.MaxRegistrosPorDia), ct);
        return new(id, $"{id:N}.{secret}", DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(result)));
    }

    public async Task<RadarInstalacaoResponse> InstalacaoAsync(string authorization, bool renovar, CancellationToken ct)
    {
        var auth = Parse(authorization);
        var expiry = await Call(auth with { Operacao = renovar ? "renew" : "installation" }, ct);
        return new(auth.InstalacaoId, DateTimeOffset.FromUnixTimeMilliseconds(long.Parse(expiry)));
    }

    public async Task<RadarSessaoResponse?> ConsultarAsync(string authorization, CancellationToken ct)
    {
        var value = await Call(Parse(authorization) with { Operacao = "get" }, ct);
        return value.Length == 0 ? null : JsonSerializer.Deserialize<RadarStoredSession>(value, Json)!.Response();
    }

    public async Task<RadarSessaoResponse> ConfigurarAsync(string authorization, RadarConfigurarRequest request,
        bool ativar, CancellationToken ct)
    {
        var auth = Parse(authorization);
        // Autentica antes de consultar o catálogo; o script autentica novamente na escrita.
        await Call(auth with { Operacao = "installation" }, ct);
        request = await RemapearEValidarAsync(request, ct);
        if (ativar ? request.RevisaoEsperada != 0 || request.SessaoId.HasValue
            : request.RevisaoEsperada < 1 || request.SessaoId.GetValueOrDefault() == Guid.Empty)
            throw new RadarException(400, "revisao_invalida");
        var payload = JsonSerializer.Serialize(request, Json);
        var result = await Call(auth with { Operacao = ativar ? "activate" : "update", Payload = payload,
            Revisao = request.RevisaoEsperada, SessaoId = ativar ? Guid.NewGuid() : request.SessaoId,
            MaxSessoes = options.Value.MaxSessoesAtivas }, ct);
        return JsonSerializer.Deserialize<RadarStoredSession>(result, Json)!.Response();
    }

    public async Task EncerrarAsync(string authorization, Guid sessaoId, CancellationToken ct)
        => await Call(Parse(authorization) with { Operacao = "end", SessaoId = sessaoId }, ct);
    public async Task EncerrarAssinadoAsync(Guid sessaoId, string? token, CancellationToken ct)
    {
        var instalacaoId = protector is null ? null
            : RadarPararToken.Validar(protector, token, sessaoId,
                (clock ?? TimeProvider.System).GetUtcNow());
        if (instalacaoId is not { } owner)
            throw new RadarException(401, "token_parar_invalido");
        // Mesma operacao interna do silenciar: encerra so a sessao com o
        // id exato da instalacao dona do token, sem credencial.
        await EncerrarSessaoProgramacaoAsync(owner, sessaoId, ct);
    }
    public async Task EncerrarSessaoProgramacaoAsync(Guid instalacaoId, Guid sessaoId, CancellationToken ct)
        => await Call(new("scheduled-end", instalacaoId, "", SessaoId: sessaoId), ct);
    public async Task<RadarSessaoResponse> EstenderAsync(string authorization, CancellationToken ct)
    {
        var result = await Call(Parse(authorization) with { Operacao = "extend" }, ct);
        return JsonSerializer.Deserialize<RadarStoredSession>(result, Json)!.Response();
    }
    public async Task<RadarSessaoResponse> EstenderAssinadoAsync(Guid sessaoId, string? token, CancellationToken ct)
    {
        var validado = protector is null ? null
            : RadarEstenderToken.Validar(protector, token, sessaoId,
                (clock ?? TimeProvider.System).GetUtcNow());
        if (validado is not { } dono)
            throw new RadarException(401, "token_estender_invalido");
        var result = await Call(new("extend-signed", dono.InstalacaoId, "",
            SessaoId: sessaoId, BaseFimMs: dono.BaseFimMs), ct);
        return JsonSerializer.Deserialize<RadarStoredSession>(result, Json)!.Response();
    }
    public async Task RevogarAsync(string authorization, CancellationToken ct)
        => await Call(Parse(authorization) with { Operacao = "revoke" }, ct);

    internal async Task ValidarAsync(RadarConfigurarRequest r, CancellationToken ct)
        => await RemapearEValidarAsync(r, ct);

    // Valida e devolve a configuracao pronta para uso. Contexto cuja
    // versao do padrao operacional foi republicada e remapeado para a
    // versao atual do MESMO padrao operacional (mesma linha, mesmo
    // sentido, parada presente na nova versao), em vez de erro
    // permanente: republicacao nao pode derrubar programacao recorrente
    // nem travar a edicao com 422. Sem equivalente seguro (padrao sem
    // versao atual, parada fora da nova versao, identidade divergente),
    // continua 422: sentido ou variante trocados em silencio seriam
    // piores que o erro. Nunca remapeia para outro padrao operacional
    // do sentido, porque variante (expresso, desvio) e escolha do usuario.
    internal async Task<RadarConfigurarRequest> RemapearEValidarAsync(
        RadarConfigurarRequest r, CancellationToken ct)
    {
        var limits = options.Value;
        if (r.ParadaId == Guid.Empty || r.AntecedenciaMinutos is < 2 or > 15
            || r.Contextos is null || r.LinhasSelecionadas is null || r.LinhasPrioritarias is null
            || r.LinhasSelecionadas.Length < 1 || r.LinhasSelecionadas.Length > limits.MaxLinhas
            || r.Contextos.Length < 1 || r.Contextos.Length > limits.MaxContextos
            || r.LinhasPrioritarias.Length > limits.MaxLinhas
            || r.LinhasSelecionadas.Contains(Guid.Empty) || r.LinhasPrioritarias.Contains(Guid.Empty)
            || r.LinhasSelecionadas.Distinct().Count() != r.LinhasSelecionadas.Length
            || r.LinhasPrioritarias.Distinct().Count() != r.LinhasPrioritarias.Length
            || r.Contextos.Any(c => c is null || c.LinhaId == Guid.Empty || c.SentidoId == Guid.Empty
                || c.PadraoOperacionalId == Guid.Empty || c.PadraoVersaoId == Guid.Empty)
            || r.Contextos.Select(c => c.PadraoVersaoId).Distinct().Count() != r.Contextos.Length)
            throw new RadarException(400, "limites_ou_identificadores_invalidos");
        if (r.LinhasPrioritarias.Except(r.LinhasSelecionadas).Any())
            throw new RadarException(422, "prioridade_nao_selecionada");
        if (!r.Contextos.Select(c => c.LinhaId).ToHashSet().SetEquals(r.LinhasSelecionadas))
            throw new RadarException(422, "contexto_incompativel");
        if (await catalogo.BuscarParadaAsync(r.ParadaId, ct) is null)
            throw new RadarException(422, "parada_inexistente");
        var contextos = new List<RadarContexto>(r.Contextos.Length);
        foreach (var c in r.Contextos)
            contextos.Add(await RemapearContextoAsync(c, r.ParadaId, ct));
        // Dois contextos antigos do mesmo padrao podem convergir para a
        // mesma versao atual: um so basta.
        var unicos = contextos.DistinctBy(c => c.PadraoVersaoId).ToArray();
        return unicos.SequenceEqual(r.Contextos) ? r : r with { Contextos = unicos };
    }

    private async Task<RadarContexto> RemapearContextoAsync(
        RadarContexto c, Guid paradaId, CancellationToken ct)
    {
        var itinerary = await catalogo.BuscarItinerarioAsync(c.PadraoVersaoId, ct);
        if (itinerary is not null && itinerary.EhVersaoAtual
            && Confere(itinerary, c, paradaId))
            return c;
        // Identidade da versao antiga precisa conferir com o contexto
        // salvo; versao antiga apagada do catalogo ainda remapeia se o
        // padrao continua no mesmo sentido e a versao atual confere
        // linha, sentido, padrao e parada.
        if (itinerary is not null && (itinerary.LinhaId != c.LinhaId
            || itinerary.SentidoId != c.SentidoId
            || itinerary.PadraoOperacionalId != c.PadraoOperacionalId))
            throw new RadarException(422, "contexto_incompativel_ou_desatualizado");
        var padroes = await catalogo.ListarPadroesAsync(c.SentidoId, ct);
        var versaoAtualId = padroes?
            .FirstOrDefault(p => p.Id == c.PadraoOperacionalId)?.VersaoAtualId;
        if (versaoAtualId is not { } novaVersao || novaVersao == c.PadraoVersaoId)
            throw new RadarException(422, "contexto_incompativel_ou_desatualizado");
        var atual = await catalogo.BuscarItinerarioAsync(novaVersao, ct);
        if (atual is null || !atual.EhVersaoAtual || !Confere(atual, c, paradaId))
            throw new RadarException(422, "contexto_incompativel_ou_desatualizado");
        return c with { PadraoVersaoId = novaVersao };
    }

    private static bool Confere(ItinerarioPadraoVersaoDto itinerary,
        RadarContexto c, Guid paradaId)
        => itinerary.LinhaId == c.LinhaId && itinerary.SentidoId == c.SentidoId
            && itinerary.PadraoOperacionalId == c.PadraoOperacionalId
            && itinerary.Ocorrencias.Any(p => p.ParadaId == paradaId);

    private async Task<string> Call(RadarCommand command, CancellationToken ct)
    {
        var result = await store.ExecutarAsync(command, ct);
        if (result.Status >= 400) throw Erro(result);
        return result.Payload;
    }

    internal static RadarException Erro(RadarStoreResult result)
    {
        var erro = RadarErroStore.TentarLer(result.Payload);
        return erro is null
            ? new RadarException(result.Status, result.Payload)
            : new RadarException(result.Status, erro.Codigo)
                { Motivo = erro.Motivo, SessaoAtiva = erro.SessaoAtiva };
    }

    internal static RadarCommand Parse(string authorization)
    {
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            throw new RadarException(401, "credencial_invalida");
        var token = authorization[7..];
        if (token.Length != 97 || token[32] != '.' || !Guid.TryParseExact(token[..32], "N", out var id)
            || token[33..].Any(c => !char.IsAsciiHexDigit(c)))
            throw new RadarException(401, "credencial_invalida");
        return new("installation", id, Hash(token[33..]));
    }

    private static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(value)));
}
