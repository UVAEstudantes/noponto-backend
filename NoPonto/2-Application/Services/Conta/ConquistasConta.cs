using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Conta;

// Conquistas, XP, nivel, banner e destaque da conta, parte do
// ContaService. O catalogo fechado abaixo espelha o catalogo do
// app (id e XP de cada trofeu, feriados anuais incluidos): e ele
// que soma o XP, entao cliente nenhum inventa XP nem nivel.
// Trofeu novo no app precisa entrar aqui no mesmo ciclo, senao a
// sincronizacao devolve o id em ignoradas e nao guarda.
public sealed partial class ContaService
{
    public const int MaxDestaqueConquistas = 3;
    // Abaixo disto a raridade e "ainda_medindo", sem percentual.
    public const int AmostraMinimaRaridade = 30;
    public const string BannerPadrao = "baia";
    public const string CorBannerPadrao = "dourado";

    public static readonly IReadOnlySet<string> BannersPerfil =
        new HashSet<string> { "baia", "ceu", "busao", "trilhos", "farol" };
    public static readonly IReadOnlySet<string> CoresBannerPerfil =
        new HashSet<string>
        { "dourado", "azul", "verde", "turquesa", "roxo", "coral" };

    // XP por conquista do catalogo do app.
    public static readonly IReadOnlyDictionary<string, int>
        CatalogoConquistas = new Dictionary<string, int>
    {
        ["primeiro-embarque"] = 10,
        ["linha-do-coracao"] = 20,
        ["radar-ligado"] = 40,
        ["primeira-parada"] = 30,
        ["de-busao"] = 60,
        ["na-faixa-exclusiva"] = 60,
        ["nos-trilhos"] = 60,
        ["no-trilho-do-centro"] = 60,
        ["debaixo-da-terra"] = 60,
        ["do-outro-lado-da-baia"] = 60,
        ["todos-os-caminhos"] = 250,
        ["vigilante"] = 80,
        ["ceu-de-nota-5"] = 100,
        ["numero-da-sorte"] = 50,
        ["dedo-no-ponto"] = 75,
        ["teimoso-do-ponto"] = 80,
        ["nao-perde-o-bonde"] = 60,
        ["por-do-sol-na-baia"] = 100,
        ["dia-de-todos-os-modais"] = 150,
        ["madrugada-no-ponto"] = 120,
        ["volta-completa"] = 80,
        ["olho-no-letreiro"] = 80,
        ["aniversario-de-ponto"] = 200,
        ["olho-vivo"] = 80,
        ["fiscal-de-linha"] = 120,
        ["arquivo-vivo"] = 250,
        ["cronista-do-ponto"] = 400,
        ["lenda-das-avaliações"] = 700,
        ["busologo"] = 100,
        ["fiel-da-faixa"] = 100,
        ["ferroviario-de-coracao"] = 100,
        ["carioca-do-trilho"] = 100,
        ["toupeira-oficial"] = 100,
        ["marinheiro-de-baia"] = 100,
        ["passa-pra-frente"] = 40,
        ["interruptor-cansado"] = 90,
        ["repetente-voluntario"] = 90,
        // Feriados ocultos anuais do catalogo do app (2026 a 2035).
        ["feriado-natal-2026"] = 150,
        ["feriado-ano-novo-2026"] = 150,
        ["feriado-carnaval-2026"] = 150,
        ["feriado-sao-joao-2026"] = 120,
        ["feriado-independencia-2026"] = 120,
        ["feriado-natal-2027"] = 150,
        ["feriado-ano-novo-2027"] = 150,
        ["feriado-carnaval-2027"] = 150,
        ["feriado-sao-joao-2027"] = 120,
        ["feriado-independencia-2027"] = 120,
        ["feriado-natal-2028"] = 150,
        ["feriado-ano-novo-2028"] = 150,
        ["feriado-carnaval-2028"] = 150,
        ["feriado-sao-joao-2028"] = 120,
        ["feriado-independencia-2028"] = 120,
        ["feriado-natal-2029"] = 150,
        ["feriado-ano-novo-2029"] = 150,
        ["feriado-carnaval-2029"] = 150,
        ["feriado-sao-joao-2029"] = 120,
        ["feriado-independencia-2029"] = 120,
        ["feriado-natal-2030"] = 150,
        ["feriado-ano-novo-2030"] = 150,
        ["feriado-carnaval-2030"] = 150,
        ["feriado-sao-joao-2030"] = 120,
        ["feriado-independencia-2030"] = 120,
        ["feriado-natal-2031"] = 150,
        ["feriado-ano-novo-2031"] = 150,
        ["feriado-carnaval-2031"] = 150,
        ["feriado-sao-joao-2031"] = 120,
        ["feriado-independencia-2031"] = 120,
        ["feriado-natal-2032"] = 150,
        ["feriado-ano-novo-2032"] = 150,
        ["feriado-carnaval-2032"] = 150,
        ["feriado-sao-joao-2032"] = 120,
        ["feriado-independencia-2032"] = 120,
        ["feriado-natal-2033"] = 150,
        ["feriado-ano-novo-2033"] = 150,
        ["feriado-carnaval-2033"] = 150,
        ["feriado-sao-joao-2033"] = 120,
        ["feriado-independencia-2033"] = 120,
        ["feriado-natal-2034"] = 150,
        ["feriado-ano-novo-2034"] = 150,
        ["feriado-carnaval-2034"] = 150,
        ["feriado-sao-joao-2034"] = 120,
        ["feriado-independencia-2034"] = 120,
        ["feriado-natal-2035"] = 150,
        ["feriado-ano-novo-2035"] = 150,
        ["feriado-carnaval-2035"] = 150,
        ["feriado-sao-joao-2035"] = 120,
        ["feriado-independencia-2035"] = 120,
    };

