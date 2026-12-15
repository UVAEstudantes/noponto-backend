using Microsoft.Extensions.Options;
using NoPonto.Application.DTOs.Avisos;

namespace NoPonto.Application.Avisos;

// Le a configuracao de versao e avisos e expoe apenas o que esta vigente.
public sealed class AvisosService(
    IOptions<AppVersaoOptions> versao,
    IOptions<List<AvisoOptions>> avisos,
    TimeProvider clock)
{
    public AppVersaoDto ObterVersao() => new(
        versao.Value.VersaoRecente.Trim(),
        versao.Value.VersaoMinimaSuportada.Trim(),
        versao.Value.UrlAtualizacao.Trim());

    public IReadOnlyList<AvisoDto> ListarAtivos() =>
        FiltrarAtivos(avisos.Value, clock.GetUtcNow())
            .Select(a => new AvisoDto(
                a.Id, a.Tipo, a.Titulo, a.Mensagem,
                string.IsNullOrWhiteSpace(a.Url) ? null : a.Url,
                a.Nivel, a.Inicio, a.Fim))
            .ToList();

    // Aviso vigente: dentro da janela [Inicio, Fim] e com id e titulo.
    public static IEnumerable<AvisoOptions> FiltrarAtivos(
        IEnumerable<AvisoOptions> avisos, DateTimeOffset agora) =>
        avisos.Where(a =>
            !string.IsNullOrWhiteSpace(a.Id) &&
            !string.IsNullOrWhiteSpace(a.Titulo) &&
            (a.Inicio is null || a.Inicio <= agora) &&
            (a.Fim is null || agora <= a.Fim));
}
