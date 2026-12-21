using System.IO.Compression;
using Microsoft.AspNetCore.ResponseCompression;
namespace NoPonto.API.Configuration;

public static class CompressaoHttpPublica
{
    public static IServiceCollection AdicionarCompressaoPublica(this IServiceCollection services)
    {
        services.AddResponseCompression(options => {
            options.EnableForHttps = true;
            options.MimeTypes = ["application/json"];
            options.Providers.Add<GzipCompressionProvider>();
        });
        services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
        return services;
    }
    // Rotas publicas grandes e a leitura de estrutura do painel, cuja
    // geometria de versao e o payload pesado do admin. Escrita e
    // sessao continuam sem compressao.
    internal static bool DeveComprimir(string metodo, PathString caminho) =>
        metodo == "GET"
        && (caminho.StartsWithSegments("/padroes-versoes")
            || caminho.StartsWithSegments("/paradas")
            || caminho.StartsWithSegments("/admin/estrutura"));

    public static IApplicationBuilder UsarCompressaoPublica(this IApplicationBuilder app) =>
        app.UseWhen(context => DeveComprimir(context.Request.Method, context.Request.Path),
            pipeline => pipeline.UseResponseCompression());
}
