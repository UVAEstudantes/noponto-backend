using System.Text.Json;
using NoPonto.Application.DTOs.Tarifas;

namespace NoPonto.Application.DTOs.EstruturaAdmin;

// Contratos da area de estrutura do painel admin (linhas, itinerarios
// e paradas). Tudo sob /admin/estrutura; nenhum contrato publico muda.
// Fica fora de DTOs/Admin, que esta excluido da compilacao no csproj.

public sealed record ModalEstruturaAdminResposta(Guid ModalId, string Nome, int QtdLinhas);

public sealed record LinhaEstruturaAdminResposta(
    Guid LinhaId, string Codigo, string Nome, Guid ModalId, string Modal,
    string TipoRota, int QtdSentidos, int QtdPadroes, int QtdPadroesComVersaoAtual,
    int QtdParadasVersaoAtual, bool TemTarifaExcecao, bool TemFormasProprias)
{
    // Terminais derivados das ocorrencias das versoes atuais, como na
    // leitura estrutural publica. Nulos quando nao ha versao atual.
    public string? TerminalA { get; init; }
    public string? TerminalB { get; init; }
}

public sealed record PadraoEstruturaAdminResposta(
    Guid PadraoOperacionalId, string Chave, string TipoServico, string? NomePublico,
    Guid? VersaoAtualId, int? NumeroVersaoAtual, string? Topologia,
    double? ComprimentoMetros, int QtdParadas, int QtdVersoes,
    DateTimeOffset? PublicadoEmUtc, string? MetodoConstrucao)
{
    // Ativacao em teste vigente, quando houver; nulo fora de teste.
    public TestePadraoAdminResposta? Teste { get; init; }
}

// Ativacao em teste de uma versao do padrao: a versao em teste e a
// atual ate confirmar, recusar ou o prazo expirar sozinho.
public sealed record TestePadraoAdminResposta(
    Guid VersaoId, Guid? VersaoAnteriorId,
    DateTimeOffset IniciadoEmUtc, DateTimeOffset ExpiraEmUtc);

public sealed record SentidoEstruturaAdminResposta(
    Guid SentidoId, string Nome, IReadOnlyList<PadraoEstruturaAdminResposta> Padroes);

// Tarifa da linha no detalhe: excecao propria (nula quando herda) e o
// valor resolvido com a origem, no mesmo desenho da resolucao publica.
public sealed record TarifaLinhaEstruturaAdminResposta(
    TarifaAdminResposta? Excecao, decimal? ValorResolvido, string? OrigemResolvida,
    string? FonteResolvida, bool TemFormasProprias,
    IReadOnlyList<FormaPagamentoResposta> FormasProprias);

public sealed record LinhaDetalheEstruturaAdminResposta(
    Guid LinhaId, string Codigo, string Nome, Guid ModalId, string Modal,
    string TipoRota, string? Consorcio,
    IReadOnlyList<SentidoEstruturaAdminResposta> Sentidos,
    TarifaLinhaEstruturaAdminResposta Tarifa);

public sealed record VersaoResumoEstruturaAdminResposta(
    Guid VersaoId, int Numero, string Topologia, double ComprimentoMetros,
    int QtdParadas, string HashEstrutural, string MetodoConstrucao,
    string ResultadoValidacao, DateTimeOffset CriadoEmUtc,
    DateTimeOffset? PublicadoEmUtc, bool EhAtual);

public sealed record PadraoDetalheEstruturaAdminResposta(
    Guid PadraoOperacionalId, Guid SentidoId, string Sentido,
    Guid LinhaId, string CodigoLinha, string NomeLinha,
    Guid ModalId, string Modal, string Chave, string TipoServico,
    string? NomePublico, Guid? VersaoAtualId,
    IReadOnlyList<VersaoResumoEstruturaAdminResposta> Versoes)
{
    // Ativacao em teste vigente, quando houver; nulo fora de teste.
    // As escritas de teste devolvem este mesmo detalhe.
    public TestePadraoAdminResposta? Teste { get; init; }
}

// Geometria GeoJSON: type sempre "LineString" e coordinates como
// pares [longitude, latitude] com 7 casas decimais.
public sealed record GeometriaGeoJsonAdmin(string Type, IReadOnlyList<double[]> Coordinates);

public sealed record BoundsEstruturaAdminResposta(
    double MinLatitude, double MaxLatitude, double MinLongitude, double MaxLongitude);

public sealed record OcorrenciaEstruturaAdminResposta(
    Guid OcorrenciaId, int Ordem, Guid ParadaId, string Codigo, string Nome,
    double Latitude, double Longitude, double PosicaoTracado,
    double DistanciaAcumuladaMetros, double DistanciaDaLinhaMetros,
    string TipoLocal, string? Plataforma);

