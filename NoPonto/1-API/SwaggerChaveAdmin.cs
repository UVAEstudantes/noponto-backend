using Microsoft.OpenApi.Models;
using NoPonto.API.Middlewares;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace NoPonto.API;

// Marca no Swagger as operacoes que exigem a chave de admin, para o botao
// Authorize enviar o header X-Admin-Key nelas.
internal sealed class SwaggerChaveAdminFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var metodo = context.ApiDescription.HttpMethod ?? string.Empty;
        var rota = "/" + (context.ApiDescription.RelativePath ?? string.Empty);
        if (string.Equals(rota.TrimEnd('/'), "/admin/login", StringComparison.OrdinalIgnoreCase))
            return;
        if (!RotasAdministrativas.ExigeChaveAdmin(metodo, rota))
            return;

        operation.Security =
        [
            new OpenApiSecurityRequirement
            {
                [new OpenApiSecurityScheme
                {
                    Reference = new OpenApiReference
                    {
                        Type = ReferenceType.SecurityScheme,
                        Id = "ChaveAdmin",
                    },
                }] = [],
            },
        ];
    }
}
