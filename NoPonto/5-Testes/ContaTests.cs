using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;
using NoPonto.Domain.Entities;
using Xunit;

namespace NoPonto.Tests;

// Conta com nick e senha: validacao, hash Argon2id, limite de
// tentativas e modelo das tabelas. Fluxo completo com banco fica
// para integracao com PostgreSQL descartavel.
public sealed class ContaTests
{
    [Theory]
    [InlineData("guilherme", "senha-boa-123", true)]
    [InlineData("gui_838", "outra-senha-boa", true)]
    [InlineData("ab", "senha-boa-123", false)]
    [InlineData("_gui", "senha-boa-123", false)]
    [InlineData("gui_", "senha-boa-123", false)]
    [InlineData("gui__838", "senha-boa-123", false)]
    [InlineData("guilherme!", "senha-boa-123", false)]
    [InlineData("admin", "senha-boa-123", false)]
    [InlineData("a_d_m_i_n", "senha-boa-123", false)]
    [InlineData("guilherme", "curta", false)]
    [InlineData("guilherme", "1234567890", false)]
    [InlineData("guilherme", "guilherme-123", false)]
    public void ValidacaoDeNickESenha(string nick, string senha, bool valido) =>
        Assert.Equal(valido, ContaService.Validar(
            nick, senha, "nome_publico").Count == 0);

    [Theory]
    [InlineData("Guilherme", true)]
    [InlineData("Jose_838", true)]
    [InlineData("JOSÉ", true)]
    [InlineData("ab", false)]
    [InlineData("_gui", false)]
    [InlineData("gui_", false)]
    [InlineData("gui__838", false)]
    [InlineData("gui silva", false)]
    [InlineData("gui!", false)]
    [InlineData("admin", false)]
    [InlineData("a_d_m_i_n", false)]
    [InlineData("nome_muito_longo_12345", false)]
    [InlineData(null, false)]
    [InlineData("", false)]
    public void ValidacaoDeNomeExibicao(string? nome, bool valido) =>
        Assert.Equal(valido,
            ContaService.ValidarNomeExibicao(nome).Count == 0);

    [Fact]
    public void NomeExibicaoPreservaCaixaENormalizaSemAcento()
    {
        Assert.Equal("José_838",
            ContaService.LimparNomeExibicao("  José_838 "));
        Assert.Equal("jose_838",
            ContaService.NormalizarNomeExibicao("José_838"));
        Assert.Equal("jose",
            ContaService.NormalizarNomeExibicao("JOSE"));
    }

    [Fact]
    public void CadastroExigeNomeExibicaoESenhaSemNome()
    {
        Assert.NotEmpty(ContaService.Validar(
            "guilherme", "senha-boa-123", null));
        Assert.NotEmpty(ContaService.Validar(
            "guilherme", "jose_838-senha", "José_838"));
        Assert.Empty(ContaService.Validar(
            "guilherme", "senha-boa-123", "José_838"));
    }

    // Login e nome de exibicao dividem o mesmo espaco: candidato que
    // e login de alguem ou nome de exibicao de outra conta esta
    // ocupado, sem a resposta dizer de qual tipo ele e.
    [Fact]
    public void NomeOcupadoFechaColisaoCruzada()
    {
        var eu = Guid.NewGuid();
        var outra = Guid.NewGuid();
        var contas = new List<(Guid, string?, string?)>
        {
            (eu, "meu_login", "meu_nome"),
            (outra, "login_dela", "nome_dela"),
            (Guid.NewGuid(), "sem_nome_ainda", null),
        };
        // Login de outra conta nao vira meu nome de exibicao.
        Assert.True(ContaService.NomeOcupado(
            "login_dela", eu, contas, reservado: false));
        // Nome de exibicao de outra conta nao vira login nem nome.
        Assert.True(ContaService.NomeOcupado(
            "nome_dela", eu, contas, reservado: false));
        Assert.True(ContaService.NomeOcupado(
            "nome_dela", null, contas, reservado: false));
        // Meu proprio login nao vira meu nome de exibicao.
        Assert.True(ContaService.NomeOcupado(
            "meu_login", eu, contas, reservado: false));
        // Meu nome atual nao bloqueia trocar so a caixa.
        Assert.False(ContaService.NomeOcupado(
            "meu_nome", eu, contas, reservado: false));
        // Nome reservado de conta apagada continua ocupado.
        Assert.True(ContaService.NomeOcupado(
            "nome_livre", null, contas, reservado: true));
        Assert.False(ContaService.NomeOcupado(
            "nome_livre", null, contas, reservado: false));
    }

