using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Denuncias de comentario e perfil, perfil publico com avatar e
// moderacao. Fluxo completo com banco fica para integracao com
// PostgreSQL descartavel, como o resto da conta; aqui ficam
// validacao, contrato dos DTOs e modelo.
public sealed class DenunciasPerfilTests
{
    private static TransporteDbContext BancoSemAbrir() =>
        new(new DbContextOptionsBuilder<TransporteDbContext>()
            .UseNpgsql("Host=localhost;Database=not-opened",
                x => x.UseNetTopologySuite())
            .Options);

    // Perfil publico exige nomePerfil; privado nao. Instagram sai
    // sem @ e em minusculas, avatar opcao so aceita a lista fechada
    // e iniciais nao carrega opcao.
    [Fact]
    public void PerfilPublicoExigeNomePerfilEValidaAvatarEInstagram()
    {
        Assert.NotEmpty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                true, null, null, "iniciais", null, null),
            "meu_login", out _));
        Assert.Empty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                false, null, null, null, null, null),
            "meu_login", out var privado));
        Assert.Equal("iniciais", privado!.AvatarTipo);
        Assert.Null(privado.AvatarOpcao);

        Assert.Empty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                true, "Guilherme S.", "@Gui.838", "opcao",
                "#F2B705", "onibus"),
            "meu_login", out var publico));
        Assert.Equal("Guilherme S.", publico!.NomePerfil);
        Assert.Equal("gui.838", publico.Instagram);
        Assert.Equal("#f2b705", publico.AvatarCor);
        Assert.Equal("onibus", publico.AvatarOpcao);

        foreach (var opcao in new[]
                 { "onibus", "vlt", "trem", "barca", "ponto" })
            Assert.Empty(ContaService.ValidarPerfilPublico(
                new SalvarPerfilPublicoRequest(
                    true, "Nome", null, "opcao", null, opcao),
                "meu_login", out _));

        foreach (var pedido in new[]
        {
            new SalvarPerfilPublicoRequest(
                true, "Nome", null, "foto", null, null),
            new SalvarPerfilPublicoRequest(
                true, "Nome", null, "opcao", null, "aviao"),
            new SalvarPerfilPublicoRequest(
                true, "Nome", null, "opcao", null, null),
            new SalvarPerfilPublicoRequest(
                true, "Nome", null, "iniciais", "amarelo", null),
            new SalvarPerfilPublicoRequest(
                true, "Nome", "insta gram!", "iniciais", null, null),
            new SalvarPerfilPublicoRequest(
                true, "Nome", "@.gui", "iniciais", null, null),
            new SalvarPerfilPublicoRequest(
                true, "<b>Nome</b>", null, "iniciais", null, null),
            // Nome de perfil nao mostra o login nem finge equipe.
            new SalvarPerfilPublicoRequest(
                true, "meu_login", null, "iniciais", null, null),
            new SalvarPerfilPublicoRequest(
                true, "admin", null, "iniciais", null, null),
        })
            Assert.NotEmpty(ContaService.ValidarPerfilPublico(
                pedido, "meu_login", out _));
    }

    [Fact]
    public void AvatarCorPadraoQuandoNuncaEscolheu()
    {
        var conta = new ContaUsuario();
        Assert.Equal("iniciais", conta.AvatarTipo);
        Assert.False(conta.PerfilPublico);
        Assert.False(conta.MostrarFavoritosPublico);
        Assert.Equal("#f2b705", ContaService.AvatarCorEfetiva(conta));
        conta.AvatarCor = "#123abc";
        Assert.Equal("#123abc", ContaService.AvatarCorEfetiva(conta));
    }

    // Motivo e fechado por tipo: motivo de perfil nao denuncia
    // comentario e vice-versa, e o alvo certo e obrigatorio.
    [Fact]
    public void DenunciaValidaTipoAlvoEMotivo()
    {
        Assert.Empty(DenunciasConta.Validar(
            new CriarDenunciaRequest(
                "comentario", Guid.NewGuid(), null, "spam", "detalhe"),
            out var comentario));
        Assert.Equal("comentario", comentario!.TipoAlvo);
        Assert.Empty(DenunciasConta.Validar(
            new CriarDenunciaRequest(
                "perfil", null, "Nome_Dela", "impersonacao", null),
            out var perfil));
        Assert.Equal("perfil", perfil!.TipoAlvo);

        foreach (var pedido in new[]
        {
            new CriarDenunciaRequest(
                "comentario", null, null, "spam", null),
            new CriarDenunciaRequest(
                "perfil", null, null, "spam", null),
            new CriarDenunciaRequest(
                "comentario", Guid.NewGuid(), null,
                "nome_inadequado", null),
            new CriarDenunciaRequest(
                "perfil", null, "Nome", "discurso_odio", null),
            new CriarDenunciaRequest(
                "linha", null, "Nome", "spam", null),
            new CriarDenunciaRequest(
                "perfil", null, "Nome", "spam", new string('a', 281)),
        })
            Assert.NotEmpty(DenunciasConta.Validar(pedido, out _));
    }

    [Fact]
    public void DecisaoValidaAcaoEDuracaoDaSuspensao()
    {
        foreach (var acao in new[]
        {
            "recusar", "ocultar", "obrigar_troca_nome",
            "bloquear_avaliacoes", "suspender", "banir",
        })
            Assert.Empty(DenunciasConta.ValidarDecisao(
                new DecidirDenunciaRequest(acao, null, null),
                out var validada, out _, out var dias));
        Assert.Empty(DenunciasConta.ValidarDecisao(
            new DecidirDenunciaRequest("suspender", "obs", null),
            out _, out _, out var padrao));
        Assert.Equal(7, padrao);
        Assert.NotEmpty(DenunciasConta.ValidarDecisao(
            new DecidirDenunciaRequest("apagar_conta", null, null),
            out _, out _, out _));
        Assert.NotEmpty(DenunciasConta.ValidarDecisao(
            new DecidirDenunciaRequest("suspender", null, 0),
            out _, out _, out _));
        Assert.NotEmpty(DenunciasConta.ValidarDecisao(
            new DecidirDenunciaRequest("suspender", null, 91),
            out _, out _, out _));
        Assert.NotEmpty(DenunciasConta.ValidarDecisao(
            new DecidirDenunciaRequest(
                "recusar", new string('a', 501), null),
            out _, out _, out _));
    }

    // Denunciante oculto tambem da administracao, e perfil publico
    // sem login nem id: se um campo desses entrar em qualquer DTO,
    // este teste quebra.
    [Fact]
    public void DtosNaoExpoemDenuncianteLoginNemIdDaConta()
    {
        static string[] Campos(Type tipo) => tipo.GetProperties()
            .Select(p => p.Name).ToArray();
        foreach (var tipo in new[]
        {
            typeof(DenunciaCriadaDto), typeof(DenunciaAdminDto),
            typeof(DenunciaDetalheAdminDto),
            typeof(AlvoDenunciaAdminDto),
            typeof(HistoricoDecisaoDenunciaDto),
            typeof(PerfilPublicoDto), typeof(ComentarioAvaliacaoDto),
        })
        {
            var campos = Campos(tipo);
            Assert.DoesNotContain(campos,
                c => c.Contains("Denunciante", StringComparison.Ordinal));
            Assert.DoesNotContain("Nick", campos);
            Assert.DoesNotContain("Login", campos);
            Assert.DoesNotContain("ContaId", campos);
            Assert.DoesNotContain("Senha", campos);
        }
        // A lista publica carrega id da avaliacao e avatar do autor,
        // que e o que a denuncia de comentario e a tela precisam.
        Assert.Contains("Id", Campos(typeof(ComentarioAvaliacaoDto)));
        Assert.Contains("AvatarTipo", Campos(typeof(ComentarioAvaliacaoDto)));
        Assert.Contains("AvatarCor", Campos(typeof(ComentarioAvaliacaoDto)));
        Assert.Contains("AvatarOpcao", Campos(typeof(ComentarioAvaliacaoDto)));
        Assert.Equal(
            ["NomeExibicao", "NomePerfil", "Instagram", "AvatarTipo",
             "AvatarCor", "AvatarOpcao", "MembroDesdeMesAno",
             "Avaliacoes", "Favoritos", "Conquistas"],
            Campos(typeof(PerfilPublicoDto)));
        // Favorito publico so identifica a linha ou parada na tela:
        // sem AlvoId da sincronizacao, ordem nem datas.
        Assert.Equal(
            ["TipoAlvo", "Codigo", "Modal", "Nome"],
            Campos(typeof(FavoritoPublicoDto)));
        Assert.Contains("MostrarFavoritosPublico",
            Campos(typeof(MeuPerfilPublicoDto)));
        Assert.Contains("MostrarFavoritosPublico",
            Campos(typeof(SalvarPerfilPublicoRequest)));
    }

    [Fact]
    public void ModeloTemDenunciasPerfilEIndicesDeIdempotencia()
    {
        using var db = BancoSemAbrir();
        var tabelas = db.Model.GetEntityTypes()
            .Select(e => e.GetTableName()).ToHashSet();
        Assert.Contains("ContasDenuncias", tabelas);

        var denuncia = db.Model.FindEntityType(typeof(ContaDenuncia))!;
        var unicos = denuncia.GetIndexes()
            .Where(i => i.IsUnique)
            .Select(i => (
                Propriedades: string.Join(",",
                    i.Properties.Select(p => p.Name)),
                Filtro: i.GetFilter()))
            .ToList();
        Assert.Contains(unicos, i =>
            i.Propriedades == "DenuncianteContaId,AvaliacaoId" &&
            i.Filtro!.Contains("'pendente'"));
        Assert.Contains(unicos, i =>
            i.Propriedades == "DenuncianteContaId,ContaAlvoId" &&
            i.Filtro!.Contains("'perfil'"));

        var conta = db.Model.FindEntityType(typeof(ContaUsuario))!;
        foreach (var propriedade in new[]
        {
            "PerfilPublico", "MostrarFavoritosPublico", "NomePerfil",
            "Instagram", "AvatarTipo",
            "AvatarCor", "AvatarOpcao", "TrocaNomeObrigatoriaEm",
            "SuspensaAte", "BanidaEm",
        })
            Assert.NotNull(conta.FindProperty(propriedade));
        Assert.Equal("iniciais",
            conta.FindProperty("AvatarTipo")!.GetDefaultValue());
        Assert.Equal(false,
            conta.FindProperty("MostrarFavoritosPublico")!
                .GetDefaultValue());
    }

    // Troca de nome obrigatoria bloqueia avaliar igual ao bloqueio
    // de avaliacoes; sem nome de exibicao continua pedindo o nome.
    [Fact]
    public void TrocaDeNomeObrigatoriaBloqueiaAvaliar()
    {
        var agora = new DateTimeOffset(2026, 12, 26, 1, 0, 0,
            TimeSpan.Zero);
        Assert.Equal("nome_exibicao_necessario",
            AvaliacoesConta.ErroParaAvaliar(new ContaUsuario()));
        Assert.Equal("troca_nome_necessaria",
            AvaliacoesConta.ErroParaAvaliar(new ContaUsuario
            {
                NomeExibicao = "Nome",
                TrocaNomeObrigatoriaEm = agora,
            }));
        Assert.Equal("avaliacoes_bloqueadas",
            AvaliacoesConta.ErroParaAvaliar(new ContaUsuario
            {
                NomeExibicao = "Nome",
                AvaliacoesBloqueadasEm = agora,
            }));
        Assert.Null(AvaliacoesConta.ErroParaAvaliar(
            new ContaUsuario { NomeExibicao = "Nome" }));
    }

    [Fact]
    public void SuspensaEBanidaEstaoImpedidasAteOPrazo()
    {
        var agora = new DateTimeOffset(2026, 12, 26, 1, 0, 0,
            TimeSpan.Zero);
        Assert.Null(ContaService.ContaImpedida(new ContaUsuario(), agora));
        Assert.Equal("conta_suspensa", ContaService.ContaImpedida(
            new ContaUsuario { SuspensaAte = agora.AddDays(7) }, agora));
        Assert.Null(ContaService.ContaImpedida(
            new ContaUsuario { SuspensaAte = agora.AddDays(-1) }, agora));
        Assert.Equal("conta_banida", ContaService.ContaImpedida(
            new ContaUsuario { BanidaEm = agora }, agora));
    }

    // Apagar a conta nao deixa perfil, instagram nem avatar para
    // tras na linha anonima.
    [Fact]
    public void AnonimizarLimpaPerfilEModeracao()
    {
        var agora = new DateTimeOffset(2026, 12, 26, 1, 0, 0,
            TimeSpan.Zero);
        var conta = new ContaUsuario
        {
            PerfilPublico = true,
            MostrarFavoritosPublico = true,
            NomePerfil = "Guilherme S.",
            Instagram = "gui.838",
            AvatarTipo = "opcao",
            AvatarCor = "#123abc",
            AvatarOpcao = "onibus",
            TrocaNomeObrigatoriaEm = agora,
            SuspensaAte = agora.AddDays(7),
            BanidaEm = agora,
        };
        ContaService.AnonimizarConta(conta, agora);
        Assert.False(conta.PerfilPublico);
        Assert.False(conta.MostrarFavoritosPublico);
        Assert.Null(conta.NomePerfil);
        Assert.Null(conta.Instagram);
        Assert.Equal("iniciais", conta.AvatarTipo);
        Assert.Null(conta.AvatarCor);
        Assert.Null(conta.AvatarOpcao);
        Assert.Null(conta.TrocaNomeObrigatoriaEm);
        Assert.Null(conta.SuspensaAte);
        Assert.Null(conta.BanidaEm);
    }

    // Favoritos no perfil publico exigem as duas escolhas juntas:
    // perfil publico sem o campo, ou campo ligado com perfil
    // privado, nao mostra favorito nenhum para outras pessoas.
    [Fact]
    public void FavoritosPublicosExigemPerfilPublicoECampoLigado()
    {
        Assert.False(ContaService.PodeMostrarFavoritos(
            new ContaUsuario()));
        Assert.False(ContaService.PodeMostrarFavoritos(
            new ContaUsuario { PerfilPublico = true }));
        Assert.False(ContaService.PodeMostrarFavoritos(
            new ContaUsuario { MostrarFavoritosPublico = true }));
        Assert.True(ContaService.PodeMostrarFavoritos(
            new ContaUsuario
            {
                PerfilPublico = true,
                MostrarFavoritosPublico = true,
            }));

        // O pedido carrega a escolha; nulo e o app antigo que nao
        // conhece o campo, e o servico mantem o valor guardado.
        Assert.Empty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                true, "Nome", null, "iniciais", null, null, true),
            "meu_login", out var ligado));
        Assert.True(ligado!.MostrarFavoritosPublico);
        Assert.Empty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                true, "Nome", null, "iniciais", null, null, false),
            "meu_login", out var desligado));
        Assert.False(desligado!.MostrarFavoritosPublico);
        Assert.Empty(ContaService.ValidarPerfilPublico(
            new SalvarPerfilPublicoRequest(
                true, "Nome", null, "iniciais", null, null),
            "meu_login", out var antigo));
        Assert.Null(antigo!.MostrarFavoritosPublico);
    }

    // Denunciar a si mesmo, no perfil ou na propria avaliacao,
    // recusa com denuncia_propria; outra conta denuncia normal.
    [Fact]
    public void DenunciaPropriaERecusada()
    {
        var eu = Guid.NewGuid();
        Assert.True(DenunciasConta.EhDenunciaPropria(eu, eu));
        Assert.False(DenunciasConta.EhDenunciaPropria(
            eu, Guid.NewGuid()));
    }

    // Sem sessao nao denuncia nem mexe no perfil, e a guarda barra
    // antes de tocar no banco nao aberto.
    [Fact]
    public async Task SemSessaoNaoDenunciaNemSalvaPerfil()
    {
        using var db = BancoSemAbrir();
        var limite = new LimiteConta();
        var contas = new ContaService(db, new SenhaConta(), limite);
        var denuncias = new DenunciasConta(db, contas, limite);
        var denuncia = await denuncias.CriarAsync(
            null,
            new CriarDenunciaRequest(
                "perfil", null, "Nome", "spam", null),
            CancellationToken.None);
        Assert.Equal("sessao_invalida", denuncia.Erro);
        var perfil = await contas.SalvarPerfilPublicoAsync(
            null,
            new SalvarPerfilPublicoRequest(
                true, "Nome", null, "iniciais", null, null),
            CancellationToken.None);
        Assert.Equal("sessao_invalida", perfil.Erro);
        var meu = await contas.MeuPerfilPublicoAsync(
            null, CancellationToken.None);
        Assert.Equal("sessao_invalida", meu.Erro);
    }
}
