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

// Leitura agregada leve da tela de tarifas do painel admin: modais com a
// tarifa padrao e as formas vinculadas, catalogo completo de formas e o
// total de excecoes. As linhas com excecao ou vinculo proprio vem da lista
// paginada de GET /admin/tarifas/excecoes, nao daqui: o agregado nao carrega
// a rede inteira de excecoes a cada leitura. Tarifa nula significa sem
// valor definido naquele escopo; linha sem excecao herda o modal.
public sealed record TarifaAdminResposta(decimal Valor, string Fonte, DateTime AtualizadoEmUtc);
public sealed record ModalTarifaAdminResposta(Guid Id, string Nome,
    TarifaAdminResposta? Tarifa, IReadOnlyList<FormaPagamentoResposta> FormasPagamento);
public sealed record TarifasAdminResposta(
    IReadOnlyList<ModalTarifaAdminResposta> Modais,
    IReadOnlyList<FormaPagamentoResposta> FormasPagamento,
    int TotalExcecoes);

// Busca de linhas para adicionar excecao de tarifa pelo painel.
// TemExcecao avisa que a linha ja tem tarifa propria, para a tela nao
// sobrescrever uma excecao existente sem perceber.
public sealed record LinhaBuscaAdminResposta(Guid Id, string Codigo, string Nome,
    Guid ModalId, string ModalNome, bool TemExcecao);

// Exclusao de forma do catalogo desvincula de modais e linhas antes.
public sealed record ExclusaoFormaPagamentoResposta(int VinculosRemovidos);

// Vinculo em lote das linhas selecionadas nas excecoes do painel com as
// formas escolhidas: vincular=true cria os vinculos que faltam,
// vincular=false remove os existentes. Duplicados sao deduplicados.
// Linhas e o total de linhas distintas pedidas, Alterados os vinculos
// criados ou removidos e JaEstavam os pares que ja estavam no estado
// pedido. Repetir a mesma chamada e idempotente.
public sealed class VinculoLoteRequest
{
    [Required]
    public List<Guid>? LinhaIds { get; set; }
    [Required]
    public List<Guid>? FormaPagamentoIds { get; set; }
    [Required]
    public bool? Vincular { get; set; }
}
public sealed record VinculoLoteResposta(int Linhas, int Alterados, int JaEstavam);

// Catalogo de icones aceitos nas formas de pagamento, para a tela do
// painel montar o seletor sem duplicar a lista do backend.
public sealed record IconesTarifaAdminResposta(IReadOnlyList<string> Icones);

// Linha com excecao de tarifa ou vinculo proprio de formas na lista
// paginada do painel, com as formas vinculadas da linha. Valor, fonte e
// timestamps nulos significam linha so com formas proprias, herdando a
// tarifa do modal; ela precisa aparecer aqui para o vinculo poder ser
// gerenciado, ja que o agregado nao traz mais as linhas.
public sealed record ExcecaoTarifaAdminResposta(
    Guid? TarifaId, Guid LinhaId, string Codigo, string Nome,
    Guid ModalId, string Modal, decimal? Valor, string? Fonte,
    DateTime? CriadoEmUtc, DateTime? AtualizadoEmUtc, bool TemFormasProprias,
    IReadOnlyList<FormaPagamentoResposta> FormasPagamento);
