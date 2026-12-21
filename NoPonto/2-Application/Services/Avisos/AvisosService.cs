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

    // Versao vinda so da variavel de ambiente (AppVersao__*).
    public AppVersaoDto ObterVersao() => new(
        versao.Value.VersaoRecente.Trim(),
        versao.Value.VersaoMinimaSuportada.Trim(),
        versao.Value.UrlAtualizacao.Trim());

    // Versao vigente para o app: o registro mais recente do banco manda;
    // sem registro (ou sem banco), cai para a variavel de ambiente. A
    // versao minima suportada continua vindo do ambiente.
    public async Task<AppVersaoDto> ObterVersaoAsync(CancellationToken ct = default)
    {
        if (db is null)
            return ObterVersao();
        var anunciada = await db.AppVersoesAnunciadas.AsNoTracking()
            .OrderByDescending(v => v.CriadoEmUtc)
            .FirstOrDefaultAsync(ct);
        return MontarVersao(anunciada, ObterVersao());
    }

    public static AppVersaoDto MontarVersao(AppVersaoAnunciada? anunciada, AppVersaoDto doAmbiente) =>
        anunciada is null
            ? doAmbiente
            : new(anunciada.Versao, doAmbiente.VersaoMinimaSuportada, anunciada.Url,
                anunciada.UrlApk, anunciada.TamanhoBytes, anunciada.Sha256);

    // Registra a versao anunciada e dispara o push uma unica vez por
    // versao. Chamar de novo com a mesma versao atualiza os dados do
    // arquivo (url, tamanho, hash) sem disparar outro push; se o push
    // ainda nao saiu (registro sem anunciar ou tentativa que falhou),
    // esta chamada dispara. Retorna o resultado ou os erros de validacao.
    public async Task<(AppVersaoAnunciadaDto? Resultado, IReadOnlyList<string> Erros)> AnunciarVersaoAsync(
        AnunciarAppVersaoRequest pedido, CancellationToken ct = default)
    {
        var erros = ValidarAnuncio(pedido);
        if (erros.Count > 0 || db is null)
            return (null, erros.Count > 0 ? erros : ["Banco indisponivel."]);

        var agora = clock.GetUtcNow();
        var versaoAnunciada = pedido.Versao!.Trim();
        var registro = await db.AppVersoesAnunciadas
            .FirstOrDefaultAsync(v => v.Versao == versaoAnunciada, ct);
        var jaAnunciada = registro?.PushEnviadoEmUtc is not null;

        if (registro is null)
        {
            registro = new AppVersaoAnunciada
            {
                Id = Guid.NewGuid(),
                Versao = versaoAnunciada,
                CriadoEmUtc = agora,
            };
            db.AppVersoesAnunciadas.Add(registro);
        }
        AplicarAnuncio(registro, pedido);
        registro.AtualizadoEmUtc = agora;
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Corrida entre duas chamadas da mesma versao: o indice unico
            // barrou a segunda. Quem gravou primeiro segue com o push;
            // esta chamada so devolve o estado, sem disparar outro.
            db.Entry(registro).State = EntityState.Detached;
            var gravado = await db.AppVersoesAnunciadas.AsNoTracking()
                .FirstOrDefaultAsync(v => v.Versao == versaoAnunciada, ct);
            if (gravado is null)
                throw;
            return (ParaDto(gravado, jaAnunciada: true, push: null), []);
        }

        AvisosPushResultado? resultadoPush = null;
        if (DeveDispararPush(pedido.Anunciar, registro.PushEnviadoEmUtc))
        {
            resultadoPush = await DispararPushAsync(
                "Atualizacao disponivel",
                $"A versao {registro.Versao} do NoPonto ja esta disponivel.",
                DadosPushAtualizacao(registro),
                null, ct);
            if (PushSaiu(resultadoPush.Status))
            {
                registro.PushEnviadoEmUtc = clock.GetUtcNow();
                await db.SaveChangesAsync(ct);
            }
        }
        return (ParaDto(registro, jaAnunciada, resultadoPush), []);
    }

    // Push so sai se pedido e ainda nao carimbado para esta versao.
    public static bool DeveDispararPush(bool anunciar, DateTimeOffset? pushEnviadoEmUtc) =>
        anunciar && pushEnviadoEmUtc is null;

    // Status em que o push foi entregue ao provedor (ou nao havia para
    // quem entregar): carimba e nao repete. Bloqueado/falhou nao
    // carimba, para a proxima chamada tentar de novo.
    public static bool PushSaiu(string status) =>
        status is "enviado" or "parcial" or "sem_destinatarios";

    // Aplica os dados do pedido ao registro. Campo opcional ausente nao
    // apaga o que ja estava gravado; url direta de APK e deduzida
    // quando a propria Url ja aponta para o arquivo.
    public static void AplicarAnuncio(AppVersaoAnunciada registro, AnunciarAppVersaoRequest pedido)
    {
        registro.Url = pedido.Url!.Trim();
        var urlApk = string.IsNullOrWhiteSpace(pedido.UrlApk) ? null : pedido.UrlApk.Trim();
        urlApk ??= registro.Url.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)
            ? registro.Url
            : null;
        if (urlApk is not null)
            registro.UrlApk = urlApk;
        if (pedido.TamanhoBytes is not null)
            registro.TamanhoBytes = pedido.TamanhoBytes;
        if (!string.IsNullOrWhiteSpace(pedido.Sha256))
            registro.Sha256 = pedido.Sha256.Trim().ToLowerInvariant();
    }

    public static IReadOnlyList<string> ValidarAnuncio(AnunciarAppVersaoRequest pedido)
    {
        var erros = new List<string>();
        if (string.IsNullOrWhiteSpace(pedido.Versao))
            erros.Add("Versao e obrigatoria.");
        else if (pedido.Versao.Trim().Length > 40)
            erros.Add("Versao deve ter no maximo 40 caracteres.");
        if (string.IsNullOrWhiteSpace(pedido.Url))
            erros.Add("Url e obrigatoria.");
        else if (!Uri.TryCreate(pedido.Url.Trim(), UriKind.Absolute, out var url)
            || url.Scheme is not ("http" or "https"))
            erros.Add("Url deve ser um endereco http(s) absoluto valido.");
        else if (pedido.Url.Trim().Length > 1000)
            erros.Add("Url deve ter no maximo 1000 caracteres.");
        if (!string.IsNullOrWhiteSpace(pedido.UrlApk)
            && (!Uri.TryCreate(pedido.UrlApk.Trim(), UriKind.Absolute, out var urlApk)
                || urlApk.Scheme is not ("http" or "https")))
            erros.Add("UrlApk deve ser um endereco http(s) absoluto valido.");
        else if (pedido.UrlApk?.Trim().Length > 1000)
            erros.Add("UrlApk deve ter no maximo 1000 caracteres.");
        if (pedido.TamanhoBytes is <= 0)
            erros.Add("TamanhoBytes deve ser maior que zero.");
        if (!string.IsNullOrWhiteSpace(pedido.Sha256) && !Sha256Valido(pedido.Sha256.Trim()))
            erros.Add("Sha256 deve ser o hash hexadecimal de 64 caracteres.");
        return erros;
    }

    public static bool Sha256Valido(string valor) =>
        valor.Length == 64 && valor.All(c => char.IsAsciiHexDigit(c));

    private static object DadosPushAtualizacao(AppVersaoAnunciada registro) => new
    {
        mode = "atualizacao",
        versao = registro.Versao,
        url = registro.Url,
        urlApk = registro.UrlApk,
        tamanhoBytes = registro.TamanhoBytes,
        sha256 = registro.Sha256,
    };

    private static AppVersaoAnunciadaDto ParaDto(
        AppVersaoAnunciada registro, bool jaAnunciada, AvisosPushResultado? push) => new(
        registro.Versao, registro.Url, registro.UrlApk, registro.TamanhoBytes, registro.Sha256,
        jaAnunciada,
        push?.Status ?? (jaAnunciada ? "ja_anunciada" : "nao_solicitado"),
        push?.Destinatarios ?? 0, push?.Enviados ?? 0, push?.Falhas ?? 0);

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

    // Anuncia manualmente a versao vigente (banco ou AppVersao) sem
    // criar aviso. E o botao do painel: dispara mesmo se o CI ja
    // anunciou, porque reanunciar e decisao de quem clicou. Retorna
    // null quando nao ha versao recente.
    public async Task<AnuncioAtualizacaoDto?> AnunciarAtualizacaoAsync(CancellationToken ct = default)
    {
        var versao = await ObterVersaoAsync(ct);
        if (string.IsNullOrWhiteSpace(versao.VersaoRecente))
            return null;
        var resultado = await DispararPushAsync(
            "Atualizacao disponivel",
            $"A versao {versao.VersaoRecente} do NoPonto ja esta disponivel.",
            new
            {
                mode = "atualizacao",
                versao = versao.VersaoRecente,
                url = versao.UrlAtualizacao,
                urlApk = versao.UrlApk,
                tamanhoBytes = versao.TamanhoBytes,
                sha256 = versao.Sha256,
            },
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
            return await push.EnviarAsync(titulo, mensagem, dados, validoAte, ct);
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
