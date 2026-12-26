using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.Conta;

public sealed record ResultadoDenuncia(
    DenunciaCriadaDto? Denuncia = null,
    bool Criada = false,
    DenunciaDetalheAdminDto? Detalhe = null,
    IReadOnlyList<string>? Erros = null,
    string? Erro = null,
    int? RetryAfterSegundos = null);

// Denuncias de comentario e de perfil, com a fila de moderacao da
// administracao. Quem denuncia esta logado, mas o denunciante nao
// aparece em nenhum DTO, nem no da administracao: a linha guarda a
// conta so para idempotencia da duplicada e limite de abuso.
// Denuncia pendente repetida do mesmo alvo devolve a mesma linha.
// A decisao aplica uma acao (recusar, ocultar, obrigar troca de
// nome, bloquear avaliacoes, suspender ou banir) e a linha decidida
// vira historico e reincidencia da conta denunciada.
public sealed class DenunciasConta(
    TransporteDbContext db,
    ContaService contas,
    LimiteConta limite,
    TimeProvider? clock = null)
{
    // Teto de denuncias novas por conta no dia. Duplicada pendente
    // nao consome, porque devolve a linha que ja existe.
    internal const int MaximoDenunciasContaDia = 10;
    internal const int DuracaoSuspensaoPadraoDias = 7;
    internal const int DuracaoSuspensaoMaximaDias = 90;

    private TimeProvider Clock => clock ?? TimeProvider.System;

    public static readonly IReadOnlyList<string> MotivosComentario =
    [
        "spam", "ofensivo", "assedio", "discurso_odio",
        "dados_pessoais", "informacao_falsa", "outro",
    ];

    public static readonly IReadOnlyList<string> MotivosPerfil =
    [
        "nome_inadequado", "instagram_inadequado", "avatar_inadequado",
        "impersonacao", "assedio", "spam", "outro",
    ];

    public static readonly IReadOnlySet<string> AcoesDecisao =
        new HashSet<string>
        {
            "recusar", "ocultar", "obrigar_troca_nome",
            "bloquear_avaliacoes", "suspender", "banir",
        };

    public sealed record DenunciaValidada(
        string TipoAlvo, Guid? AvaliacaoId, string? NomeExibicao,
        string Motivo, string? Detalhe);

    public static IReadOnlyList<string> Validar(
        CriarDenunciaRequest pedido, out DenunciaValidada? validada)
    {
        validada = null;
        var erros = new List<string>();
        var tipo = (pedido.TipoAlvo ?? "").Trim().ToLowerInvariant();
        if (tipo is not ("comentario" or "perfil"))
            erros.Add("tipoAlvo deve ser comentario ou perfil.");
        else if (tipo == "comentario" &&
                 (pedido.AvaliacaoId is null ||
                  pedido.AvaliacaoId == Guid.Empty))
            erros.Add("avaliacaoId e obrigatorio para denunciar comentario.");
        else if (tipo == "perfil" &&
                 string.IsNullOrWhiteSpace(pedido.NomeExibicao))
            erros.Add("nomeExibicao e obrigatorio para denunciar perfil.");

        var motivo = (pedido.Motivo ?? "").Trim().ToLowerInvariant();
        var motivos = tipo == "perfil" ? MotivosPerfil : MotivosComentario;
        if (!motivos.Contains(motivo))
            erros.Add(
                "motivo invalido para esse tipo de denuncia: " +
                string.Join(", ", motivos) + ".");

        var detalhe = AvaliacoesConta.LimparComentario(pedido.Detalhe);
        if (detalhe is { Length: > 280 })
            erros.Add("Detalhe deve ter no maximo 280 caracteres.");

        if (erros.Count == 0)
            validada = new DenunciaValidada(
                tipo,
                tipo == "comentario" ? pedido.AvaliacaoId : null,
                tipo == "perfil" ? pedido.NomeExibicao!.Trim() : null,
                motivo, detalhe);
        return erros;
    }

    public static IReadOnlyList<string> ValidarDecisao(
        DecidirDenunciaRequest pedido, out string acao,
        out string? observacao, out int duracaoDias)
    {
        var erros = new List<string>();
        acao = (pedido.Acao ?? "").Trim().ToLowerInvariant();
        if (!AcoesDecisao.Contains(acao))
            erros.Add(
                "acao deve ser recusar, ocultar, obrigar_troca_nome, " +
                "bloquear_avaliacoes, suspender ou banir.");
        observacao = AvaliacoesConta.LimparComentario(pedido.Observacao);
        if (observacao is { Length: > 500 })
            erros.Add("Observacao deve ter no maximo 500 caracteres.");
        duracaoDias = pedido.DuracaoDias ?? DuracaoSuspensaoPadraoDias;
        if (acao == "suspender" &&
            duracaoDias is < 1 or > DuracaoSuspensaoMaximaDias)
            erros.Add(
                $"duracaoDias deve ser de 1 a {DuracaoSuspensaoMaximaDias}.");
        return erros;
    }

    public async Task<ResultadoDenuncia> CriarAsync(
        string? token, CriarDenunciaRequest pedido, CancellationToken ct)
    {
        var denunciante = await contas.ResolverContaAsync(token, ct);
        if (denunciante is null) return new(Erro: "sessao_invalida");
        var erros = Validar(pedido, out var validada);
        if (erros.Count > 0) return new(Erros: erros);

        var agora = Clock.GetUtcNow();
        ContaUsuario? alvo;
        ContaAvaliacao? avaliacao = null;
        if (validada!.TipoAlvo == "comentario")
        {
            avaliacao = await db.ContasAvaliacoes.FirstOrDefaultAsync(
                a => a.Id == validada.AvaliacaoId &&
                     a.ApagadoEm == null && a.OcultaEm == null, ct);
            alvo = avaliacao is null
                ? null
                : await ContaAtivaAsync(avaliacao.ContaId, agora, ct);
        }
        else
        {
            var normalizado =
                ContaService.NormalizarNomeExibicao(validada.NomeExibicao);
            alvo = await db.ContasUsuarios.FirstOrDefaultAsync(
                c => c.NomeExibicaoNormalizado == normalizado &&
                     c.ApagadaEm == null &&
                     c.PendenteAprovacaoAte == null &&
                     c.BanidaEm == null &&
                     (c.SuspensaAte == null || c.SuspensaAte <= agora), ct);
        }
        // Alvo inexistente, oculto, apagado, pendente, suspenso ou
        // banido responde o mesmo nao encontrado, sem confirmar
        // estado de conta nenhuma.
        if (alvo is null) return new(Erro: "alvo_nao_encontrado");
        // Denunciar o proprio perfil ou a propria avaliacao recusa
        // com erro proprio, para o app explicar em vez de mostrar
        // um nao encontrado generico.
        if (EhDenunciaPropria(denunciante.Id, alvo.Id))
            return new(Erro: "denuncia_propria");

        // Duplicada pendente e idempotente: devolve a mesma linha e
        // nao consome o limite de abuso.
        var existente = await PendenteDoDenuncianteAsync(
            denunciante.Id, validada, alvo.Id, ct);
        if (existente is not null)
            return new(Denuncia: CriadaDto(existente), Criada: false);

        var espera = limite.Registrar(
            $"denunciar:{denunciante.Id}",
            MaximoDenunciasContaDia, TimeSpan.FromDays(1));
        if (espera is { } segundos)
            return new(Erro: "limite_denuncias",
                RetryAfterSegundos: segundos);

        var denuncia = new ContaDenuncia
        {
            Id = Guid.NewGuid(),
            DenuncianteContaId = denunciante.Id,
            ContaAlvoId = alvo.Id,
            AvaliacaoId = avaliacao?.Id,
            TipoAlvo = validada.TipoAlvo,
            Motivo = validada.Motivo,
            Detalhe = validada.Detalhe,
            NomeExibicaoAlvo = alvo.NomeExibicao,
            ComentarioAlvo = avaliacao?.Comentario,
            Status = "pendente",
            CriadoEm = agora,
        };
        db.ContasDenuncias.Add(denuncia);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Corrida com outra denuncia igual: o indice unico de
            // pendente segurou a duplicada, devolve a que nasceu.
            db.Entry(denuncia).State = EntityState.Detached;
            var corrida = await PendenteDoDenuncianteAsync(
                denunciante.Id, validada, alvo.Id, ct);
            if (corrida is null) throw;
            return new(Denuncia: CriadaDto(corrida), Criada: false);
        }
        return new(Denuncia: CriadaDto(denuncia), Criada: true);
    }

    internal static bool EhDenunciaPropria(
        Guid denuncianteId, Guid contaAlvoId) =>
        denuncianteId == contaAlvoId;

    private async Task<ContaDenuncia?> PendenteDoDenuncianteAsync(
        Guid denuncianteId, DenunciaValidada validada, Guid alvoId,
        CancellationToken ct) =>
        validada.TipoAlvo == "comentario"
            ? await db.ContasDenuncias.FirstOrDefaultAsync(
                d => d.DenuncianteContaId == denuncianteId &&
                     d.AvaliacaoId == validada.AvaliacaoId &&
                     d.Status == "pendente", ct)
            : await db.ContasDenuncias.FirstOrDefaultAsync(
                d => d.DenuncianteContaId == denuncianteId &&
                     d.ContaAlvoId == alvoId &&
                     d.TipoAlvo == "perfil" &&
                     d.Status == "pendente", ct);

    private async Task<ContaUsuario?> ContaAtivaAsync(
        Guid contaId, DateTimeOffset agora, CancellationToken ct) =>
        await db.ContasUsuarios.FirstOrDefaultAsync(
            c => c.Id == contaId && c.ApagadaEm == null &&
                 c.PendenteAprovacaoAte == null &&
                 c.BanidaEm == null &&
                 (c.SuspensaAte == null || c.SuspensaAte <= agora), ct);

    // Fila da administracao, da mais nova para a mais antiga, com
    // filtro por status e tipo e busca pelo nome de exibicao do
    // alvo. Sem denunciante em nenhum campo.
    public async Task<(IReadOnlyList<DenunciaAdminDto> Itens, int Total)>
        ListarAdminAsync(
            int pagina, int tamanho, string? status, string? tipoAlvo,
            string? busca, CancellationToken ct)
    {
        pagina = Math.Max(1, pagina);
        tamanho = Math.Clamp(tamanho, 1, 100);
        var consulta = db.ContasDenuncias.AsQueryable();
        var statusLimpo = (status ?? "").Trim().ToLowerInvariant();
        if (statusLimpo.Length > 0)
            consulta = consulta.Where(d => d.Status == statusLimpo);
        var tipo = (tipoAlvo ?? "").Trim().ToLowerInvariant();
        if (tipo.Length > 0)
            consulta = consulta.Where(d => d.TipoAlvo == tipo);
        var termo = ContaService.NormalizarNomeExibicao(busca);
        if (termo.Length > 0)
        {
            var alvos = db.ContasUsuarios
                .Where(c => c.NomeExibicaoNormalizado != null &&
                            c.NomeExibicaoNormalizado.Contains(termo))
                .Select(c => c.Id);
            consulta = consulta.Where(d => alvos.Contains(d.ContaAlvoId));
        }

        var total = await consulta.CountAsync(ct);
        var denuncias = await consulta
            .OrderByDescending(d => d.CriadoEm)
            .ThenByDescending(d => d.Id)
            .Skip((pagina - 1) * tamanho)
            .Take(tamanho)
            .ToListAsync(ct);
        var contextos = await ContextosAsync(denuncias, ct);
        var reincidencias = await ContagensAsync(
            denuncias.Select(d => d.ContaAlvoId), ct);
        var itens = denuncias.Select(d =>
        {
            var (alvo, avaliacao) = contextos[d.Id];
            var contagem = reincidencias.GetValueOrDefault(d.ContaAlvoId);
            return new DenunciaAdminDto(
                d.Id, d.TipoAlvo, d.Motivo, d.Status, d.AcaoDecisao,
                d.CriadoEm, d.DecididoEm,
                AlvoDto(d, alvo, avaliacao),
                contagem.Recebidas, contagem.ComAcao);
        }).ToList();
        return (itens, total);
    }

    public async Task<DenunciaDetalheAdminDto?> DetalheAdminAsync(
        Guid id, CancellationToken ct)
    {
        var denuncia = await db.ContasDenuncias
            .FirstOrDefaultAsync(d => d.Id == id, ct);
        return denuncia is null
            ? null
            : await DetalheDtoAsync(denuncia, ct);
    }

    // Decide uma denuncia pendente aplicando a acao na mesma
    // transacao. Suspender e banir revogam todas as sessoes da
    // conta na hora. Denuncia ja decidida nao decide de novo: o
    // historico fica como esta e outra denuncia pode nascer.
    public async Task<ResultadoDenuncia> DecidirAdminAsync(
        Guid id, DecidirDenunciaRequest pedido, CancellationToken ct)
    {
        var erros = ValidarDecisao(
            pedido, out var acao, out var observacao, out var duracaoDias);
        if (erros.Count > 0) return new(Erros: erros);

        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"SELECT pg_advisory_xact_lock(hashtextextended({$"denuncia:{id}"}, 0))",
            ct);
        var denuncia = await db.ContasDenuncias
            .FirstOrDefaultAsync(d => d.Id == id, ct);
        if (denuncia is null)
            return new(Erro: "denuncia_nao_encontrada");
        if (denuncia.Status != "pendente")
            return new(Erro: "denuncia_ja_decidida");
        var alvo = await db.ContasUsuarios
            .FirstOrDefaultAsync(c => c.Id == denuncia.ContaAlvoId, ct);
        if (alvo is null)
            return new(Erro: "denuncia_nao_encontrada");

        var agora = Clock.GetUtcNow();
        switch (acao)
        {
            case "recusar":
                denuncia.Status = "recusada";
                break;
            case "ocultar":
                if (denuncia.TipoAlvo == "comentario" &&
                    denuncia.AvaliacaoId is { } avaliacaoId)
                {
                    var avaliacao = await db.ContasAvaliacoes
                        .FirstOrDefaultAsync(a => a.Id == avaliacaoId, ct);
                    if (avaliacao is not null)
                        avaliacao.OcultaEm ??= agora;
                }
                else
                {
                    // Ocultar perfil tira o perfil do ar: volta a
                    // privado e a rota publica passa a responder 404.
                    alvo.PerfilPublico = false;
                }
                denuncia.Status = "resolvida";
                break;
            case "obrigar_troca_nome":
                alvo.TrocaNomeObrigatoriaEm ??= agora;
                denuncia.Status = "resolvida";
                break;
            case "bloquear_avaliacoes":
                alvo.AvaliacoesBloqueadasEm ??= agora;
                denuncia.Status = "resolvida";
                break;
            case "suspender":
                var ate = agora.AddDays(duracaoDias);
                if (alvo.SuspensaAte is null || alvo.SuspensaAte < ate)
                    alvo.SuspensaAte = ate;
                await RevogarSessoesAsync(alvo.Id, agora, ct);
                denuncia.Status = "resolvida";
                break;
            case "banir":
                alvo.BanidaEm ??= agora;
                await RevogarSessoesAsync(alvo.Id, agora, ct);
                denuncia.Status = "resolvida";
                break;
        }
        denuncia.AcaoDecisao = acao;
        denuncia.ObservacaoDecisao = observacao;
        denuncia.DecididoEm = agora;
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return new(Detalhe: await DetalheDtoAsync(denuncia, ct));
    }

    private async Task RevogarSessoesAsync(
        Guid contaId, DateTimeOffset agora, CancellationToken ct) =>
        await db.ContasSessoes
            .Where(s => s.ContaId == contaId && s.RevogadoEm == null)
            .ExecuteUpdateAsync(
                s => s.SetProperty(x => x.RevogadoEm, agora), ct);

    private async Task<DenunciaDetalheAdminDto> DetalheDtoAsync(
        ContaDenuncia denuncia, CancellationToken ct)
    {
        var contextos = await ContextosAsync([denuncia], ct);
        var (alvo, avaliacao) = contextos[denuncia.Id];
        var contagens = await ContagensAsync([denuncia.ContaAlvoId], ct);
        var contagem = contagens.GetValueOrDefault(denuncia.ContaAlvoId);
        var agora = Clock.GetUtcNow();
        var historico = await db.ContasDenuncias
            .Where(d => d.ContaAlvoId == denuncia.ContaAlvoId &&
                        d.Id != denuncia.Id &&
                        d.Status != "pendente" &&
                        d.AcaoDecisao != null && d.DecididoEm != null)
            .OrderByDescending(d => d.DecididoEm)
            .ThenByDescending(d => d.Id)
            .Take(50)
            .Select(d => new HistoricoDecisaoDenunciaDto(
                d.Id, d.TipoAlvo, d.Motivo, d.AcaoDecisao!,
                d.ObservacaoDecisao, d.DecididoEm!.Value))
            .ToListAsync(ct);
        return new DenunciaDetalheAdminDto(
            denuncia.Id, denuncia.TipoAlvo, denuncia.Motivo,
            denuncia.Detalhe, denuncia.Status, denuncia.AcaoDecisao,
            denuncia.ObservacaoDecisao, denuncia.CriadoEm,
            denuncia.DecididoEm, AlvoDto(denuncia, alvo, avaliacao),
            new ReincidenciaDenunciaDto(
                contagem.Recebidas, contagem.ComAcao, contagem.Recusadas,
                contagem.Suspensoes, alvo?.BanidaEm is not null,
                alvo?.AvaliacoesBloqueadasEm is not null,
                alvo?.TrocaNomeObrigatoriaEm is not null,
                alvo?.SuspensaAte is { } suspensaAte && suspensaAte > agora
                    ? suspensaAte
                    : null),
            historico);
    }

    // Conta alvo e avaliacao de cada denuncia da pagina, em duas
    // consultas, sem N+1 na lista da administracao.
    private async Task<Dictionary<Guid, (ContaUsuario?, ContaAvaliacao?)>>
        ContextosAsync(
            IReadOnlyList<ContaDenuncia> denuncias, CancellationToken ct)
    {
        var contaIds = denuncias.Select(d => d.ContaAlvoId).Distinct().ToList();
        var contasAlvo = await db.ContasUsuarios
            .Where(c => contaIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, ct);
        var avaliacaoIds = denuncias
            .Where(d => d.AvaliacaoId is not null)
            .Select(d => d.AvaliacaoId!.Value).Distinct().ToList();
        var avaliacoes = await db.ContasAvaliacoes
            .Where(a => avaliacaoIds.Contains(a.Id))
            .ToDictionaryAsync(a => a.Id, ct);
        return denuncias.ToDictionary(
            d => d.Id,
            d => (contasAlvo.GetValueOrDefault(d.ContaAlvoId),
                d.AvaliacaoId is { } avaliacaoId
                    ? avaliacoes.GetValueOrDefault(avaliacaoId)
                    : null));
    }

    private readonly record struct Contagem(
        int Recebidas, int ComAcao, int Recusadas, int Suspensoes);

    private async Task<Dictionary<Guid, Contagem>> ContagensAsync(
        IEnumerable<Guid> contaIds, CancellationToken ct)
    {
        var ids = contaIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        var linhas = await db.ContasDenuncias
            .Where(d => ids.Contains(d.ContaAlvoId))
            .GroupBy(d => d.ContaAlvoId)
            .Select(g => new
            {
                ContaId = g.Key,
                Recebidas = g.Count(),
                ComAcao = g.Count(d => d.Status == "resolvida"),
                Recusadas = g.Count(d => d.Status == "recusada"),
                Suspensoes = g.Count(d => d.AcaoDecisao == "suspender"),
            })
            .ToListAsync(ct);
        return linhas.ToDictionary(
            l => l.ContaId,
            l => new Contagem(
                l.Recebidas, l.ComAcao, l.Recusadas, l.Suspensoes));
    }

    // Comentario mostrado e o retrato da denuncia; o estado atual
    // (oculto ou nao) vem da avaliacao viva, quando ela ainda existe.
    private static AlvoDenunciaAdminDto AlvoDto(
        ContaDenuncia denuncia, ContaUsuario? alvo,
        ContaAvaliacao? avaliacao) => new(
        alvo?.NomeExibicao ?? denuncia.NomeExibicaoAlvo,
        AvaliacoesConta.IdCurto(denuncia.ContaAlvoId),
        denuncia.AvaliacaoId,
        avaliacao?.TipoAlvo, avaliacao?.AlvoId, avaliacao?.Modal,
        avaliacao?.Nota,
        denuncia.ComentarioAlvo ?? avaliacao?.Comentario,
        avaliacao?.OcultaEm is not null,
        alvo?.PerfilPublico ?? false, alvo?.NomePerfil, alvo?.Instagram,
        alvo?.AvatarTipo ?? ContaService.AvatarTipoIniciais,
        alvo is null
            ? ContaService.AvatarCorPadrao
            : ContaService.AvatarCorEfetiva(alvo),
        alvo?.AvatarOpcao);

    private static DenunciaCriadaDto CriadaDto(ContaDenuncia denuncia) =>
        new(denuncia.Id, denuncia.TipoAlvo, denuncia.Motivo,
            denuncia.Status, denuncia.CriadoEm);
}
