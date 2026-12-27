using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Conta;

// Perfil publico opcional, parte do ContaService. Conta nasce
// privada; ligar o perfil publico exige nomePerfil e expoe so
// nomeExibicao, nomePerfil, instagram e avatar na rota publica.
// Favoritos so aparecem com MostrarFavoritosPublico ligado junto,
// escolha separada que nasce desligada.
// Privado, pendente, suspenso, banido, apagado e inexistente
// respondem o mesmo 404 generico, sem confirmar que a conta existe
// nem vazar login ou id.
public sealed partial class ContaService
{
    public const string AvatarTipoIniciais = "iniciais";
    public const string AvatarTipoOpcao = "opcao";
    // Cor efetiva de quem nunca escolheu cor de avatar.
    public const string AvatarCorPadrao = "#f2b705";

    public static readonly IReadOnlySet<string> AvatarOpcoes =
        new HashSet<string> { "onibus", "vlt", "trem", "barca", "ponto" };

    [GeneratedRegex(@"^[\p{L}0-9](?:[\p{L}0-9 ._-]*[\p{L}0-9])?$")]
    private static partial Regex NomePerfilValido();

    [GeneratedRegex(@"^[a-z0-9](?:[a-z0-9._]*[a-z0-9])?$")]
    private static partial Regex InstagramValido();

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}$")]
    private static partial Regex AvatarCorValida();

    public sealed record PerfilValidado(
        bool Publico, string? NomePerfil, string? Instagram,
        string AvatarTipo, string? AvatarCor, string? AvatarOpcao,
        bool? MostrarFavoritosPublico,
        string? Banner, string? CorBanner);

    // Nome de perfil e texto de exibicao, nao e unico: letras com
    // acento, numeros, espaco, ponto, hifen e sublinhado, de 2 a 40
    // caracteres, sem HTML nem link. Igual ao proprio login ou a
    // nome reservado nao pode, para nao mostrar o login nem se
    // passar pela equipe.
    public static IReadOnlyList<string> ValidarPerfilPublico(
        SalvarPerfilPublicoRequest pedido, string? nickNormalizado,
        out PerfilValidado? validado)
    {
        validado = null;
        var erros = new List<string>();

        var nomePerfil = LimparNomePerfil(pedido.NomePerfil);
        if (pedido.Publico && nomePerfil is null)
            erros.Add("Nome de perfil e obrigatorio com o perfil publico.");
        else if (nomePerfil is not null)
        {
            if (nomePerfil.Length is < 2 or > 40 ||
                !NomePerfilValido().IsMatch(nomePerfil) ||
                nomePerfil.Contains("..") || nomePerfil.Contains("__"))
                erros.Add(
                    "Nome de perfil deve ter de 2 a 40 caracteres, so " +
                    "letras, numeros, espaco, ponto, hifen e sublinhado.");
            else if (Reservado(NormalizarNomeExibicao(nomePerfil)
                         .Replace(" ", "").Replace(".", "")
                         .Replace("-", "")) ||
                     NormalizarNomeExibicao(nomePerfil) == nickNormalizado)
                erros.Add("Esse nome de perfil e reservado. Escolha outro.");
        }

        var instagram = NormalizarInstagram(pedido.Instagram);
        if (!string.IsNullOrWhiteSpace(pedido.Instagram) &&
            (instagram is null || instagram.Length > 30 ||
             !InstagramValido().IsMatch(instagram) ||
             instagram.Contains("..")))
            erros.Add(
                "Instagram invalido: use so letras, numeros, ponto e " +
                "sublinhado, ate 30 caracteres.");

        var avatarTipo = (pedido.AvatarTipo ?? "")
            .Trim().ToLowerInvariant();
        if (avatarTipo.Length == 0) avatarTipo = AvatarTipoIniciais;
        if (avatarTipo is not (AvatarTipoIniciais or AvatarTipoOpcao))
            erros.Add("avatarTipo deve ser iniciais ou opcao.");

        var avatarOpcao = (pedido.AvatarOpcao ?? "")
            .Trim().ToLowerInvariant();
        if (avatarTipo == AvatarTipoOpcao)
        {
            if (!AvatarOpcoes.Contains(avatarOpcao))
                erros.Add(
                    "avatarOpcao deve ser onibus, vlt, trem, barca ou ponto.");
        }
        else
        {
            // Iniciais nao carrega opcao: limpa em vez de guardar
            // uma escolha que nao aparece.
            avatarOpcao = "";
        }

        var avatarCor = (pedido.AvatarCor ?? "").Trim().ToLowerInvariant();
        if (avatarCor.Length > 0 && !AvatarCorValida().IsMatch(avatarCor))
            erros.Add("avatarCor deve ser hexadecimal no formato #RRGGBB.");

        // Banner e cor: nulo mantem o guardado; enviado precisa
        // ser id do catalogo fechado, igual na sincronizacao de
        // conquistas.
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
            validado = new PerfilValidado(
                pedido.Publico, nomePerfil, instagram, avatarTipo,
                avatarCor.Length == 0 ? null : avatarCor,
                avatarOpcao.Length == 0 ? null : avatarOpcao,
                pedido.MostrarFavoritosPublico, banner, corBanner);
        return erros;
    }

    internal static string? LimparNomePerfil(string? nome)
    {
        if (string.IsNullOrWhiteSpace(nome)) return null;
        var limpo = Regex.Replace(
            nome.Normalize(System.Text.NormalizationForm.FormC),
            @"\s+", " ").Trim();
        return limpo.Length == 0 ? null : limpo;
    }

    // Instagram guardado sem @ e em minusculas, do jeito que a
    // pessoa digitar com ou sem arroba.
    internal static string? NormalizarInstagram(string? instagram)
    {
        if (string.IsNullOrWhiteSpace(instagram)) return null;
        var limpo = instagram.Trim().TrimStart('@').ToLowerInvariant();
        return limpo.Length == 0 ? null : limpo;
    }

    internal static string AvatarCorEfetiva(ContaUsuario conta) =>
        conta.AvatarCor ?? AvatarCorPadrao;

    public async Task<ResultadoConta> MeuPerfilPublicoAsync(
        string? token, CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        return conta is null
            ? new(Erro: "sessao_invalida")
            : new(MeuPerfil: MeuPerfilDto(conta));
    }

    // PUT substitui o perfil inteiro: campo nulo limpa o guardado.
    // Limite por conta para a troca nao virar abuso de escrita.
    public async Task<ResultadoConta> SalvarPerfilPublicoAsync(
        string? token, SalvarPerfilPublicoRequest pedido,
        CancellationToken ct)
    {
        var (conta, _) = await ResolverSessaoAsync(token, ct);
        if (conta is null) return new(Erro: "sessao_invalida");

        var erros = ValidarPerfilPublico(
            pedido, conta.NickNormalizado, out var validado);
        if (erros.Count > 0) return new(Erros: erros);

        var espera = limite.Registrar(
            $"perfil-publico:{conta.Id}", 30, TimeSpan.FromHours(1));
        if (espera is { } segundos)
            return new(Erro: "limite_conta", RetryAfterSegundos: segundos);

        conta.PerfilPublico = validado!.Publico;
        conta.NomePerfil = validado.NomePerfil;
        conta.Instagram = validado.Instagram;
        conta.AvatarTipo = validado.AvatarTipo;
        conta.AvatarCor = validado.AvatarCor;
        conta.AvatarOpcao = validado.AvatarOpcao;
        // Nulo mantem a escolha guardada: app antigo que nao manda
        // o campo nao desliga os favoritos publicos sem querer.
        if (validado.MostrarFavoritosPublico is { } mostrarFavoritos)
            conta.MostrarFavoritosPublico = mostrarFavoritos;
        if (validado.Banner is { } banner)
            conta.BannerPerfil = banner;
        if (validado.CorBanner is { } corBanner)
            conta.CorBannerPerfil = corBanner;
        await db.SaveChangesAsync(ct);
        return new(MeuPerfil: MeuPerfilDto(conta));
    }

    // Rota publica pelo nome de exibicao, sem diferenciar caixa nem
    // acento. So perfil publico de conta ativa aparece; todo o
    // resto e o mesmo nao encontrado.
    public async Task<ResultadoConta> PerfilPublicoAsync(
        string? nomeExibicao, CancellationToken ct)
    {
        var normalizado = NormalizarNomeExibicao(nomeExibicao);
        if (normalizado.Length == 0)
            return new(Erro: "perfil_nao_encontrado");
        var agora = Clock.GetUtcNow();
        var conta = await db.ContasUsuarios.FirstOrDefaultAsync(
            c => c.NomeExibicaoNormalizado == normalizado &&
                 c.PerfilPublico && c.NomePerfil != null &&
                 c.ApagadaEm == null &&
                 c.PendenteAprovacaoAte == null &&
                 c.BanidaEm == null &&
                 (c.SuspensaAte == null || c.SuspensaAte <= agora), ct);
        if (conta is null)
            return new(Erro: "perfil_nao_encontrado");
        var avaliacoes = await db.ContasAvaliacoes.CountAsync(
            a => a.ContaId == conta.Id && a.ApagadoEm == null &&
                 a.OcultaEm == null, ct);
        // Favoritos reais so com as duas escolhas ligadas: perfil
        // publico (a consulta acima ja garante) e o campo proprio.
        // Desligado, a lista vem vazia e nem consulta os favoritos.
        IReadOnlyList<FavoritoPublicoDto> favoritos =
            PodeMostrarFavoritos(conta)
                ? await db.ContasFavoritos
                    .Where(f => f.ContaId == conta.Id &&
                                f.ApagadoEm == null)
                    .OrderBy(f => f.Ordem)
                    .ThenBy(f => f.CriadoEm)
                    .Select(f => new FavoritoPublicoDto(
                        f.TipoAlvo, f.Codigo, f.Modal, f.Nome))
                    .ToListAsync(ct)
                : [];
        // Conquistas, XP, nivel, banner e destaque reais da conta:
        // a consulta acima ja garante perfil publico de conta
        // ativa, entao nada disso vaza de perfil privado.
        var conquistas = await ConquistasPublicasAsync(conta, ct);
        return new(PerfilPublico: new PerfilPublicoDto(
            conta.NomeExibicao!, conta.NomePerfil!, conta.Instagram,
            conta.AvatarTipo, AvatarCorEfetiva(conta), conta.AvatarOpcao,
            AvaliacoesConta.MesAno(conta.CriadoEm), avaliacoes,
            favoritos, conquistas));
    }

    // Favorito publico exige as duas escolhas: perfil publico
    // ligado e MostrarFavoritosPublico ligado. Um sem o outro nao
    // mostra nada para outras pessoas.
    internal static bool PodeMostrarFavoritos(ContaUsuario conta) =>
        conta.PerfilPublico && conta.MostrarFavoritosPublico;

    private static MeuPerfilPublicoDto MeuPerfilDto(ContaUsuario conta) =>
        new(conta.PerfilPublico, conta.NomeExibicao, conta.NomePerfil,
            conta.Instagram, conta.AvatarTipo, AvatarCorEfetiva(conta),
            conta.AvatarOpcao, conta.TrocaNomeObrigatoriaEm is not null,
            conta.MostrarFavoritosPublico,
            conta.BannerPerfil, conta.CorBannerPerfil);
}
