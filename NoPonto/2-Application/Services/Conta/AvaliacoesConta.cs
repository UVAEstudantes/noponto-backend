using System.Linq.Expressions;
using System.Text;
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
    public const int MaximoCaracteresEtiqueta = 24;
    public const int MaximoComentario = 280;
    // Abaixo disso media, distribuicao e etiquetas agregadas somem do
    // resumo: agregado de pouca gente entrega a nota de cada um.
    public const int MinimoParaResumo = 5;
    // Paginacao da lista publica: pagina 1-based, tamanho padrao e
    // teto por pagina. Valor fora da faixa e ajustado, nao recusado.
    public const int TamanhoPadraoPagina = 10;
    public const int TamanhoMaximoPagina = 50;

    private TimeProvider Clock => clock ?? TimeProvider.System;

    // Etiquetas fechadas por alvo. O codigo viaja na API e o app
    // mostra o rotulo: linha pontual, atrasa muito, lotada,
    // confortavel, ar-condicionado, motorista gentil, passa pouco,
    // segura; parada coberta, iluminada, segura, suja, sem banco,
    // acessivel, movimentada, informacao clara. Alem das fechadas, a
    // pessoa pode escrever etiqueta personalizada de ate 2 palavras.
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

    // Etiqueta personalizada: 1 ou 2 palavras de letras (com acento)
    // e numeros, hifen so dentro da palavra. Sem HTML, link nem
    // pontuacao, porque o conjunto de caracteres nao deixa passar.
    [GeneratedRegex(
        @"^[\p{L}0-9]+(?:-[\p{L}0-9]+)*(?: [\p{L}0-9]+(?:-[\p{L}0-9]+)*)?$")]
    private static partial Regex EtiquetaPersonalizada();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Espacos();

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
        var vistas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var algumaInvalida = false;
        foreach (var bruta in pedido.Etiquetas ?? [])
        {
            if (string.IsNullOrWhiteSpace(bruta)) continue;
            if (!TentarNormalizarEtiqueta(bruta, permitidas, out var etiqueta))
            {
                algumaInvalida = true;
                continue;
            }
            // Repetida so muda a caixa: conta uma vez, fica a primeira.
            if (vistas.Add(etiqueta))
                etiquetas.Add(etiqueta);
        }
        if (algumaInvalida)
            erros.Add(
                "Etiqueta invalida: use ate 2 palavras e no maximo " +
                $"{MaximoCaracteresEtiqueta} caracteres, so letras, " +
                "numeros, espaco e hifen.");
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

    // Etiqueta fechada volta no codigo canonico, em minusculas.
    // Personalizada volta como a pessoa escreveu, com espacos
    // normalizados para um so e acento composto; no maximo 2
    // palavras e 24 caracteres de texto puro.
    internal static bool TentarNormalizarEtiqueta(
        string bruta, IReadOnlySet<string> fechadas, out string etiqueta)
    {
        var limpa = Espacos().Replace(
            bruta.Normalize(NormalizationForm.FormC), " ").Trim();
        var codigo = limpa.ToLowerInvariant();
        if (fechadas.Contains(codigo))
        {
            etiqueta = codigo;
            return true;
        }
        etiqueta = limpa;
        return limpa.Length is > 0 and <= MaximoCaracteresEtiqueta &&
               EtiquetaPersonalizada().IsMatch(limpa);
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
        // Personalizada que so muda a caixa e a mesma etiqueta no
        // agregado; mostra a grafia mais usada, desempate pela menor.
        var etiquetas = avaliacoes
            .SelectMany(a => a.Etiquetas)
            .GroupBy(e => e.ToLowerInvariant())
            .Select(g => new EtiquetaResumoDto(
                g.GroupBy(e => e)
                    .OrderByDescending(x => x.Count())
                    .ThenBy(x => x.Key, StringComparer.Ordinal)
                    .First().Key,
                g.Count()))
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
        if (ErroParaAvaliar(conta) is { } impedimento)
            return new(Erro: impedimento);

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

    // Quem pode criar ou editar avaliacao: precisa de nome de
    // exibicao, nao pode estar com troca de nome obrigatoria
    // pendente nem bloqueado pela moderacao. Apagar a propria
    // continua podendo sempre.
    internal static string? ErroParaAvaliar(ContaUsuario conta) =>
        conta.NomeExibicao is null
            ? "nome_exibicao_necessario"
            : conta.TrocaNomeObrigatoriaEm is not null
                ? "troca_nome_necessaria"
                : conta.AvaliacoesBloqueadasEm is not null
                    ? "avaliacoes_bloqueadas"
                    : null;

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

    // Ordenacao da lista de avaliacoes do alvo. Vazia vale recentes;
    // qualquer outro valor e recusado em vez de cair no padrao.
    internal static string? NormalizarOrdenacao(string? ordenacao) =>
        (ordenacao ?? "").Trim().ToLowerInvariant() switch
        {
            "" or "recentes" => "recentes",
            "antigas" => "antigas",
            "nota_maior" => "nota_maior",
            "nota_menor" => "nota_menor",
            _ => null,
        };

    // Filtro por nota e ordenacao da lista do alvo, na entidade e
    // antes de paginar e de virar DTO, com desempate por data e id
    // para a pagina nao repetir nem pular avaliacao entre chamadas.
    // Nao filtra comentario: so nota e nota com etiqueta listam.
    internal static IOrderedQueryable<T> FiltrarEOrdenarListadas<T>(
        IQueryable<T> consulta, string ordem, int? nota,
        Expression<Func<T, int>> notaDe,
        Expression<Func<T, DateTimeOffset>> dataDe,
        Expression<Func<T, Guid>> idDe)
    {
        if (nota is { } notaFiltro)
            consulta = consulta.Where(Expression.Lambda<Func<T, bool>>(
                Expression.Equal(
                    notaDe.Body, Expression.Constant(notaFiltro)),
                notaDe.Parameters));
        return ordem switch
        {
            "antigas" => consulta.OrderBy(dataDe).ThenBy(idDe),
            "nota_maior" => consulta.OrderByDescending(notaDe)
                .ThenByDescending(dataDe).ThenByDescending(idDe),
            "nota_menor" => consulta.OrderBy(notaDe)
                .ThenByDescending(dataDe).ThenByDescending(idDe),
            _ => consulta.OrderByDescending(dataDe)
                .ThenByDescending(idDe),
        };
    }

    // Ajusta pagina e tamanho para a faixa aceita e calcula quantas
    // avaliacoes pular. O pulo e long para pagina enorme nao
    // estourar int e virar pulo negativo.
    internal static (int Pagina, int Tamanho, long Pular)
        NormalizarPaginacao(int pagina, int tamanho)
    {
        pagina = Math.Max(1, pagina);
        tamanho = Math.Clamp(tamanho, 1, TamanhoMaximoPagina);
        return (pagina, tamanho, (long)(pagina - 1) * tamanho);
    }

    // Existe proxima pagina quando a pagina atual nao alcanca o fim
    // da lista ja filtrada. Conta em long pelo mesmo motivo acima.
    internal static bool TemMais(int pagina, int tamanho, int total) =>
        (long)pagina * tamanho < total;

    // Resumo publico do alvo, sem login. A lista paginada traz todas
    // as avaliacoes visiveis, com ou sem comentario (so nota e
    // nota com etiqueta tambem aparecem, com Comentario nulo), na
    // ordenacao pedida e com filtro opcional por nota; media,
    // distribuicao e etiquetas agregadas ignoram o filtro.
    // Total e TotalComentarios sao o total da lista ja filtrado,
    // contando as sem comentario; TotalComentarios mantem o nome
    // por compatibilidade e TemMais usa esse mesmo total.
    public async Task<ResultadoAvaliacao> ResumoAsync(
        string? tipoAlvo, string? alvoId, int pagina, int tamanho,
        string? ordenacao, int? nota, CancellationToken ct)
    {
        var erros = new List<string>(
            ValidarAlvo(tipoAlvo, alvoId, out var tipo, out var alvo));
        var ordem = NormalizarOrdenacao(ordenacao);
        if (ordem is null)
            erros.Add(
                "ordenacao deve ser recentes, antigas, nota_maior ou nota_menor.");
        if (nota is < 1 or > 5)
            erros.Add("nota deve ser de 1 a 5.");
        if (erros.Count > 0) return new(Erros: erros);
        long pular;
        (pagina, tamanho, pular) = NormalizarPaginacao(pagina, tamanho);

        var agora = Clock.GetUtcNow();
        var visiveis =
            from a in db.ContasAvaliacoes
            join c in db.ContasUsuarios on a.ContaId equals c.Id
            where a.TipoAlvo == tipo && a.AlvoId == alvo &&
                  a.ApagadoEm == null && a.OcultaEm == null &&
                  c.NomeExibicao != null && c.BanidaEm == null &&
                  (c.SuspensaAte == null || c.SuspensaAte <= agora)
            select new
            {
                Avaliacao = a,
                c.NomeExibicao,
                c.AvatarTipo,
                c.AvatarCor,
                c.AvatarOpcao,
            };

        var notas = await visiveis
            .Select(x => new { x.Avaliacao.Nota, x.Avaliacao.Etiquetas })
            .ToListAsync(ct);
        var (media, distribuicao, etiquetas) = CalcularResumo(
            notas.Select(n => (n.Nota, LerEtiquetas(n.Etiquetas))).ToList());

        var listadas = FiltrarEOrdenarListadas(
            visiveis, ordem!, nota,
            x => x.Avaliacao.Nota,
            x => x.Avaliacao.AtualizadoEm,
            x => x.Avaliacao.Id);
        var totalComentarios = await listadas.CountAsync(ct);
        // Pagina alem do fim volta vazia; o pulo e limitado ao total
        // antes de virar int, para pagina enorme nao estourar.
        var linhas = await listadas
            .Skip((int)Math.Min(pular, totalComentarios))
            .Take(tamanho)
            .Select(x => new
            {
                x.Avaliacao.Id,
                x.NomeExibicao,
                x.AvatarTipo,
                x.AvatarCor,
                x.AvatarOpcao,
                x.Avaliacao.Nota,
                x.Avaliacao.Etiquetas,
                x.Avaliacao.Comentario,
                x.Avaliacao.AtualizadoEm,
            })
            .ToListAsync(ct);
        var comentarios = linhas.Select(l => new ComentarioAvaliacaoDto(
            l.Id, l.NomeExibicao!, l.AvatarTipo,
            l.AvatarCor ?? ContaService.AvatarCorPadrao, l.AvatarOpcao,
            l.Nota, LerEtiquetas(l.Etiquetas),
            l.Comentario, MesAno(l.AtualizadoEm))).ToList();

        return new(Resumo: new ResumoAvaliacoesDto(
            tipo, alvo, notas.Count, media, distribuicao, etiquetas,
            comentarios, pagina, tamanho, totalComentarios,
            totalComentarios, TemMais(pagina, tamanho, totalComentarios)));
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
            var comEtiqueta = ComEtiquetaBusca(db, padrao);
            consulta = consulta.Where(x =>
                (x.Conta.NomeExibicaoNormalizado != null &&
                 x.Conta.NomeExibicaoNormalizado.Contains(nomeBusca)) ||
                (x.Avaliacao.Comentario != null &&
                 EF.Functions.ILike(x.Avaliacao.Comentario, padrao)) ||
                comEtiqueta.Any(a => a.Id == x.Avaliacao.Id));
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

    // Etiquetas moram em jsonb: ILIKE direto nao existe para jsonb,
    // entao a subconsulta converte para texto. Assim a busca da
    // moderacao acha etiqueta fechada pelo codigo e personalizada
    // pelo texto, inteira ou parcial, sem diferenciar caixa.
    internal static IQueryable<ContaAvaliacao> ComEtiquetaBusca(
        TransporteDbContext db, string padrao) =>
        db.ContasAvaliacoes.FromSqlInterpolated(
            $"SELECT * FROM \"ContasAvaliacoes\" WHERE \"Etiquetas\" IS NOT NULL AND \"Etiquetas\"::text ILIKE {padrao} ESCAPE '\\'");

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
