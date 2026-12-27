using Microsoft.AspNetCore.Mvc;
using NoPonto.Application.Conta;
using NoPonto.Application.DTOs.Conta;

namespace NoPonto.API.Controllers;

// Conta opcional com login (nick), nome de exibicao publico separado
// e senha. Sem e-mail, sem nome real. O app continua funcionando sem
// conta; favoritos e metricas locais nao dependem destas rotas.
[ApiController]
[Route("conta")]
public sealed class ContaController(ContaService contas) : ControllerBase
{
    // Cadastro dentro do limite nasce ativo, com sessao e codigo.
    // Passou do limite de criacao, entra pendente de aprovacao da
    // administracao: 202 com status pendente_aprovacao, sem token.
    [HttpPost("criar")]
    [ProducesResponseType<SessaoContaDto>(201)]
    [ProducesResponseType<CadastroPendenteDto>(202)]
    [ProducesResponseType(400)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    public async Task<IActionResult> Criar(
        [FromBody] CriarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.CriarAsync(pedido, ct);
        if (resultado.Sessao is { } sessao)
            return Created("/conta/eu", sessao);
        if (resultado.Pendente is { } pendente)
            return Accepted(pendente);
        return Erro(resultado);
    }

    // Disponibilidade de login e/ou nome de exibicao para o cadastro.
    // Responde so { disponivel }, sem dizer qual campo esta ocupado.
    [HttpPost("disponibilidade")]
    [ProducesResponseType<DisponibilidadeDto>(200)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<DisponibilidadeDto>> Disponibilidade(
        [FromBody] DisponibilidadeRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.DisponibilidadeAsync(pedido, ct);
        return resultado.Disponivel is { } disponivel
            ? Ok(new DisponibilidadeDto(disponivel))
            : Erro(resultado);
    }

    // Conta pendente de aprovacao com a senha certa recebe 403 com
    // status pendente_aprovacao e o prazo da reserva, sem token.
    [HttpPost("entrar")]
    [ProducesResponseType<SessaoContaDto>(200)]
    [ProducesResponseType<CadastroPendenteDto>(403)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<IActionResult> Entrar(
        [FromBody] EntrarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.EntrarAsync(pedido, ct);
        if (resultado.Sessao is { } sessao) return Ok(sessao);
        if (resultado.Pendente is { } pendente)
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                erro = "pendente_aprovacao",
                status = pendente.Status,
                expiraEm = pendente.ExpiraEm,
                mensagem = pendente.Mensagem,
            });
        if (resultado.Erro is "conta_suspensa" or "conta_banida")
            return StatusCode(StatusCodes.Status403Forbidden, new
            {
                erro = resultado.Erro,
                suspensaAte = resultado.SuspensaAte,
                mensagem = resultado.Erro == "conta_suspensa"
                    ? "Conta suspensa pela moderacao ate a data indicada."
                    : "Conta banida pela moderacao.",
            });
        return Erro(resultado);
    }

    // Recuperar com o codigo longo mostrado na criacao. Devolve
    // sessao nova e um codigo novo; o antigo morre no uso.
    [HttpPost("recuperar")]
    [ProducesResponseType<SessaoContaDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<SessaoContaDto>> Recuperar(
        [FromBody] RecuperarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.RecuperarAsync(pedido, ct);
        return resultado.Sessao is { } sessao ? Ok(sessao) : Erro(resultado);
    }

    // Gerar codigo so para conta antiga ainda sem codigo, com a
    // senha atual. Quem ja tem codigo recebe 409 codigo_ja_existe:
    // codigo novo nasce ao trocar a senha ou ao recuperar a conta.
    [HttpPost("codigo-recuperacao/regenerar")]
    [ProducesResponseType<CodigoRecuperacaoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<CodigoRecuperacaoDto>> RegenerarCodigo(
        [FromBody] RegenerarCodigoRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.RegenerarCodigoAsync(Token(), pedido, ct);
        return resultado.Codigo is { } codigo ? Ok(codigo) : Erro(resultado);
    }

    // Trocar a senha exige senha atual e codigo de recuperacao
    // vigente; o sucesso devolve um codigo novo, revoga o usado e
    // as outras sessoes, mantendo a sessao atual.
    [HttpPost("trocar-senha")]
    [ProducesResponseType<CodigoRecuperacaoDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<CodigoRecuperacaoDto>> TrocarSenha(
        [FromBody] TrocarSenhaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.TrocarSenhaAsync(Token(), pedido, ct);
        return resultado.Codigo is { } codigo ? Ok(codigo) : Erro(resultado);
    }

    [HttpGet("eu")]
    [ProducesResponseType<MinhaContaDto>(200)]
    [ProducesResponseType(401)]
    public async Task<ActionResult<MinhaContaDto>> Eu(CancellationToken ct)
    {
        var resultado = await contas.MinhaContaAsync(Token(), ct);
        return resultado.Conta is { } conta ? Ok(conta) : Erro(resultado);
    }

    // Definir ou trocar o nome de exibicao logado. Conta antiga sem
    // nome define o primeiro aqui.
    [HttpPut("nome-exibicao")]
    [ProducesResponseType<MinhaContaDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<MinhaContaDto>> NomeExibicao(
        [FromBody] NomeExibicaoRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.DefinirNomeExibicaoAsync(
            Token(), pedido, ct);
        return resultado.Conta is { } conta ? Ok(conta) : Erro(resultado);
    }

    // Perfil publico da propria conta, publico ou privado, para
    // preencher a tela de edicao.
    [HttpGet("perfil-publico")]
    [ProducesResponseType<MeuPerfilPublicoDto>(200)]
    [ProducesResponseType(401)]
    public async Task<ActionResult<MeuPerfilPublicoDto>> MeuPerfilPublico(
        CancellationToken ct)
    {
        var resultado = await contas.MeuPerfilPublicoAsync(Token(), ct);
        return resultado.MeuPerfil is { } perfil ? Ok(perfil) : Erro(resultado);
    }

    // Salvar o perfil publico inteiro: ligar exige nomePerfil,
    // avatarTipo iniciais ou opcao (onibus, vlt, trem, barca ou
    // ponto) e avatarCor em #RRGGBB. Campo nulo limpa o guardado.
    [HttpPut("perfil-publico")]
    [ProducesResponseType<MeuPerfilPublicoDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<MeuPerfilPublicoDto>> SalvarPerfilPublico(
        [FromBody] SalvarPerfilPublicoRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.SalvarPerfilPublicoAsync(
            Token(), pedido, ct);
        return resultado.MeuPerfil is { } perfil ? Ok(perfil) : Erro(resultado);
    }

    // Conquistas da propria conta: desbloqueadas, destaque, XP e
    // nivel calculados no servidor, banner e cor do banner.
    [HttpGet("conquistas")]
    [ProducesResponseType<MinhasConquistasDto>(200)]
    [ProducesResponseType(401)]
    public async Task<ActionResult<MinhasConquistasDto>> Conquistas(
        CancellationToken ct)
    {
        var resultado = await contas.MinhasConquistasAsync(Token(), ct);
        return resultado.MinhasConquistas is { } conquistas
            ? Ok(conquistas)
            : Erro(resultado);
    }

    // Sincroniza o estado local do aparelho com a conta, por
    // uniao: conquista guardada nunca sai. Devolve o estado
    // completo ja unido para o app adotar sem perder progresso.
    [HttpPut("conquistas")]
    [ProducesResponseType<MinhasConquistasDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<MinhasConquistasDto>>
        SincronizarConquistas(
            [FromBody] SincronizarConquistasRequest pedido,
            CancellationToken ct)
    {
        var resultado = await contas.SincronizarConquistasAsync(
            Token(), pedido, ct);
        return resultado.MinhasConquistas is { } conquistas
            ? Ok(conquistas)
            : Erro(resultado);
    }

    [HttpGet("favoritos")]
    [ProducesResponseType<FavoritosContaDto>(200)]
    [ProducesResponseType(401)]
    public async Task<ActionResult<FavoritosContaDto>> Favoritos(
        CancellationToken ct)
    {
        var resultado = await contas.FavoritosAsync(Token(), ct);
        return resultado.Favoritos is { } favoritos
            ? Ok(favoritos)
            : Erro(resultado);
    }

    // Conflito de versao devolve 409 com a lista atual no corpo, para
    // o app trocar a base e tentar de novo sem outra chamada.
    [HttpPut("favoritos")]
    [ProducesResponseType<FavoritosContaDto>(200)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(409)]
    public async Task<ActionResult<FavoritosContaDto>> SalvarFavoritos(
        [FromBody] SalvarFavoritosRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.SalvarFavoritosAsync(Token(), pedido, ct);
        if (resultado.ConflitoVersao && resultado.Favoritos is { } atual)
            return Conflict(new
            {
                erro = "versao_desatualizada",
                versao = atual.Versao,
                favoritos = atual.Favoritos,
            });
        return resultado.Favoritos is { } favoritos
            ? Ok(favoritos)
            : Erro(resultado);
    }

    [HttpPost("sair")]
    [ProducesResponseType(204)]
    [ProducesResponseType(401)]
    public async Task<IActionResult> Sair(CancellationToken ct) =>
        await contas.SairAsync(Token(), ct)
            ? NoContent()
            : Unauthorized(new { erro = "sessao_invalida" });

    // Apagar exige senha atual e codigo de recuperacao: celular
    // desbloqueado nao basta. Conta sem codigo recebe 409
    // codigo_necessario e precisa gerar um antes.
    [HttpDelete]
    [ProducesResponseType(204)]
    [ProducesResponseType(401)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    public async Task<IActionResult> Apagar(
        [FromBody] ApagarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.ApagarAsync(Token(), pedido, ct);
        return resultado.Erro is null && resultado.RetryAfterSegundos is null
            ? NoContent()
            : Erro(resultado);
    }

    private string? Token()
    {
        var cabecalho = Request.Headers.Authorization.ToString();
        return cabecalho.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
            ? cabecalho[7..].Trim()
            : null;
    }

    private ActionResult Erro(ResultadoConta resultado)
    {
        if (resultado.RetryAfterSegundos is { } espera)
        {
            Response.Headers.RetryAfter = espera.ToString();
            return StatusCode(StatusCodes.Status429TooManyRequests, new
            {
                erro = resultado.Erro ?? "limite_conta",
                retryAfterSeconds = espera,
            });
        }
        if (resultado.Erros is { Count: > 0 })
            return BadRequest(new { erros = resultado.Erros });
        return resultado.Erro switch
        {
            // Colisao de login ou de nome de exibicao: generico, sem
            // confirmar qual nome existe nem de que tipo ele e.
            "indisponivel" => Conflict(new { erro = resultado.Erro }),
            "codigo_necessario" => Conflict(new
            {
                erro = resultado.Erro,
                mensagem = "Gere um codigo de recuperacao antes de continuar.",
            }),
            "codigo_ja_existe" => Conflict(new
            {
                erro = resultado.Erro,
                mensagem = "A conta ja tem codigo de recuperacao. " +
                    "Um codigo novo e gerado ao trocar a senha ou ao recuperar a conta.",
            }),
            "credenciais_invalidas" or "sessao_invalida" or "senha_incorreta"
                or "recuperacao_invalida" or "codigo_invalido" =>
                Unauthorized(new { erro = resultado.Erro }),
            _ => BadRequest(new { erro = resultado.Erro ?? "pedido_invalido" }),
        };
    }
}
