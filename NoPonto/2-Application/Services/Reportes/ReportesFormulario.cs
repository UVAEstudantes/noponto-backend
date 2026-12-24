using System.Text;
using System.Text.Json;
using NoPonto.Application.DTOs.Reportes;

namespace NoPonto.Application.Reportes;

// Formulario guiado e pacote de diagnostico: valores fechados, tetos e a
// montagem do jsonb guardado. O servidor nunca persiste o JSON cru do
// cliente: monta um objeto novo so com campo conhecido e validado.
public static class ReportesFormulario
{
    public static readonly string[] CategoriasValidas =
    [
        "horario_eta", "veiculo_nao_passou", "parada_linha_errada",
        "tarifa_pagamento", "radar_notificacao", "mapa", "travou_fechou",
        "linha_faltando", "parada_faltando", "informacao_errada",
        "duvida_uso", "melhoria", "nova_funcao", "outro",
    ];
    public static readonly string[] QuandoValidos = ["agora", "hoje", "outro_dia"];
    public static readonly string[] FrequenciasValidas = ["uma_vez", "as_vezes", "sempre"];
    public static readonly string[] ImpactosValidos = ["impede", "atrapalha", "detalhe"];
    public static readonly string[] PrioridadesValidas = ["baixa", "media", "alta"];
    public static readonly string[] ModaisValidos =
        ["onibus", "brt", "vlt", "metro", "trem", "barca", "van", "outro"];
    public static readonly string[] CategoriasLogValidas =
    [
        "navegacao", "acao", "api", "signalr", "radar", "push", "ota",
        "erro", "app", "outro",
    ];

    // Tetos do pacote: diagnostico inteiro cabe em 32 KB de jsonb.
    public const int MaxDiagnosticoBytes = 32 * 1024;
    public const int MaxItensLog = 200;
    public const int MaxMensagemLog = 300;
    public const int MaxTags = 10;
    public const int MaxTag = 40;

    private static readonly string[] FontesValidas =
        ["onibus", "brt", "vlt", "metro", "trem", "barca", "gtfs", "its", "geral"];

    public static bool CategoriaValida(string? valor) => NaLista(valor, CategoriasValidas);
    public static bool QuandoValido(string? valor) => NaLista(valor, QuandoValidos);
    public static bool FrequenciaValida(string? valor) => NaLista(valor, FrequenciasValidas);
    public static bool ImpactoValido(string? valor) => NaLista(valor, ImpactosValidos);
    public static bool PrioridadeValida(string? valor) => NaLista(valor, PrioridadesValidas);
    public static bool ModalValido(string? valor) => NaLista(valor, ModaisValidos);

    private static bool NaLista(string? valor, string[] lista) =>
        valor is not null && lista.Contains(valor.Trim().ToLowerInvariant());