    // Escada de niveis do app: nivel, titulo e XP minimo.
    public static readonly IReadOnlyList<(int Nivel, string Titulo,
        int XpMinimo)> NiveisConquistas =
    [
        (1, "Turista", 0),
        (2, "Passageiro", 100),
        (3, "Conhecedor de linha", 250),
        (4, "Veterano do ponto", 500),
        (5, "Guia da cidade", 900),
        (6, "Mestre dos modais", 1400),
        (7, "Lenda do transporte", 2100),
        (8, "NoPonto honorário", 3000),
    ];

    public sealed record SincronizacaoValidada(
        IReadOnlyList<string> Conquistados,
        IReadOnlyList<string>? Destaque,
        string? Banner, string? CorBanner,
        IReadOnlyList<string> Ignoradas);

    // XP somado do catalogo; id fora do catalogo soma zero.
    public static int XpDasConquistas(IEnumerable<string> ids) =>
        ids.Distinct().Sum(id =>
            CatalogoConquistas.TryGetValue(id, out var xp) ? xp : 0);

    // Nivel calculado do XP, com o XP do proximo nivel (nulo no
    // maximo). Mesma escada que o app ja mostrava localmente.
    public static (int Nivel, string Titulo, int? XpProximoNivel)
        NivelDoXp(int xp)
    {
        var atual = NiveisConquistas[0];
        foreach (var nivel in NiveisConquistas)
            if (xp >= nivel.XpMinimo) atual = nivel;
        var proximo = NiveisConquistas
            .FirstOrDefault(n => n.XpMinimo > xp);
        return (atual.Nivel, atual.Titulo,
            proximo.Titulo is null ? null : proximo.XpMinimo);
    }

    // Raridade a partir das contas ativas: percentual de quem tem
    // a conquista, so com amostra minima. Abaixo dela, ainda
    // medindo e sem numero nenhum.
    public static RaridadeConquistaDto CalcularRaridade(
        int contasComConquista, int totalContasAtivas)
    {
        if (totalContasAtivas < AmostraMinimaRaridade)
            return new("ainda_medindo", null, null,
                AmostraMinimaRaridade);
        var percentual = Math.Round(
            100.0 * contasComConquista / totalContasAtivas, 1);
        var faixa = percentual switch
        {
            >= 50 => "comum",
            >= 25 => "incomum",
            >= 10 => "raro",
            >= 3 => "epico",
            _ => "lendario",
        };
        return new("medida", percentual, faixa, AmostraMinimaRaridade);
    }

