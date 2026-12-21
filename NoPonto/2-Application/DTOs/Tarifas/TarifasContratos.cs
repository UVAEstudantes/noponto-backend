using System.ComponentModel.DataAnnotations;

namespace NoPonto.Application.DTOs.Tarifas;

public sealed class TarifaValorRequest
{
    [Required]
    public decimal? Valor { get; set; }
}

public sealed class FormaPagamentoRequest
{
    [Required, StringLength(100)]
    public string Nome { get; set; } = null!;
    public string? Icone { get; set; }
    public string? Cor { get; set; }
}
public sealed record FormaPagamentoResposta(Guid Id, string Nome, string? Icone = null, string? Cor = null);
public sealed record TarifaResposta(decimal? Valor, string? Origem, string? Fonte, string Moeda = "BRL");
public sealed record TarifasResolvidasResposta(Guid ModalId, Guid? LinhaId,
    TarifaResposta Tarifa, IReadOnlyList<FormaPagamentoResposta> FormasPagamento);

// Leitura agregada da tela de tarifas do painel admin: modais com a tarifa
// padrao e as formas vinculadas, catalogo completo de formas e somente as
// linhas com excecao de tarifa ou vinculo proprio. Tarifa nula significa
// sem valor definido naquele escopo; linha sem excecao herda o modal.
public sealed record TarifaAdminResposta(decimal Valor, string Fonte, DateTime AtualizadoEmUtc);
public sealed record ModalTarifaAdminResposta(Guid Id, string Nome,
    TarifaAdminResposta? Tarifa, IReadOnlyList<FormaPagamentoResposta> FormasPagamento);
public sealed record LinhaTarifaAdminResposta(Guid Id, string Codigo, string Nome,
    Guid ModalId, string ModalNome,
    TarifaAdminResposta? Tarifa, IReadOnlyList<FormaPagamentoResposta> FormasPagamento);
public sealed record TarifasAdminResposta(
    IReadOnlyList<ModalTarifaAdminResposta> Modais,
    IReadOnlyList<FormaPagamentoResposta> FormasPagamento,
    IReadOnlyList<LinhaTarifaAdminResposta> Linhas);

// Busca de linhas para adicionar excecao de tarifa pelo painel.
public sealed record LinhaBuscaAdminResposta(Guid Id, string Codigo, string Nome,
    Guid ModalId, string ModalNome);

// Exclusao de forma do catalogo desvincula de modais e linhas antes.
public sealed record ExclusaoFormaPagamentoResposta(int VinculosRemovidos);