    public static string? Normalizar(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : valor.Trim().ToLowerInvariant();

    // Titulo gerado quando o app nao manda: categoria (ou tipo) mais a
    // linha do contexto, quando houver. Cabe no teto de 120 do titulo.
    public static string GerarTitulo(
        string tipo, string? categoria, ContextoEstruturadoDto? contexto)
    {
        var rotulo = RotuloCategoria(categoria) ?? RotuloTipo(tipo);
        var linha = Limpar(contexto?.LinhaCodigo);
        var titulo = linha is null ? rotulo : $"{rotulo} — linha {linha}";
        return titulo.Length <= 120 ? titulo : titulo[..120].TrimEnd();
    }

    public static string? RotuloCategoria(string? categoria) =>
        Normalizar(categoria) switch
        {
            "horario_eta" => "Horário/ETA errado",
            "veiculo_nao_passou" => "Veículo não passou",
            "parada_linha_errada" => "Parada ou linha errada",
            "tarifa_pagamento" => "Tarifa ou pagamento",
            "radar_notificacao" => "Radar ou notificação",
            "mapa" => "Problema no mapa",
            "travou_fechou" => "App travou ou fechou",
            "linha_faltando" => "Linha faltando",
            "parada_faltando" => "Parada faltando",
            "informacao_errada" => "Informação errada",
            "duvida_uso" => "Dúvida de uso",
            "melhoria" => "Sugestão de melhoria",
            "nova_funcao" => "Pedido de nova função",
            "outro" => "Outro reporte",
            _ => null,
        };

    public static string RotuloTipo(string tipo) => Normalizar(tipo) switch
    {
        "sugestao" => "Sugestão",
        "pergunta" => "Pergunta",
        "linha_faltando" => "Linha faltando",
        "outro" => "Reporte",
        _ => "Problema",
    };

    // Resumo curto do contexto estruturado para a coluna de texto, a busca
    // do admin e o aviso no Discord: "onibus linha 838 parada X ida".
    public static string? ResumoContexto(ContextoEstruturadoDto? contexto)
    {
        if (contexto is null)
            return null;
        var partes = new List<string>();
        if (Normalizar(contexto.Modal) is { } modal)
            partes.Add(modal);
        if (Limpar(contexto.LinhaCodigo) is { } linha)
            partes.Add($"linha {linha}");
        if (Limpar(contexto.ParadaNome) is { } parada)
            partes.Add($"parada {parada}");
        if (Limpar(contexto.Sentido) is { } sentido)
            partes.Add(sentido);
        if (partes.Count == 0 && Limpar(contexto.Origem) is { } origem)
            partes.Add(origem);
        if (partes.Count == 0)
            return null;
        var resumo = string.Join(" ", partes);
        return resumo.Length <= 500 ? resumo : resumo[..500].TrimEnd();
    }

    // jsonb do contexto estruturado, so com campo preenchido. Nulo quando
    // o app nao mandou contexto nenhum.
    public static string? MontarContextoJson(ContextoEstruturadoDto? contexto)
    {
        if (contexto is null)
            return null;
        var campos = new Dictionary<string, object?>();
        Adicionar(campos, "origem", Limpar(contexto.Origem));
        Adicionar(campos, "modal", Normalizar(contexto.Modal));
        Adicionar(campos, "linhaCodigo", Limpar(contexto.LinhaCodigo));
        Adicionar(campos, "linhaNome", Limpar(contexto.LinhaNome));
        Adicionar(campos, "paradaId", Limpar(contexto.ParadaId));
        Adicionar(campos, "paradaNome", Limpar(contexto.ParadaNome));
        Adicionar(campos, "sentido", Limpar(contexto.Sentido));
        return campos.Count == 0 ? null : JsonSerializer.Serialize(campos);
    }

    // jsonb do diagnostico versao 2, montado campo a campo. Log entra com
    // categoria fechada (desconhecida vira "outro") e mensagem cortada;
    // fontes so com chave conhecida e valor curto.
    public static string? MontarDiagnosticoJson(DiagnosticoDto? diagnostico)
    {
        if (diagnostico is null)
            return null;
        var campos = new Dictionary<string, object?> { ["versao"] = 2 };
        Adicionar(campos, "runtimeVersion", Limpar(diagnostico.RuntimeVersion));
        Adicionar(campos, "canalOta", Limpar(diagnostico.CanalOta));
        Adicionar(campos, "updateIdOta", Limpar(diagnostico.UpdateIdOta));
        Adicionar(campos, "buildNativo", Limpar(diagnostico.BuildNativo));
        Adicionar(campos, "fabricante", Limpar(diagnostico.Fabricante));
        if (diagnostico.ApiAndroid is { } api)
            campos["apiAndroid"] = api;
        Adicionar(campos, "permissaoLocalizacao",
            Normalizar(diagnostico.PermissaoLocalizacao));
        if (SanitizarFontes(diagnostico.Fontes) is { } fontes)
            campos["fontes"] = fontes;
        if (diagnostico.Log is { Count: > 0 } log)
        {
            campos["log"] = log.Take(MaxItensLog).Select(item =>
            {
                var entrada = new Dictionary<string, object?>();
                if (item.Em is { } em)
                    entrada["em"] = em.ToString("o");
                entrada["categoria"] = CategoriasLogValidas.Contains(
                    Normalizar(item.Categoria) ?? "")
                    ? Normalizar(item.Categoria)
                    : "outro";
                entrada["mensagem"] = Cortar(Limpar(item.Mensagem) ?? "", MaxMensagemLog);
                return entrada;
            }).ToList();
        }
        // So a versao, sem nenhum dado: nao vale guardar pacote vazio.
        return campos.Count <= 1 ? null : JsonSerializer.Serialize(campos);
    }

    public static int TamanhoBytes(string? json) =>
        json is null ? 0 : Encoding.UTF8.GetByteCount(json);

    // Fontes aceita objeto {onibus: "ok", brt: true} ou lista de nomes
    // ["onibus","brt"]; qualquer outra forma e descartada, nao rejeitada.
    private static object? SanitizarFontes(JsonElement? fontes)
    {
        if (fontes is not { } elemento)
            return null;
        if (elemento.ValueKind == JsonValueKind.Object)
        {
            var resultado = new Dictionary<string, object?>();
            foreach (var propriedade in elemento.EnumerateObject())
            {
                var chave = propriedade.Name.Trim().ToLowerInvariant();
                if (!FontesValidas.Contains(chave))
                    continue;
                resultado[chave] = propriedade.Value.ValueKind switch
                {
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.String => Cortar(
                        propriedade.Value.GetString()?.Trim() ?? "", 40),
                    _ => null,
                };
                if (resultado[chave] is null)
                    resultado.Remove(chave);
            }
            return resultado.Count == 0 ? null : resultado;
        }
        if (elemento.ValueKind == JsonValueKind.Array)
        {
            var resultado = elemento.EnumerateArray()
                .Where(item => item.ValueKind == JsonValueKind.String)
                .Select(item => item.GetString()?.Trim().ToLowerInvariant())
                .Where(nome => nome is not null && FontesValidas.Contains(nome))
                .Distinct()
                .Cast<object?>()
                .ToList();
            return resultado.Count == 0 ? null : resultado;
        }
        return null;
    }

    // Tags da triagem: minusculas, sem repetida, teto de quantidade e
    // tamanho. Devolve as tags limpas e os erros, se houver.
    public static (IReadOnlyList<string> Tags, IReadOnlyList<string> Erros)
        NormalizarTags(IReadOnlyList<string>? tags)
    {
        if (tags is null)
            return ([], []);
        var limpas = tags
            .Select(tag => tag?.Trim().ToLowerInvariant())
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag!)
            .Distinct()
            .ToList();
        var erros = new List<string>();
        if (limpas.Count > MaxTags)
            erros.Add($"Tags deve ter no maximo {MaxTags} itens.");
        if (limpas.Any(tag => tag.Length > MaxTag))
            erros.Add($"Cada tag deve ter no maximo {MaxTag} caracteres.");
        return (limpas, erros);
    }