    // Validacao pura da sincronizacao. Id desconhecido nao e erro:
    // vai para ignoradas e o resto sincroniza, para app mais novo
    // que o servidor nao perder o progresso que o servidor ja
    // conhece. Destaque acima de 3 e banner/cor fora do catalogo
    // sao erro, porque ai a escolha da pessoa nao cabe no
    // contrato.
    public static IReadOnlyList<string> ValidarSincronizacaoConquistas(
        SincronizarConquistasRequest pedido,
        out SincronizacaoValidada? validada)
    {
        validada = null;
        var erros = new List<string>();
        if ((pedido.Conquistados?.Count ?? 0) > 500 ||
            (pedido.Destaque?.Count ?? 0) > 500)
            erros.Add("Lista de conquistas grande demais.");

        var ignoradas = new List<string>();
        List<string> Conhecidos(IReadOnlyList<string>? ids)
        {
            var conhecidos = new List<string>();
            foreach (var bruto in ids ?? [])
            {
                var id = (bruto ?? "").Trim();
                if (id.Length == 0) continue;
                if (!CatalogoConquistas.ContainsKey(id))
                {
                    if (!ignoradas.Contains(id)) ignoradas.Add(id);
                }
                else if (!conhecidos.Contains(id))
                    conhecidos.Add(id);
            }
            return conhecidos;
        }

        var conquistados = Conhecidos(pedido.Conquistados);
        var destaque = pedido.Destaque is null
            ? null
            : Conhecidos(pedido.Destaque);
        if (destaque is { Count: > MaxDestaqueConquistas })
            erros.Add("Destaque aceita no maximo 3 conquistas.");

        var banner = NormalizarEscolha(pedido.Banner);
        if (banner is not null && !BannersPerfil.Contains(banner))
            erros.Add(
                "banner deve ser baia, ceu, busao, trilhos ou farol.");
        var corBanner = NormalizarEscolha(pedido.CorBanner);
        if (corBanner is not null &&
            !CoresBannerPerfil.Contains(corBanner))
            erros.Add("corBanner deve ser dourado, azul, verde, " +
                      "turquesa, roxo ou coral.");

        if (erros.Count == 0)
            validada = new(conquistados, destaque, banner, corBanner,
                ignoradas);
        return erros;
    }

    internal static string? NormalizarEscolha(string? valor)
    {
        var limpo = (valor ?? "").Trim().ToLowerInvariant();
        return limpo.Length == 0 ? null : limpo;
    }

    public async Task<ResultadoConta> MinhasConquistasAsync(
        string? token, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");
        return new(MinhasConquistas:
            await MontarMinhasConquistasAsync(conta, [], ct));
    }

    // Sincroniza o estado local com a conta, por uniao: conquista
    // nova entra, conquista guardada nunca sai. Destaque, banner
    // e cor nulos mantem o guardado; destaque enviado substitui,
    // filtrado para o que esta desbloqueado depois da uniao.
    // Devolve o estado completo ja unido, para o app adotar.
    public async Task<ResultadoConta> SincronizarConquistasAsync(
        string? token, SincronizarConquistasRequest pedido,
        CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");

        var erros = ValidarSincronizacaoConquistas(
            pedido, out var validada);
        if (erros.Count > 0) return new(Erros: erros);

        var espera = limite.Registrar(
            $"conquistas:{conta.Id}", 120, TimeSpan.FromHours(1));
        if (espera is { } segundos)
            return new(Erro: "limite_conta",
                RetryAfterSegundos: segundos);

        var agora = Clock.GetUtcNow();
        // Trava a linha da conta: dois aparelhos sincronizando ao
        // mesmo tempo nao duplicam conquista nem se sobrescrevem.
        await using var transacao =
            await db.Database.BeginTransactionAsync(ct);
        await TravarContaAsync(conta.Id, ct);

        var linhas = await db.ContasConquistas
            .Where(c => c.ContaId == conta.Id)
            .ToListAsync(ct);
        var porId = linhas.ToDictionary(c => c.ConquistaId);
        foreach (var id in validada!.Conquistados)
        {
            if (porId.ContainsKey(id)) continue;
            var nova = new ContaConquista
            {
                Id = Guid.NewGuid(),
                ContaId = conta.Id,
                ConquistaId = id,
                DesbloqueadaEm = agora,
            };
            db.ContasConquistas.Add(nova);
            linhas.Add(nova);
            porId[id] = nova;
        }

        if (validada.Destaque is { } destaquePedido)
        {
            foreach (var linha in linhas)
                linha.DestaqueOrdem = null;
            var ordem = 0;
            foreach (var id in destaquePedido)
                if (porId.TryGetValue(id, out var linha))
                    linha.DestaqueOrdem = ordem++;
        }
        if (validada.Banner is { } banner)
            conta.BannerPerfil = banner;
        if (validada.CorBanner is { } corBanner)
            conta.CorBannerPerfil = corBanner;

        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new(MinhasConquistas:
            await MontarMinhasConquistasAsync(
                conta, validada.Ignoradas, ct));
    }

