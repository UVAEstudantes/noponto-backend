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
    [HttpPost("criar")]
    [ProducesResponseType<SessaoContaDto>(201)]
    [ProducesResponseType(400)]
    [ProducesResponseType(409)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<SessaoContaDto>> Criar(
        [FromBody] CriarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.CriarAsync(pedido, ct);
        if (resultado.Sessao is { } sessao)
            return Created("/conta/eu", sessao);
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

    [HttpPost("entrar")]
    [ProducesResponseType<SessaoContaDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<SessaoContaDto>> Entrar(
        [FromBody] EntrarContaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.EntrarAsync(pedido, ct);
        return resultado.Sessao is { } sessao ? Ok(sessao) : Erro(resultado);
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

    // Gerar codigo novo com a senha atual; revoga o anterior. Conta
    // antiga ainda sem codigo gera o primeiro aqui.
    [HttpPost("codigo-recuperacao/regenerar")]
    [ProducesResponseType<CodigoRecuperacaoDto>(200)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<ActionResult<CodigoRecuperacaoDto>> RegenerarCodigo(
        [FromBody] RegenerarCodigoRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.RegenerarCodigoAsync(Token(), pedido, ct);
        return resultado.Codigo is { } codigo ? Ok(codigo) : Erro(resultado);
    }

    [HttpPost("trocar-senha")]
    [ProducesResponseType(204)]
    [ProducesResponseType(400)]
    [ProducesResponseType(401)]
    [ProducesResponseType(429)]
    public async Task<IActionResult> TrocarSenha(
        [FromBody] TrocarSenhaRequest pedido, CancellationToken ct)
    {
        var resultado = await contas.TrocarSenhaAsync(Token(), pedido, ct);
        return resultado.Erro is null && resultado.Erros is null &&
               resultado.RetryAfterSegundos is null
            ? NoContent()
            : Erro(resultado);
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
                mensagem = "Gere um codigo de recuperacao antes de apagar a conta.",
            }),
            "credenciais_invalidas" or "sessao_invalida" or "senha_incorreta"
                or "recuperacao_invalida" or "codigo_invalido" =>
                Unauthorized(new { erro = resultado.Erro }),
            _ => BadRequest(new { erro = resultado.Erro ?? "pedido_invalido" }),
        };
    }
}
