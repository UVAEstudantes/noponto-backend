using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Conta;

public sealed record ResultadoAvaliacao(
    MinhaAvaliacaoDto? Avaliacao = null,
    ResumoAvaliacoesDto? Resumo = null,
    bool Criada = false,
    IReadOnlyList<string>? Erros = null,
    string? Erro = null,
    int? RetryAfterSegundos = null);

public sealed record AvaliacaoValidada(
    string TipoAlvo, string AlvoId, string? Modal, int Nota,
    IReadOnlyList<string> Etiquetas, string? Comentario);

// Avaliacoes e comentarios de linha e de parada/estacao. So avalia
// quem esta logado e ja tem nome de exibicao, porque e esse nome que
// aparece para outras pessoas; login e id da conta nunca vao para a
// resposta publica. Uma avaliacao viva por conta e alvo, criar e
// editar pelo mesmo PUT.
public sealed partial class AvaliacoesConta(
    TransporteDbContext db,
    ContaService contas,
    LimiteConta limite,
    TimeProvider? clock = null)
{
    public const int MaximoEtiquetas = 3;
    public const int MaximoComentario = 280;
    // Abaixo disso media, distribuicao e etiquetas agregadas somem do
    // resumo: agregado de pouca gente entrega a nota de cada um.
    public const int MinimoParaResumo = 5;

    private TimeProvider Clock => clock ?? TimeProvider.System;

    // Etiquetas fechadas por alvo. O codigo viaja na API e o app
    // mostra o rotulo: linha pontual, atrasa muito, lotada,
    // confortavel, ar-condicionado, motorista gentil, passa pouco,
    // segura; parada coberta, iluminada, segura, suja, sem banco,
    // acessivel, movimentada, informacao clara.
    public static readonly IReadOnlySet<string> EtiquetasLinha =
        new HashSet<string>
        {
            "pontual", "atrasa_muito", "lotada", "confortavel",
            "ar_condicionado", "motorista_gentil", "passa_pouco",
            "segura",
        };

    public static readonly IReadOnlySet<string> EtiquetasParada =
        new HashSet<string>
        {
            "coberta", "iluminada", "segura", "suja", "sem_banco",
            "acessivel", "movimentada", "informacao_clara",
        };

    private static readonly HashSet<string> Modais =
        ["onibus", "brt", "vlt", "trem", "metro", "barca"];

    [GeneratedRegex(@"<\s*/?\s*[a-zA-Z][^>]*>")]
    private static partial Regex TagHtml();

    [GeneratedRegex(@"https?://|www\.", RegexOptions.IgnoreCase)]
    private static partial Regex Link();

    [GeneratedRegex(@"(.)\1{20,}", RegexOptions.Singleline)]
    private static partial Regex Repeticao();

    public static IReadOnlyList<string> ValidarAlvo(
        string? tipoAlvo, string? alvoId,
        out string tipo, out string alvo)
    {
        tipo = (tipoAlvo ?? "").Trim().ToLowerInvariant();
        alvo = (alvoId ?? "").Trim();
        var erros = new List<string>();
        if (tipo is not ("linha" or "parada"))
            erros.Add("tipoAlvo deve ser linha ou parada.");
        if (alvo.Length is 0 or > 120 || alvo.Any(char.IsControl))
            erros.Add("alvoId invalido.");
        return erros;
    }

    public static IReadOnlyList<string> Validar(
        SalvarAvaliacaoRequest pedido, out AvaliacaoValidada? validada)
    {
        validada = null;
        var erros = new List<string>(
            ValidarAlvo(pedido.TipoAlvo, pedido.AlvoId, out var tipo, out var alvo));

        var modal = (pedido.Modal ?? "").Trim().ToLowerInvariant();
        if (modal.Length == 0) modal = null!;
        else if (!Modais.Contains(modal))
            erros.Add("Modal invalido.");

        if (pedido.Nota is < 1 or > 5)
            erros.Add("Nota deve ser de 1 a 5.");

        var permitidas = tipo == "parada" ? EtiquetasParada : EtiquetasLinha;
        var etiquetas = new List<string>();
        foreach (var bruta in pedido.Etiquetas ?? [])
        {
            var etiqueta = (bruta ?? "").Trim().ToLowerInvariant();
            if (etiqueta.Length == 0 || etiquetas.Contains(etiqueta))
                continue;
            if (!permitidas.Contains(etiqueta))
                erros.Add("Etiqueta invalida para esse alvo.");
            else
                etiquetas.Add(etiqueta);
        }
        if (etiquetas.Count > MaximoEtiquetas)
            erros.Add($"No maximo {MaximoEtiquetas} etiquetas por avaliacao.");

        var comentario = LimparComentario(pedido.Comentario);
        if (comentario is { Length: > MaximoComentario })
            erros.Add(
                $"Comentario deve ter no maximo {MaximoComentario} caracteres.");
        else if (comentario is not null && TagHtml().IsMatch(comentario))
            erros.Add("Comentario deve ser texto puro, sem HTML.");
        else if (comentario is not null && Link().Matches(comentario).Count > 1)
            erros.Add("Comentario pode ter no maximo um link.");
        else if (comentario is not null && Repeticao().IsMatch(comentario))
            erros.Add("Comentario com repeticao demais.");

        if (erros.Count == 0)
            validada = new AvaliacaoValidada(
                tipo, alvo, modal, pedido.Nota, etiquetas, comentario);
        return erros;
    }

    // Texto puro: some controle, quebra de linha repetida vira uma em
    // branco e vazio vira nulo.
    public static string? LimparComentario(string? comentario)
    {
        if (string.IsNullOrWhiteSpace(comentario)) return null;
        var limpo = new string(comentario
            .Select(c => c == '\t' ? ' ' : c)
            .Where(c => c == '\n' || !char.IsControl(c))
            .ToArray())
            .Replace("\r", "");
        limpo = Regex.Replace(limpo, "\n{3,}", "\n\n").Trim();
        return limpo.Length == 0 ? null : limpo;
    }

    public static string MesAno(DateTimeOffset quando) =>
        quando.ToOffset(TimeSpan.FromHours(-3)).ToString("yyyy-MM");

    public static string IdCurto(Guid id) => id.ToString("N")[..8];

    public static IReadOnlyList<string> LerEtiquetas(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // Agregado do resumo. Com menos de 5 avaliacoes tudo vem nulo.
    internal static (double? Media,
        IReadOnlyDictionary<string, int>? Distribuicao,
        IReadOnlyList<EtiquetaResumoDto>? Etiquetas) CalcularResumo(
        IReadOnlyList<(int Nota, IReadOnlyList<string> Etiquetas)> avaliacoes)
    {
        if (avaliacoes.Count < MinimoParaResumo)
            return (null, null, null);
        var media = Math.Round(
            avaliacoes.Average(a => a.Nota), 1, MidpointRounding.AwayFromZero);
        var distribuicao = Enumerable.Range(1, 5).ToDictionary(
            nota => nota.ToString(),
            nota => avaliacoes.Count(a => a.Nota == nota));
        var etiquetas = avaliacoes
            .SelectMany(a => a.Etiquetas)
            .GroupBy(e => e)
            .Select(g => new EtiquetaResumoDto(g.Key, g.Count()))
            .OrderByDescending(e => e.Total)
            .ThenBy(e => e.Codigo, StringComparer.Ordinal)
            .ToList();
        return (media, distribuicao, etiquetas);
    }

    public async Task<ResultadoAvaliacao> SalvarAsync(
        string? token, SalvarAvaliacaoRequest pedido, CancellationToken ct)
    {
        var conta = await contas.ResolverContaAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");
        if (conta.NomeExibicao is null)
            return new(Erro: "nome_exibicao_necessario");
        if (conta.AvaliacoesBloqueadasEm is not null)
            return new(Erro: "avaliacoes_bloqueadas");

        var erros = Validar(pedido, out var validada);
        if (erros.Count > 0) return new(Erros: erros);

        // Limite por conta antes de gravar: criar e editar contam
        // juntos, para nao virar spam em muitos alvos.
        var espera = limite.Registrar(
            $"avaliar:{conta.Id}", 20, TimeSpan.FromHours(1));
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        var agora = Clock.GetUtcNow();
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"avaliacao:{conta.Id}:{validada!.TipoAlvo}:{validada.AlvoId}"}, 0))",
            ct);
        var existente = await db.ContasAvaliacoes.FirstOrDefaultAsync(
            a => a.ContaId == conta.Id &&
                 a.TipoAlvo == validada.TipoAlvo &&
                 a.AlvoId == validada.AlvoId &&
                 a.ApagadoEm == null, ct);
        var criada = existente is null;
        var avaliacao = existente ?? new ContaAvaliacao
        {
            Id = Guid.NewGuid(),
            ContaId = conta.Id,
            TipoAlvo = validada.TipoAlvo,
            AlvoId = validada.AlvoId,
            CriadoEm = agora,
        };
        avaliacao.Modal = validada.Modal;
        avaliacao.Nota = validada.Nota;
        avaliacao.Etiquetas = JsonSerializer.Serialize(validada.Etiquetas);
        avaliacao.Comentario = validada.Comentario;
        avaliacao.AtualizadoEm = agora;
        // Editar nao desoculta: quem restaura e a administracao.
        if (criada) db.ContasAvaliacoes.Add(avaliacao);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new(Avaliacao: MinhaDto(avaliacao), Criada: criada);
    }

    public async Task<ResultadoAvaliacao> MinhaAsync(
        string? token, string? tipoAlvo, string? alvoId, CancellationToken ct)
    {
        var conta = await contas.ResolverContaAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");
        var erros = ValidarAlvo(tipoAlvo, alvoId, out var tipo, out var alvo);
        if (erros.Count > 0) return new(Erros: erros);
        var avaliacao = await db.ContasAvaliacoes.FirstOrDefaultAsync(
            a => a.ContaId == conta.Id && a.TipoAlvo == tipo &&
                 a.AlvoId == alvo && a.ApagadoEm == null, ct);
        return avaliacao is null
            ? new(Erro: "avaliacao_nao_encontrada")
            : new(Avaliacao: MinhaDto(avaliacao));
    }

    // Apagar a propria sempre pode, mesmo bloqueada ou sem nome de
    // exibicao: tirar conteudo do ar nao depende de permissao.
    public async Task<ResultadoAvaliacao> ApagarAsync(
        string? token, string? tipoAlvo, string? alvoId, CancellationToken ct)
    {
        var conta = await contas.ResolverContaAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");
        var erros = ValidarAlvo(tipoAlvo, alvoId, out var tipo, out var alvo);
        if (erros.Count > 0) return new(Erros: erros);
        var avaliacao = await db.ContasAvaliacoes.FirstOrDefaultAsync(
            a => a.ContaId == conta.Id && a.TipoAlvo == tipo &&
                 a.AlvoId == alvo && a.ApagadoEm == null, ct);
        if (avaliacao is null) return new(Erro: "avaliacao_nao_encontrada");
        var agora = Clock.GetUtcNow();
        avaliacao.ApagadoEm = agora;
        avaliacao.AtualizadoEm = agora;
        avaliacao.Comentario = null;
        avaliacao.Etiquetas = null;
        await db.SaveChangesAsync(ct);
        return new();
    }

    // Resumo publico do alvo, sem login. Comentarios recentes
    // paginados sao as avaliacoes visiveis com texto; avaliacao sem
    // comentario conta so no resumo.
    public async Task<ResultadoAvaliacao> ResumoAsync(
        string? tipoAlvo, string? alvoId, int pagina, int tamanho,
        CancellationToken ct)
    {
        var erros = ValidarAlvo(tipoAlvo, alvoId, out var tipo, out var alvo);
        if (erros.Count > 0) return new(Erros: erros);
        pagina = Math.Max(1, pagina);
        tamanho = Math.Clamp(tamanho, 1, 50);

        var visiveis =
            from a in db.ContasAvaliacoes
            join c in db.ContasUsuarios on a.ContaId equals c.Id
            where a.TipoAlvo == tipo && a.AlvoId == alvo &&
                  a.ApagadoEm == null && a.OcultaEm == null &&
                  c.NomeExibicao != null
            select new { Avaliacao = a, c.NomeExibicao };

        var notas = await visiveis
            .Select(x => new { x.Avaliacao.Nota, x.Avaliacao.Etiquetas })
            .ToListAsync(ct);
        var (media, distribuicao, etiquetas) = CalcularResumo(
            notas.Select(n => (n.Nota, LerEtiquetas(n.Etiquetas))).ToList());

        var comComentario = visiveis.Where(
            x => x.Avaliacao.Comentario != null);
        var totalComentarios = await comComentario.CountAsync(ct);
        var linhas = await comComentario
            .OrderByDescending(x => x.Avaliacao.AtualizadoEm)
            .ThenByDescending(x => x.Avaliacao.Id)
            .Skip((pagina - 1) * tamanho)
            .Take(tamanho)
            .Select(x => new
            {
                x.NomeExibicao,
                x.Avaliacao.Nota,
                x.Avaliacao.Etiquetas,
                x.Avaliacao.Comentario,
                x.Avaliacao.AtualizadoEm,
            })
            .ToListAsync(ct);
        var comentarios = linhas.Select(l => new ComentarioAvaliacaoDto(
            l.NomeExibicao!, l.Nota, LerEtiquetas(l.Etiquetas),
            l.Comentario!, MesAno(l.AtualizadoEm))).ToList();

        return new(Resumo: new ResumoAvaliacoesDto(
            tipo, alvo, notas.Count, media, distribuicao, etiquetas,
            comentarios, pagina, tamanho, totalComentarios));
    }

    public async Task<(IReadOnlyList<AvaliacaoAdminDto> Itens, int Total)>
        ListarAdminAsync(
            int pagina, int tamanho, string? tipoAlvo, string? alvoId,
            bool? oculta, string? busca, CancellationToken ct)
    {
        pagina = Math.Max(1, pagina);
        tamanho = Math.Clamp(tamanho, 1, 100);
        var consulta =
            from a in db.ContasAvaliacoes
            join c in db.ContasUsuarios on a.ContaId equals c.Id
            where a.ApagadoEm == null
            select new { Avaliacao = a, Conta = c };
        var tipo = (tipoAlvo ?? "").Trim().ToLowerInvariant();
        if (tipo.Length > 0)
            consulta = consulta.Where(x => x.Avaliacao.TipoAlvo == tipo);
        var alvo = (alvoId ?? "").Trim();
        if (alvo.Length > 0)
            consulta = consulta.Where(x => x.Avaliacao.AlvoId == alvo);
        if (oculta is { } soOcultas)
            consulta = consulta.Where(x =>
                soOcultas
                    ? x.Avaliacao.OcultaEm != null
                    : x.Avaliacao.OcultaEm == null);
        var termo = (busca ?? "").Trim();
        if (termo.Length > 0)
        {
            var nomeBusca = ContaService.NormalizarNomeExibicao(termo);
            var padrao = "%" + termo
                .Replace("\\", "\\\\").Replace("%", "\\%")
                .Replace("_", "\\_") + "%";
            consulta = consulta.Where(x =>
                (x.Conta.NomeExibicaoNormalizado != null &&
                 x.Conta.NomeExibicaoNormalizado.Contains(nomeBusca)) ||
                (x.Avaliacao.Comentario != null &&
                 EF.Functions.ILike(x.Avaliacao.Comentario, padrao)));
        }

        var total = await consulta.CountAsync(ct);
        var linhas = await consulta
            .OrderByDescending(x => x.Avaliacao.AtualizadoEm)
            .ThenByDescending(x => x.Avaliacao.Id)
            .Skip((pagina - 1) * tamanho)
            .Take(tamanho)
            .ToListAsync(ct);
        return (linhas.Select(l => AdminDto(l.Avaliacao, l.Conta)).ToList(),
            total);
    }

    public async Task<AvaliacaoAdminDto?> OcultarAdminAsync(
        Guid id, bool ocultar, CancellationToken ct)
    {
        var (avaliacao, conta) = await CarregarAdminAsync(id, ct);
        if (avaliacao is null || conta is null) return null;
        avaliacao.OcultaEm = ocultar
            ? avaliacao.OcultaEm ?? Clock.GetUtcNow()
            : null;
        await db.SaveChangesAsync(ct);
        return AdminDto(avaliacao, conta);
    }

    // Apagar pela administracao e fisico, diferente da lapide de quem
    // apaga a propria.
    public async Task<bool> ApagarAdminAsync(Guid id, CancellationToken ct)
    {
        var avaliacao = await db.ContasAvaliacoes
            .FirstOrDefaultAsync(a => a.Id == id, ct);
        if (avaliacao is null) return false;
        db.ContasAvaliacoes.Remove(avaliacao);
        await db.SaveChangesAsync(ct);
        return true;
    }

    // Bloquear ou desbloquear a conta autora a partir da avaliacao,
    // sem a administracao precisar do login nem do id inteiro.
    public async Task<BloqueioAvaliacoesDto?> BloquearAdminAsync(
        Guid id, bool bloquear, CancellationToken ct)
    {
        var (avaliacao, conta) = await CarregarAdminAsync(id, ct);
        if (avaliacao is null || conta is null) return null;
        conta.AvaliacoesBloqueadasEm = bloquear
            ? conta.AvaliacoesBloqueadasEm ?? Clock.GetUtcNow()
            : null;
        await db.SaveChangesAsync(ct);
        return new BloqueioAvaliacoesDto(
            IdCurto(conta.Id), conta.NomeExibicao,
            conta.AvaliacoesBloqueadasEm is not null);
    }

    private async Task<(ContaAvaliacao?, ContaUsuario?)> CarregarAdminAsync(
        Guid id, CancellationToken ct)
    {
        var avaliacao = await db.ContasAvaliacoes.FirstOrDefaultAsync(
            a => a.Id == id && a.ApagadoEm == null, ct);
        if (avaliacao is null) return (null, null);
        var conta = await db.ContasUsuarios.FirstOrDefaultAsync(
            c => c.Id == avaliacao.ContaId, ct);
        return (avaliacao, conta);
    }

    private static MinhaAvaliacaoDto MinhaDto(ContaAvaliacao a) => new(
        a.TipoAlvo, a.AlvoId, a.Modal, a.Nota, LerEtiquetas(a.Etiquetas),
        a.Comentario, a.OcultaEm is not null, a.CriadoEm, a.AtualizadoEm);

    private static AvaliacaoAdminDto AdminDto(
        ContaAvaliacao a, ContaUsuario c) => new(
        a.Id, a.TipoAlvo, a.AlvoId, a.Modal, a.Nota,
        LerEtiquetas(a.Etiquetas), a.Comentario, a.OcultaEm is not null,
        a.CriadoEm, a.AtualizadoEm, c.NomeExibicao, IdCurto(c.Id),
        c.AvaliacoesBloqueadasEm is not null);
}