    // Raridade do catalogo inteiro, so agregado. Conta ativa e a
    // que nao foi apagada, nao esta pendente nem banida; suspensa
    // continua conta. O total de contas nao sai na resposta.
    public async Task<ResultadoConta> RaridadesConquistasAsync(
        CancellationToken ct)
    {
        var (total, porConquista) = await ContagemRaridadeAsync(ct);
        var status = total < AmostraMinimaRaridade
            ? "ainda_medindo"
            : "medida";
        var itens = CatalogoConquistas.Keys
            .OrderBy(id => id, StringComparer.Ordinal)
            .Select(id =>
            {
                var raridade = CalcularRaridade(
                    porConquista.GetValueOrDefault(id), total);
                return new RaridadeItemDto(
                    id, raridade.Percentual, raridade.Faixa);
            })
            .ToList();
        return new(Raridades: new RaridadesConquistasDto(
            status, AmostraMinimaRaridade, itens));
    }

    private async Task<(int Total,
        IReadOnlyDictionary<string, int> PorConquista)>
        ContagemRaridadeAsync(CancellationToken ct)
    {
        var total = await db.ContasUsuarios.CountAsync(
            c => c.ApagadaEm == null &&
                 c.PendenteAprovacaoAte == null &&
                 c.BanidaEm == null, ct);
        if (total < AmostraMinimaRaridade)
            return (total, new Dictionary<string, int>());
        var linhas = await db.ContasConquistas
            .Join(db.ContasUsuarios,
                conquista => conquista.ContaId,
                conta => conta.Id,
                (conquista, conta) => new { conquista, conta })
            .Where(x => x.conta.ApagadaEm == null &&
                        x.conta.PendenteAprovacaoAte == null &&
                        x.conta.BanidaEm == null)
            .GroupBy(x => x.conquista.ConquistaId)
            .Select(g => new { Id = g.Key, Contas = g.Count() })
            .ToListAsync(ct);
        return (total, linhas.ToDictionary(
            l => l.Id, l => l.Contas));
    }

    private async Task<MinhasConquistasDto>
        MontarMinhasConquistasAsync(
            ContaUsuario conta, IReadOnlyList<string> ignoradas,
            CancellationToken ct)
    {
        var linhas = await LinhasConquistasAsync(conta.Id, ct);
        var (total, porConquista) = await ContagemRaridadeAsync(ct);
        var xp = XpDasConquistas(linhas.Select(l => l.ConquistaId));
        var (nivel, titulo, xpProximo) = NivelDoXp(xp);
        return new MinhasConquistasDto(
            linhas.Select(l => new ConquistaDesbloqueadaDto(
                l.ConquistaId,
                CatalogoConquistas.GetValueOrDefault(l.ConquistaId),
                l.DesbloqueadaEm,
                CalcularRaridade(
                    porConquista.GetValueOrDefault(l.ConquistaId),
                    total))).ToList(),
            DestaqueDe(linhas), xp, nivel, titulo, xpProximo,
            conta.BannerPerfil, conta.CorBannerPerfil, ignoradas);
    }

    // Bloco publico das conquistas, chamado so com o perfil
    // publico ja confirmado pela rota publica.
    internal async Task<ConquistasPublicasDto>
        ConquistasPublicasAsync(ContaUsuario conta, CancellationToken ct)
    {
        var linhas = await LinhasConquistasAsync(conta.Id, ct);
        var (total, porConquista) = await ContagemRaridadeAsync(ct);
        var xp = XpDasConquistas(linhas.Select(l => l.ConquistaId));
        var (nivel, titulo, xpProximo) = NivelDoXp(xp);
        return new ConquistasPublicasDto(
            linhas.Select(l => new ConquistaPublicaDto(
                l.ConquistaId,
                CatalogoConquistas.GetValueOrDefault(l.ConquistaId),
                CalcularRaridade(
                    porConquista.GetValueOrDefault(l.ConquistaId),
                    total))).ToList(),
            DestaqueDe(linhas), xp, nivel, titulo, xpProximo,
            conta.BannerPerfil, conta.CorBannerPerfil);
    }

    private async Task<List<ContaConquista>> LinhasConquistasAsync(
        Guid contaId, CancellationToken ct) =>
        await db.ContasConquistas
            .Where(c => c.ContaId == contaId)
            .OrderBy(c => c.DesbloqueadaEm)
            .ThenBy(c => c.ConquistaId)
            .ToListAsync(ct);

    private static IReadOnlyList<string> DestaqueDe(
        IEnumerable<ContaConquista> linhas) =>
        linhas.Where(l => l.DestaqueOrdem is not null)
            .OrderBy(l => l.DestaqueOrdem)
            .Select(l => l.ConquistaId)
            .Take(MaxDestaqueConquistas)
            .ToList();
}