    [Fact]
    public void ModeloTemIndiceUnicoFiltradoDoNomeExibicao()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened", x => x.UseNetTopologySuite())
                .Options);
        var conta = db.Model.FindEntityType(typeof(ContaUsuario))!;
        var indice = conta.GetIndexes().Single(i =>
            i.Properties.Select(p => p.Name)
                .SequenceEqual(["NomeExibicaoNormalizado"]));
        Assert.True(indice.IsUnique);
        Assert.Contains("IS NOT NULL", indice.GetFilter());
    }

    [Theory]
    [InlineData(null, true)]
    [InlineData("-criadaEm", true)]
    [InlineData("criadaEm", true)]
    [InlineData("-nomeExibicao", true)]
    [InlineData("ultimoAcessoEm", true)]
    [InlineData("-login", false)]
    [InlineData("nick", false)]
    public void OrdenacaoDaListaAdminDeContas(
        string? ordenacao, bool valida) =>
        Assert.Equal(valida,
            ContaService.OrdenacaoContasValida(ordenacao));

    // A lista admin nao pode carregar login nem dado sensivel: se um
    // campo desses entrar no DTO, este teste quebra.
    [Fact]
    public void ContaAdminDtoNaoTemLoginNemDadoSensivel()
    {
        var campos = typeof(ContaAdminDto).GetProperties()
            .Select(p => p.Name).ToHashSet();
        Assert.Equal(
            new HashSet<string>
            {
                "IdCurto", "NomeExibicao", "CriadaEm", "UltimoAcessoEm",
                "Favoritos", "Avaliacoes", "Comentarios",
                "BloqueadaAvaliar", "PerfilPublico",
                "TrocaNomeObrigatoria", "SuspensaAte", "Banida",
            },
            campos);
    }

    // Contrato com o app: trocar a senha pede senha atual, codigo de
    // recuperacao vigente e nova senha, e devolve so o codigo novo.
    // Apagar e recuperar continuam pedindo o codigo.
    [Fact]
    public void ContratoTrocaSenhaApagarERecuperarPedemCodigo()
    {
        static string[] Campos(Type tipo) => tipo.GetProperties()
            .Select(p => p.Name).ToArray();
        Assert.Equal(
            ["SenhaAtual", "CodigoRecuperacao", "NovaSenha"],
            Campos(typeof(TrocarSenhaRequest)));
        Assert.Equal(
            ["CodigoRecuperacao"], Campos(typeof(CodigoRecuperacaoDto)));
        Assert.Equal(
            ["SenhaAtual", "CodigoRecuperacao"],
            Campos(typeof(ApagarContaRequest)));
        Assert.Contains(
            "CodigoRecuperacao", Campos(typeof(RecuperarContaRequest)));
    }

    [Fact]
    public async Task HashArgon2idConfereSenhaCertaERecusaErrada()
    {
        var senhas = new SenhaConta();
        var hash = await senhas.GerarHashAsync(
            "senha-boa-123", CancellationToken.None);
        Assert.NotNull(hash);
        Assert.StartsWith("argon2id$v1$m=65536,t=3,p=1$", hash);
        Assert.True(await senhas.ConferirAsync(
            "senha-boa-123", hash, CancellationToken.None));
        Assert.False(await senhas.ConferirAsync(
            "senha-errada-123", hash, CancellationToken.None));
        Assert.False(await senhas.ConferirAsync(
            "senha-boa-123", null, CancellationToken.None));
    }

    [Fact]
    public void LimiteEstouraNaJanelaELiberaDepois()
    {
        var agora = new DateTimeOffset(2026, 12, 25, 14, 0, 0, TimeSpan.Zero);
        var relogio = new RelogioManual(agora);
        var limite = new LimiteConta(relogio);
        Assert.Null(limite.Registrar("login:nick:gui", 2, TimeSpan.FromMinutes(15)));
        Assert.Null(limite.Registrar("login:nick:gui", 2, TimeSpan.FromMinutes(15)));
        Assert.NotNull(limite.Registrar("login:nick:gui", 2, TimeSpan.FromMinutes(15)));
        relogio.Agora = agora.AddMinutes(16);
        Assert.Null(limite.Consultar("login:nick:gui", 2, TimeSpan.FromMinutes(15)));
    }

    [Fact]
    public void ModeloTemTabelasDaContaEProximasEtapas()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened", x => x.UseNetTopologySuite())
                .Options);
        var tabelas = db.Model.GetEntityTypes()
            .Select(e => e.GetTableName()).ToHashSet();
        Assert.Contains("ContasUsuarios", tabelas);
        Assert.Contains("ContasSessoes", tabelas);
        Assert.Contains("NicksReservados", tabelas);
        Assert.Contains("ContasCodigosRecuperacao", tabelas);
        Assert.Contains("ContasFavoritos", tabelas);
        Assert.Contains("ContasAvaliacoes", tabelas);
    }

    [Fact]
    public void CodigoDeRecuperacaoFormatoAlfabetoEHash()
    {
        Assert.Equal(31, CodigoRecuperacaoConta.Alfabeto.Length);
        Assert.DoesNotContain('0', CodigoRecuperacaoConta.Alfabeto);
        Assert.DoesNotContain('1', CodigoRecuperacaoConta.Alfabeto);
        Assert.DoesNotContain('I', CodigoRecuperacaoConta.Alfabeto);
        Assert.DoesNotContain('L', CodigoRecuperacaoConta.Alfabeto);
        Assert.DoesNotContain('O', CodigoRecuperacaoConta.Alfabeto);

        var codigo = CodigoRecuperacaoConta.Gerar();
        Assert.Matches(
            "^[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}-[A-Z2-9]{4}$", codigo);
        var normalizado = CodigoRecuperacaoConta.Normalizar(codigo);
        Assert.Equal(16, normalizado!.Length);
        // Com ou sem hifen, maiuscula ou minuscula: mesmo codigo.
        Assert.Equal(normalizado, CodigoRecuperacaoConta.Normalizar(
            codigo.Replace("-", "").ToLowerInvariant()));
        Assert.Equal(normalizado, CodigoRecuperacaoConta.Normalizar(
            codigo.Replace("-", " ")));

        var hash = CodigoRecuperacaoConta.Hash(codigo);
        Assert.Equal(64, hash.Length);
        Assert.True(CodigoRecuperacaoConta.Conferir(codigo, hash));
        Assert.True(CodigoRecuperacaoConta.Conferir(
            codigo.ToLowerInvariant(), hash));
        Assert.False(CodigoRecuperacaoConta.Conferir(
            CodigoRecuperacaoConta.Gerar(), hash));
        Assert.False(CodigoRecuperacaoConta.Conferir("curto", hash));
        Assert.False(CodigoRecuperacaoConta.Conferir(codigo, null));
        Assert.Null(CodigoRecuperacaoConta.Normalizar("OOOO-OOOO-OOOO-OOOO"));
        Assert.Null(CodigoRecuperacaoConta.Normalizar(null));
    }

    // Banco nao aberto de proposito: se a guarda nao barrar antes, a
    // chamada tenta conectar e o teste falha.
    private static ContaService ServicoSemBanco(LimiteConta limite)
    {
        var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened",
                    x => x.UseNetTopologySuite())
                .Options);
        return new ContaService(db, new SenhaConta(), limite);
    }

    [Fact]
    public async Task LoginComSenhaCurtaRecusaAntesDoHashEBanco()
    {
        var servico = ServicoSemBanco(new LimiteConta());
        var resultado = await servico.EntrarAsync(
            new EntrarContaRequest("guilherme", "curta", null),
            CancellationToken.None);
        Assert.Equal("credenciais_invalidas", resultado.Erro);
    }

    // Formato invalido, nome reservado, login igual ao nome de
    // exibicao e pedido vazio respondem nao disponivel sem tocar no
    // banco e sem dizer o motivo.
    [Fact]
    public async Task DisponibilidadeInvalidaRespondeGenericoSemBanco()
    {
        var servico = ServicoSemBanco(new LimiteConta());
        foreach (var pedido in new[]
        {
            new DisponibilidadeRequest("ab", null, null),
            new DisponibilidadeRequest(null, "admin", null),
            new DisponibilidadeRequest("mesmo_nome", "Mesmo_Nome", null),
            new DisponibilidadeRequest(null, null, null),
        })
        {
            var resultado = await servico.DisponibilidadeAsync(
                pedido, CancellationToken.None);
            Assert.False(resultado.Disponivel);
            Assert.Null(resultado.Erro);
        }
    }

    [Fact]
    public async Task DisponibilidadeRespeitaLimiteAntesDoBanco()
    {
        var instalacao = Guid.NewGuid();
        var limite = new LimiteConta();
        for (var i = 0; i < 120; i++)
            limite.Registrar(
                $"disponibilidade:instalacao:{instalacao}",
                int.MaxValue, TimeSpan.FromMinutes(15));
        var servico = ServicoSemBanco(limite);
        var resultado = await servico.DisponibilidadeAsync(
            new DisponibilidadeRequest("nome_livre", null, instalacao),
            CancellationToken.None);
        Assert.Equal("limite_conta", resultado.Erro);
        Assert.NotNull(resultado.RetryAfterSegundos);
        Assert.Null(resultado.Disponivel);
    }

    // Conferir disponibilidade nao gasta criacao. Ate 3 por dia por
    // aparelho a conta nasce ativa; passou do limite, entra
    // pendente de aprovacao em vez de esperar um dia.
    [Fact]
    public void LimiteCriacaoSeparadoDaDisponibilidadeEPendenteAposLimite()
    {
        var agora = new DateTimeOffset(2026, 12, 25, 22, 0, 0, TimeSpan.Zero);
        var relogio = new RelogioManual(agora);
        var limite = new LimiteConta(relogio);
        var instalacao = Guid.NewGuid();
        for (var i = 0; i < 120; i++)
            limite.Registrar(
                $"disponibilidade:instalacao:{instalacao}",
                int.MaxValue, TimeSpan.FromMinutes(15));
        for (var i = 0; i < ContaService.MaximoCriacoesInstalacaoDia; i++)
        {
            var ativa = ContaService.DecidirCriacao(
                limite, instalacao, pendentesGlobal: 0,
                pendentesInstalacao: 0);
            Assert.False(ativa.Pendente);
            Assert.Null(ativa.EsperaSegundos);
        }

        relogio.Agora = agora.AddMinutes(31);
        var pendente = ContaService.DecidirCriacao(
            limite, instalacao, pendentesGlobal: 0,
            pendentesInstalacao: 0);
        Assert.True(pendente.Pendente);
        Assert.Null(pendente.EsperaSegundos);
        // Outra instalacao nao herda o estouro desta.
        var outra = ContaService.DecidirCriacao(
            limite, Guid.NewGuid(), pendentesGlobal: 1,
            pendentesInstalacao: 0);
        Assert.False(outra.Pendente);
    }

    // Fila anti-spam cheia recusa com espera: teto de pendentes
    // vivos por instalacao e global, e de solicitacoes no dia.
    [Fact]
    public void FilaPendenteCheiaRecusaComEspera()
    {
        var agora = new DateTimeOffset(2026, 12, 25, 22, 0, 0, TimeSpan.Zero);
        var relogio = new RelogioManual(agora);
        var limite = new LimiteConta(relogio);
        var instalacao = Guid.NewGuid();
        for (var i = 0; i < ContaService.MaximoCriacoesInstalacaoDia; i++)
            ContaService.DecidirCriacao(limite, instalacao, 0, 0);

        var filaInstalacao = ContaService.DecidirCriacao(
            limite, instalacao, pendentesGlobal: 5,
            pendentesInstalacao: ContaService.MaximoPendentesInstalacao);
        Assert.False(filaInstalacao.Pendente);
        Assert.Equal(24 * 3600, filaInstalacao.EsperaSegundos);

        var filaGlobal = ContaService.DecidirCriacao(
            limite, instalacao,
            pendentesGlobal: ContaService.MaximoPendentesGlobal,
            pendentesInstalacao: 0);
        Assert.False(filaGlobal.Pendente);
        Assert.Equal(24 * 3600, filaGlobal.EsperaSegundos);

        for (var i = 0;
             i < ContaService.MaximoSolicitacoesPendentesInstalacaoDia;
             i++)
            Assert.True(ContaService.DecidirCriacao(
                limite, instalacao, pendentesGlobal: i,
                pendentesInstalacao: i).Pendente);
        var solicitacoes = ContaService.DecidirCriacao(
            limite, instalacao, pendentesGlobal: 0,
            pendentesInstalacao: 0);
        Assert.False(solicitacoes.Pendente);
        Assert.Equal(24 * 3600, solicitacoes.EsperaSegundos);
    }

    // O limite e por aparelho, nao global: sem id de instalacao nao
    // ha contador para estourar e a conta nasce ativa, e muita
    // criacao em outros aparelhos nao manda esta para a fila.
    [Fact]
    public void LimiteCriacaoPorAparelhoNaoEGlobal()
    {
        Assert.Equal(3, ContaService.MaximoCriacoesInstalacaoDia);
        var limite = new LimiteConta();
        for (var i = 0; i < 50; i++)
        {
            var ativa = ContaService.DecidirCriacao(limite, null, 0, 0);
            Assert.False(ativa.Pendente);
            Assert.Null(ativa.EsperaSegundos);
        }
        // Um aparelho estourado nao contamina o outro.
        var estourada = Guid.NewGuid();
        for (var i = 0; i < ContaService.MaximoCriacoesInstalacaoDia; i++)
            ContaService.DecidirCriacao(limite, estourada, 0, 0);
        Assert.True(ContaService.DecidirCriacao(
            limite, estourada, 0, 0).Pendente);
        Assert.False(ContaService.DecidirCriacao(
            limite, Guid.NewGuid(), 0, 0).Pendente);
        // O texto da pendencia diz beta, 3 por dia, por aparelho e
        // que nao e limite global.
        Assert.Contains("beta", ContaService.MensagemPendenteAprovacao);
        Assert.Contains("3 contas por dia",
            ContaService.MensagemPendenteAprovacao);
        Assert.Contains("por aparelho",
            ContaService.MensagemPendenteAprovacao);
        Assert.Contains("não é um limite global",
            ContaService.MensagemPendenteAprovacao);
    }

    // Contrato da pendencia: cadastro pendente nao carrega token e
    // a lista da administracao nao expoe login.
    [Fact]
    public void ContratoPendenteSemTokenENemLoginNoAdmin()
    {
        static string[] Campos(Type tipo) => tipo.GetProperties()
            .Select(p => p.Name).ToArray();
        Assert.Equal(
            ["Status", "ExpiraEm", "Mensagem"],
            Campos(typeof(CadastroPendenteDto)));
        Assert.Equal(
            ["Id", "NomeExibicao", "CriadaEm", "MotivoLimite"],
            Campos(typeof(ContaPendenteAdminDto)));
        Assert.Equal(TimeSpan.FromDays(7), ContaService.ValidadePendencia);
    }

    [Fact]
    public void ModeloTemPendenciaDeAprovacaoComIndice()
    {
        using var db = new TransporteDbContext(
            new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql("Host=localhost;Database=not-opened",
                    x => x.UseNetTopologySuite())
                .Options);
        var conta = db.Model.FindEntityType(typeof(ContaUsuario))!;
        Assert.NotNull(conta.FindProperty("PendenteAprovacaoAte"));
        Assert.Equal(40, conta.FindProperty("PendenciaMotivo")!
            .GetMaxLength());
        Assert.Contains(conta.GetIndexes(), i =>
            i.Properties.Select(p => p.Name)
                .SequenceEqual(["PendenteAprovacaoAte"]));
    }

    // Recusar e expirar anonimizam igual: nomes e senha somem e a
    // pendencia fecha, liberando login e nome de exibicao.
    [Fact]
    public void AnonimizarLiberaNomesEFechaPendencia()
    {
        var agora = new DateTimeOffset(2026, 12, 25, 22, 0, 0, TimeSpan.Zero);
        var conta = new ContaUsuario
        {
            Id = Guid.NewGuid(),
            Nick = "gui_838",
            NickNormalizado = "gui_838",
            NomeExibicao = "Gui",
            NomeExibicaoNormalizado = "gui",
            SenhaHash = "hash",
            PendenteAprovacaoAte = agora.AddDays(7),
            PendenciaMotivo = ContaService.MotivoLimiteCriacao,
            PendenciaInstalacaoId = Guid.NewGuid(),
            CriadoEm = agora,
        };
        ContaService.AnonimizarConta(conta, agora);
        Assert.Null(conta.Nick);
        Assert.Null(conta.NickNormalizado);
        Assert.Null(conta.NomeExibicao);
        Assert.Null(conta.NomeExibicaoNormalizado);
        Assert.Null(conta.SenhaHash);
        Assert.Null(conta.PendenteAprovacaoAte);
        Assert.Null(conta.PendenciaMotivo);
        Assert.Null(conta.PendenciaInstalacaoId);
        Assert.Equal(agora, conta.ApagadaEm);
    }

    [Fact]
    public async Task RecuperarValidaNovaSenhaAntesDoCodigo()
    {
        var servico = ServicoSemBanco(new LimiteConta());
        var curta = await servico.RecuperarAsync(
            new RecuperarContaRequest("guilherme", "qualquer", "curta", null),
            CancellationToken.None);
        Assert.NotNull(curta.Erros);
        var comNick = await servico.RecuperarAsync(
            new RecuperarContaRequest(
                "guilherme", "qualquer", "guilherme-123", null),
            CancellationToken.None);
        Assert.NotNull(comNick.Erros);
    }

    [Fact]
    public async Task RecuperarRespeitaLimiteAntesDoBanco()
    {
        var limite = new LimiteConta();
        for (var i = 0; i < 5; i++)
            limite.Registrar(
                "recuperar:nick:guilherme", int.MaxValue,
                TimeSpan.FromMinutes(15));
        var servico = ServicoSemBanco(limite);
        var resultado = await servico.RecuperarAsync(
            new RecuperarContaRequest(
                "guilherme", "ABCD-EFGH-JKMN-PQRS", "senha-nova-123", null),
            CancellationToken.None);
        Assert.Equal("limite_conta", resultado.Erro);
        Assert.NotNull(resultado.RetryAfterSegundos);
    }

    private static readonly DateTimeOffset Agora =
        new(2026, 12, 25, 18, 0, 0, TimeSpan.Zero);
    private static readonly Guid ContaId = Guid.NewGuid();

    private static FavoritoContaDto Favorito(
        string linhaId, string modal = "onibus",
        DateTimeOffset? adicionadaEm = null) => new(
        linhaId, linhaId, $"Linha {linhaId}", modal, null,
        adicionadaEm ?? Agora.AddDays(-1));

    private static ContaFavorito Linha(
        string alvoId, int ordem, long versao,
        DateTimeOffset? apagadoEm = null) => new()
    {
        Id = Guid.NewGuid(),
        ContaId = ContaId,
        TipoAlvo = "linha",
        AlvoId = alvoId,
        Codigo = alvoId,
        Nome = $"Linha {alvoId}",
        Modal = "onibus",
        Ordem = ordem,
        Versao = versao,
        CriadoEm = Agora.AddDays(-2),
        AtualizadoEm = Agora.AddDays(-2),
        ApagadoEm = apagadoEm,
    };

    private static IReadOnlyList<FavoritoValidado> Validados(
        params FavoritoContaDto[] favoritos)
    {
        var erros = FavoritosConta.Validar(favoritos, Agora, out var lista);
        Assert.Empty(erros);
        return lista;
    }

    [Fact]
    public void FavoritosValidacaoLimitesEModal()
    {
        Assert.NotEmpty(FavoritosConta.Validar(null, Agora, out _));
        Assert.NotEmpty(FavoritosConta.Validar(
            Enumerable.Range(0, 201).Select(i => Favorito($"l{i}")).ToList(),
            Agora, out _));
        Assert.NotEmpty(FavoritosConta.Validar(
            [Favorito("838", modal: "aviao")], Agora, out _));
        Assert.NotEmpty(FavoritosConta.Validar(
            [Favorito("")], Agora, out _));
        Assert.NotEmpty(FavoritosConta.Validar(
            [new FavoritoContaDto("838", new string('9', 41), "x",
                "onibus", null, null)], Agora, out _));
        // Duplicado fica so o primeiro; adicionadaEm futura vira agora.
        var lista = Validados(
            Favorito("838", adicionadaEm: Agora.AddDays(30)),
            Favorito("838"));
        Assert.Single(lista);
        Assert.Equal(Agora, lista[0].AdicionadaEm);
    }

    [Fact]
    public void FavoritosPrimeiroPutCarimbaVersaoUm()
    {
        var plano = FavoritosConta.Planejar(
            [], Validados(Favorito("838"), Favorito("855", "brt")),
            unir: false, versaoBase: 0, ContaId, Agora);
        Assert.False(plano.Conflito);
        Assert.Equal(1, plano.Versao);
        Assert.Equal(2, plano.Novos.Count);
        Assert.All(plano.Novos, f => Assert.Equal(1, f.Versao));
        Assert.Equal(["838", "855"],
            plano.Favoritos.Select(f => f.LinhaId!).ToArray());
    }

    [Fact]
    public void FavoritosPutSemMudancaMantemVersao()
    {
        var existentes = new List<ContaFavorito>
            { Linha("838", 0, 3), Linha("855", 1, 3) };
        var plano = FavoritosConta.Planejar(
            existentes, Validados(Favorito("838"), Favorito("855")),
            unir: false, versaoBase: 3, ContaId, Agora);
        Assert.False(plano.Conflito);
        Assert.Equal(3, plano.Versao);
        Assert.Empty(plano.Novos);
        Assert.All(existentes, f => Assert.Equal(3, f.Versao));
    }

    [Fact]
    public void FavoritosConflitoDevolveListaAtual()
    {
        var existentes = new List<ContaFavorito>
            { Linha("838", 0, 4), Linha("855", 1, 2, Agora.AddHours(-1)) };
        var plano = FavoritosConta.Planejar(
            existentes, Validados(Favorito("884")),
            unir: false, versaoBase: 3, ContaId, Agora);
        Assert.True(plano.Conflito);
        Assert.Equal(4, plano.Versao);
        Assert.Equal(["838"],
            plano.Favoritos.Select(f => f.LinhaId!).ToArray());
    }

    [Fact]
    public void FavoritosRemocaoViraLapideECarimbaSoAlteradas()
    {
        var existentes = new List<ContaFavorito>
            { Linha("838", 0, 2), Linha("855", 1, 2) };
        var plano = FavoritosConta.Planejar(
            existentes, Validados(Favorito("838")),
            unir: false, versaoBase: 2, ContaId, Agora);
        Assert.Equal(3, plano.Versao);
        Assert.Equal(["838"],
            plano.Favoritos.Select(f => f.LinhaId!).ToArray());
        Assert.Equal(2, existentes[0].Versao);
        Assert.Equal(Agora, existentes[1].ApagadoEm);
        Assert.Equal(3, existentes[1].Versao);
    }

    [Fact]
    public void FavoritosReordenarCarimbaMovidas()
    {
        var existentes = new List<ContaFavorito>
            { Linha("838", 0, 2), Linha("855", 1, 2) };
        var plano = FavoritosConta.Planejar(
            existentes, Validados(Favorito("855"), Favorito("838")),
            unir: false, versaoBase: 2, ContaId, Agora);
        Assert.Equal(3, plano.Versao);
        Assert.Equal(["855", "838"],
            plano.Favoritos.Select(f => f.LinhaId!).ToArray());
        Assert.All(existentes, f => Assert.Equal(3, f.Versao));
    }

    [Fact]
    public void FavoritosUnirJuntaSemRessuscitarRemocaoNova()
    {
        var existentes = new List<ContaFavorito>
        {
            Linha("838", 0, 5),
            Linha("855", 1, 6, Agora.AddHours(-2)),
            Linha("884", 2, 4, Agora.AddDays(-3)),
        };
        // Local tinha 855 adicionada antes da remocao no servidor e
        // 884 adicionada depois da remocao dela; 838 ja estava la.
        var plano = FavoritosConta.Planejar(
            existentes,
            Validados(
                Favorito("855", adicionadaEm: Agora.AddDays(-1)),
                Favorito("884", adicionadaEm: Agora.AddHours(-1)),
                Favorito("67", "brt")),
            unir: true, versaoBase: 0, ContaId, Agora);
        Assert.False(plano.Conflito);
        Assert.Equal(7, plano.Versao);
        Assert.Equal(["884", "67", "838"],
            plano.Favoritos.Select(f => f.LinhaId!).ToArray());
        Assert.NotNull(existentes[1].ApagadoEm);
        Assert.Null(existentes[2].ApagadoEm);
        Assert.Equal(7, existentes[2].Versao);
    }

    [Fact]
    public void FavoritosUnirSemNovidadeMantemVersao()
    {
        var existentes = new List<ContaFavorito> { Linha("838", 0, 5) };
        var plano = FavoritosConta.Planejar(
            existentes, Validados(Favorito("838")),
            unir: true, versaoBase: 0, ContaId, Agora);
        Assert.Equal(5, plano.Versao);
        Assert.Empty(plano.Novos);
    }

    private sealed class RelogioManual(DateTimeOffset agora) : TimeProvider
    {
        public DateTimeOffset Agora { get; set; } = agora;
        public override DateTimeOffset GetUtcNow() => Agora;
    }
}