public sealed record VersaoDetalheEstruturaAdminResposta(
    Guid VersaoId, Guid PadraoOperacionalId, Guid SentidoId, string Sentido,
    Guid LinhaId, string CodigoLinha, string NomeLinha,
    int Numero, string Topologia, double ComprimentoMetros,
    string HashEstrutural, string MetodoConstrucao, string ResultadoValidacao,
    DateTimeOffset CriadoEmUtc, DateTimeOffset? PublicadoEmUtc, bool EhAtual,
    string Modo, GeometriaGeoJsonAdmin Geometria, int TotalVertices,
    int VerticesOriginais, BoundsEstruturaAdminResposta Bounds,
    IReadOnlyList<OcorrenciaEstruturaAdminResposta> Ocorrencias);

public sealed record ParadaEstruturaAdminResposta(
    Guid ParadaId, string Codigo, string Nome, double Latitude, double Longitude,
    Guid? ModalId, string? Modal, string TipoLocal, Guid? ParadaPaiId,
    string? Plataforma, bool Ativo, int QtdPadroesAtuais);

public sealed record ParadaProximaEstruturaAdminResposta(
    Guid ParadaId, string Codigo, string Nome, double Latitude, double Longitude,
    Guid? ModalId, string TipoLocal, string? Plataforma, bool Ativo,
    double DistanciaMetros);

// Impacto de uma parada: padroes na versao atual que a usam. E a lista
// que a tela mostra antes de mover o pino.
public sealed record UsoParadaEstruturaAdminResposta(
    Guid LinhaId, string CodigoLinha, string NomeLinha, Guid ModalId, string Modal,
    Guid SentidoId, string Sentido, Guid PadraoOperacionalId, string ChavePadrao,
    string TipoServico, Guid VersaoAtualId, int QtdOcorrencias);

public sealed record ParadaDetalheEstruturaAdminResposta(
    Guid ParadaId, string Codigo, string Nome, double Latitude, double Longitude,
    Guid? ModalId, string? Modal, string TipoLocal, Guid? ParadaPaiId,
    string? Plataforma, bool Ativo,
    IReadOnlyList<UsoParadaEstruturaAdminResposta> Impacto);

public sealed class MoverParadaAdminRequest
{
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public string? Justificativa { get; set; }
    public bool ConfirmarDistanciaGrande { get; set; }
}

public sealed record MoverParadaAdminResposta(
    Guid ParadaId, string Codigo, string Nome,
    double LatitudeAnterior, double LongitudeAnterior,
    double Latitude, double Longitude, double DistanciaMovidaMetros,
    IReadOnlyList<UsoParadaEstruturaAdminResposta> Impacto);

// Nova versao de padrao. Geometria e ocorrencias sao opcionais: o que
// nao vier e copiado da versao base. versaoBaseId e o CAS: precisa ser
// a versao atual do padrao no momento da escrita, senao 409.
public sealed class NovaVersaoPadraoAdminRequest
{
    public Guid? VersaoBaseId { get; set; }
    public GeometriaGeoJsonAdmin? Geometria { get; set; }
    public IReadOnlyList<Guid>? OcorrenciasParadaIds { get; set; }
    public string? Topologia { get; set; }
    public string? Justificativa { get; set; }
    public bool Publicar { get; set; }
}

public sealed record DiffOcorrenciasAdminResposta(
    IReadOnlyList<Guid> Incluir, IReadOnlyList<Guid> Excluir,
    IReadOnlyList<Guid> Mover, int Mantidas);

public sealed record NovaVersaoPadraoAdminResposta(
    Guid PadraoOperacionalId, Guid VersaoId, int Numero, bool Reutilizada,
    bool Publicada, string ResultadoValidacao, string HashEstrutural,
    double ComprimentoMetros, int QtdParadas,
    DiffOcorrenciasAdminResposta Diff, IReadOnlyList<string> Avisos);

public sealed class PublicarVersaoPadraoAdminRequest
{
    public Guid? VersaoEsperadaId { get; set; }
    public string? Justificativa { get; set; }
}

public sealed record PublicarVersaoPadraoAdminResposta(
    Guid PadraoOperacionalId, Guid VersaoAtualId, int Numero,
    Guid? VersaoAnteriorId, DiffOcorrenciasAdminResposta Diff,
    IReadOnlyList<string> Avisos);

// Ativa uma versao em teste por tempo limitado (padrao 10 minutos,
// de 1 a 60). versaoEsperadaId e o CAS sobre a versao atual. Sem
// confirmacao no prazo, a atual volta sozinha para a anterior.
public sealed class AtivarTesteVersaoPadraoAdminRequest
{
    public Guid? VersaoEsperadaId { get; set; }
    public string? Justificativa { get; set; }
    public int? DuracaoMinutos { get; set; }
}

// Confirmar ou recusar o teste vigente do padrao.
public sealed class DecisaoTestePadraoAdminRequest
{
    public string? Justificativa { get; set; }
}

public sealed record AuditoriaEstruturaAdminResposta(
    Guid Id, DateTimeOffset CriadoEmUtc, string Ator, string Acao,
    string EntidadeTipo, Guid EntidadeId, Guid? LinhaId,
    Guid? PadraoOperacionalId, Guid? PadraoVersaoAnteriorId,
    Guid? PadraoVersaoNovaId, Guid? ParadaId,
    JsonElement? Antes, JsonElement? Depois, string? Justificativa);
