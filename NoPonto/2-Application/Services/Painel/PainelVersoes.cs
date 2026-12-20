namespace NoPonto.Application.Painel;

// Versao vigente configurada e distribuicao de versoes entre aparelhos
// com push e reportes recebidos.
public sealed record PainelVersoesDto(
    DateTimeOffset GeradoEm, string VersaoRecente, string VersaoMinimaSuportada,
    string UrlAtualizacao,
    IReadOnlyList<ChaveTotalDto> PorVersaoAparelhos,
    IReadOnlyList<ChaveTotalDto> PorVersaoReportes);