    public static string? MontarTagsJson(IReadOnlyList<string> tags) =>
        tags.Count == 0 ? null : JsonSerializer.Serialize(tags);

    public static IReadOnlyList<string> LerTags(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<string>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    // Identidade da build guardada no diagnostico, para estatistica por
    // versao/OTA e para o aviso no Discord.
    public static (string? RuntimeVersion, string? CanalOta, string? UpdateIdOta)
        ResumoDiagnostico(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return (null, null, null);
        try
        {
            using var documento = JsonDocument.Parse(json);
            var raiz = documento.RootElement;
            return (Texto(raiz, "runtimeVersion"), Texto(raiz, "canalOta"),
                Texto(raiz, "updateIdOta"));
        }
        catch (JsonException)
        {
            return (null, null, null);
        }
    }

    private static string? Texto(JsonElement raiz, string campo) =>
        raiz.ValueKind == JsonValueKind.Object
        && raiz.TryGetProperty(campo, out var valor)
        && valor.ValueKind == JsonValueKind.String
            ? Limpar(valor.GetString())
            : null;

    public static JsonElement? LerJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
            return null;
        try
        {
            using var documento = JsonDocument.Parse(json);
            return documento.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void Adicionar(
        Dictionary<string, object?> campos, string nome, string? valor)
    {
        if (valor is not null)
            campos[nome] = valor;
    }

    private static string? Limpar(string? valor) =>
        string.IsNullOrWhiteSpace(valor) ? null : valor.Trim();

    private static string Cortar(string texto, int limite) =>
        texto.Length <= limite ? texto : texto[..limite].TrimEnd();
}
