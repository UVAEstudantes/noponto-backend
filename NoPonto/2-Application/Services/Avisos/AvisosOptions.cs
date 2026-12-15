namespace NoPonto.Application.Avisos;

// Configuracao da versao do app, definida por variaveis de ambiente
// APPVERSAO__VERSAORECENTE, APPVERSAO__VERSAOMINIMASUPORTADA e
// APPVERSAO__URLATUALIZACAO. Vazios significam sem aviso de atualizacao.
public sealed class AppVersaoOptions
{
    public const string Section = "AppVersao";

    public string VersaoRecente { get; set; } = string.Empty;
    public string VersaoMinimaSuportada { get; set; } = string.Empty;
    public string UrlAtualizacao { get; set; } = string.Empty;
}

// Um aviso configurado na secao Avisos (lista). Nivel: informativo,
// importante ou obrigatorio. Inicio/Fim delimitam a janela de validade.
public sealed class AvisoOptions
{
    public const string Section = "Avisos";

    public string Id { get; set; } = string.Empty;
    public string Tipo { get; set; } = "novidade";
    public string Titulo { get; set; } = string.Empty;
    public string Mensagem { get; set; } = string.Empty;
    public string? Url { get; set; }
    public string Nivel { get; set; } = "informativo";
    public DateTimeOffset? Inicio { get; set; }
    public DateTimeOffset? Fim { get; set; }
}
