using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NoPonto.Application.DTOs.Avisos;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Avisos;

// Versao do app e avisos vigentes: configuracao mais banco.
// Criacao/remocao sao administrativas; leitura publica so expoe vigentes.
public sealed class AvisosService(
    IOptions<AppVersaoOptions> versao,
    IOptions<List<AvisoOptions>> avisos,
    TimeProvider clock,
    TransporteDbContext? db = null,
    ILogger<AvisosService>? logger = null,
    IAvisosPushDispatcher? push = null)
{
    public static readonly string[] NiveisValidos = ["informativo", "importante", "obrigatorio"];

    public AppVersaoDto ObterVersao() => new(
        versao.Value.VersaoRecente.Trim(),
        versao.Value.VersaoMinimaSuportada.Trim(),
        versao.Value.UrlAtualizacao.Trim());

    public async Task<IReadOnlyList<AvisoDto>> ListarAtivosAsync(CancellationToken ct = default)
    {
        var agora = clock.GetUtcNow();
        var daConfiguracao = FiltrarAtivos(avisos.Value, agora)
            .Select(a => new AvisoDto(
                a.Id, a.Tipo, a.Titulo, a.Mensagem,
                string.IsNullOrWhiteSpace(a.Url) ? null : a.Url,
                a.Nivel, a.Inicio, a.Fim));

        if (db is null)
            return daConfiguracao.ToList();

        var doBanco = await db.Avisos.AsNoTracking()
            .Where(a => (a.Inicio == null || a.Inicio <= agora) && (a.Fim == null || agora <= a.Fim))
            .OrderByDescending(a => a.CriadoEm)
            .ToListAsync(ct);

        return daConfiguracao
            .Concat(doBanco.Select(a => new AvisoDto(
                a.Id.ToString(), a.Tipo, a.Titulo, a.Mensagem, a.Url, a.Nivel, a.Inicio, a.Fim)))
            .ToList();
    }

    public async Task<IReadOnlyList<AvisoAdminDto>> ListarTodosAsync(CancellationToken ct = default)
    {
        if (db is null)
            return [];
        var todos = await db.Avisos.AsNoTracking()
            .OrderByDescending(a => a.CriadoEm)
            .ToListAsync(ct);
        return todos.Select(a => ParaAdmin(a, pushSolicitado: false)).ToList();
    }

    // Retorna o aviso criado ou a lista de erros de validacao.
    public async Task<(AvisoAdminDto? Aviso, IReadOnlyList<string> Erros)> CriarAsync(
        CriarAvisoRequest pedido, CancellationToken ct = default)
    {
        var erros = Validar(pedido);
        if (erros.Count > 0 || db is null)
            return (null, erros.Count > 0 ? erros : ["Banco indisponivel."]);

        var aviso = new Aviso
        {
            Id = Guid.NewGuid(),
            Tipo = string.IsNullOrWhiteSpace(pedido.Tipo) ? "novidade" : pedido.Tipo.Trim(),
            Titulo = pedido.Titulo!.Trim(),
            Mensagem = pedido.Mensagem!.Trim(),
            Url = string.IsNullOrWhiteSpace(pedido.Url) ? null : pedido.Url.Trim(),
            Nivel = string.IsNullOrWhiteSpace(pedido.Nivel) ? "informativo" : pedido.Nivel.Trim().ToLowerInvariant(),
            Inicio = pedido.Inicio,
            Fim = pedido.Fim,
            CriadoEm = clock.GetUtcNow(),
        };
        db.Avisos.Add(aviso);
        await db.SaveChangesAsync(ct);

        AvisosPushResultado? resultadoPush = null;
        if (pedido.EnviarPush)
        {
            // Falha de push nao desfaz a criacao; o resultado vai na resposta.
            resultadoPush = await DispararPushAsync(
                aviso.Titulo, aviso.Mensagem,
                new { mode = "aviso", avisoId = aviso.Id, tipo = aviso.Tipo, url = aviso.Url },
                aviso.Fim, ct);
        }
        return (ParaAdmin(aviso, pedido.EnviarPush, resultadoPush), []);
    }

    // Anuncia a versao configurada em AppVersao sem criar aviso.
    // Retorna null quando nao ha versao recente configurada.
    public async Task<AnuncioAtualizacaoDto?> AnunciarAtualizacaoAsync(CancellationToken ct = default)
    {
        var versao = ObterVersao();
        if (string.IsNullOrWhiteSpace(versao.VersaoRecente))
            return null;
        var resultado = await DispararPushAsync(
            "Atualizacao disponivel",
            $"A versao {versao.VersaoRecente} do NoPonto ja esta disponivel.",
            new { mode = "atualizacao", versao = versao.VersaoRecente, url = versao.UrlAtualizacao },
            null, ct);
        return new(versao.VersaoRecente, versao.UrlAtualizacao,
            resultado.Status, resultado.Destinatarios, resultado.Enviados, resultado.Falhas);
    }

    private async Task<AvisosPushResultado> DispararPushAsync(
        string titulo, string mensagem, object dados, DateTimeOffset? validoAte, CancellationToken ct)
    {
        if (push is null)
        {
            logger?.LogWarning("Push de aviso solicitado sem dispatcher registrado.");
            return AvisosPushResultado.Bloqueado();
        }
        try
        {
            return await push.EnviarAsync(titulo, mensagem, null, dados, validoAte, ct);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            logger?.LogError("Push de aviso falhou: {Categoria}.", e.GetType().Name);
            return new("falhou", 0, 0, 0);
        }
    }

    public async Task<bool> RemoverAsync(Guid id, CancellationToken ct = default)
    {
        if (db is null)
            return false;
        var aviso = await db.Avisos.FindAsync([id], ct);
        if (aviso is null)
            return false;
        db.Avisos.Remove(aviso);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public static IReadOnlyList<string> Validar(CriarAvisoRequest pedido)
    {
        var erros = new List<string>();
        if (string.IsNullOrWhiteSpace(pedido.Titulo))
            erros.Add("Titulo e obrigatorio.");
        else if (pedido.Titulo.Trim().Length > 120)
            erros.Add("Titulo deve ter no maximo 120 caracteres.");
        if (string.IsNullOrWhiteSpace(pedido.Mensagem))
            erros.Add("Mensagem e obrigatoria.");
        else if (pedido.Mensagem.Trim().Length > 500)
            erros.Add("Mensagem deve ter no maximo 500 caracteres.");
        if (!string.IsNullOrWhiteSpace(pedido.Nivel) &&
            !NiveisValidos.Contains(pedido.Nivel.Trim().ToLowerInvariant()))
            erros.Add("Nivel deve ser informativo, importante ou obrigatorio.");
        if (pedido.Inicio is not null && pedido.Fim is not null && pedido.Fim <= pedido.Inicio)
            erros.Add("Fim deve ser posterior ao inicio.");
        if (!string.IsNullOrWhiteSpace(pedido.Url) &&
            !Uri.TryCreate(pedido.Url.Trim(), UriKind.Absolute, out _))
            erros.Add("Url deve ser um endereco absoluto valido.");
        return erros;
    }

    private static AvisoAdminDto ParaAdmin(
        Aviso a, bool pushSolicitado, AvisosPushResultado? push = null) => new(
        a.Id.ToString(), a.Tipo, a.Titulo, a.Mensagem, a.Url, a.Nivel,
        a.Inicio, a.Fim, a.CriadoEm, pushSolicitado,
        PushEnviado: push is { Enviados: > 0 },
        PushDestinatarios: push?.Destinatarios ?? 0,
        PushStatus: push?.Status);

    // Aviso vigente: dentro da janela [Inicio, Fim] e com id e titulo.
    public static IEnumerable<AvisoOptions> FiltrarAtivos(
        IEnumerable<AvisoOptions> avisos, DateTimeOffset agora) =>
        avisos.Where(a =>
            !string.IsNullOrWhiteSpace(a.Id) &&
            !string.IsNullOrWhiteSpace(a.Titulo) &&
            (a.Inicio is null || a.Inicio <= agora) &&
            (a.Fim is null || agora <= a.Fim));
}
