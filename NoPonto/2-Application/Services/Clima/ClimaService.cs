using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Configuration;
using NoPonto.Application.DTOs.Clima;

namespace NoPonto.Application.Clima;

// Clima atual e das proximas horas via Open-Meteo, sem chave.
// O backend e o unico a chamar a fonte: cache por regiao
// (grade de 0,01 grau, ~1 km) valido pela hora corrente, teto
// de regioes guardadas e cooldown apos falha, no mesmo desenho
// da caminhada real via OSRM. Servidor fraco e fonte gratuita
// nao aguentam chamada por aparelho nem por pedido repetido.
//
// Configuracao por ambiente, sem segredo:
//   Clima__Habilitado=true|false (padrao true; false e o
//     rollback, responde disponivel=false sem chamar a fonte)
//   Clima__BaseUrl=https://api.open-meteo.com (padrao)
// Timeout curto no cliente HTTP registrado no Program.cs.
// Fonte fora com cache de ate 6 h devolve o cache marcado
// desatualizado; sem cache devolve disponivel=false. Nada aqui
// quebra a tela que consome.
public sealed class ClimaService(
    IHttpClientFactory httpFactory, IConfiguration configuracao,
    TimeProvider? relogio = null)
{
    internal const string NomeClienteHttp = "open-meteo-clima";

    // Area atendida: regiao metropolitana do Rio e Costa Verde
    // (barcas), com folga. Fora disso o endpoint nao vira proxy
    // de clima generico nem gasta cache com coordenada absurda.
    internal const double LatitudeMinima = -23.6;
    internal const double LatitudeMaxima = -22.2;
    internal const double LongitudeMinima = -45.0;
    internal const double LongitudeMaxima = -42.5;

    private static readonly TimeSpan CooldownFalha =
        TimeSpan.FromSeconds(60);
    private static readonly TimeSpan CacheVelhoAproveitavel =
        TimeSpan.FromHours(6);
    private const int CacheTetoRegioes = 512;
    private const int HorasNaResposta = 12;

    private sealed record EntradaCache(
        ClimaResposta Resposta, DateTimeOffset BuscadoEm);

    private static readonly ConcurrentDictionary<string, EntradaCache>
        Cache = new();
    // Uma busca por vez na fonte: pedido simultaneo da mesma
    // regiao espera e reaproveita, regiao diferente espera no
    // maximo o timeout curto do cliente.
    private static readonly SemaphoreSlim TravaBusca = new(1, 1);
    private static DateTimeOffset _cooldownAte = DateTimeOffset.MinValue;

    private readonly TimeProvider _relogio = relogio ?? TimeProvider.System;

    public bool Habilitado =>
        !bool.TryParse(configuracao["Clima:Habilitado"], out var ligado)
        || ligado;

    private string BaseUrl =>
        (configuracao["Clima:BaseUrl"] is { Length: > 0 } url
            ? url : "https://api.open-meteo.com").TrimEnd('/');

    internal static bool DentroDaArea(double latitude, double longitude) =>
        double.IsFinite(latitude) && double.IsFinite(longitude)
        && latitude is >= LatitudeMinima and <= LatitudeMaxima
        && longitude is >= LongitudeMinima and <= LongitudeMaxima;

    // Centro da regiao do cache: grade de 0,01 grau.
    internal static (double Latitude, double Longitude) Regiao(
        double latitude, double longitude) =>
        (Math.Round(latitude, 2, MidpointRounding.AwayFromZero),
         Math.Round(longitude, 2, MidpointRounding.AwayFromZero));

    public async Task<ClimaResposta> ObterAsync(
        double latitude, double longitude, CancellationToken ct)
    {
        var regiao = Regiao(latitude, longitude);
        var chave = string.Create(CultureInfo.InvariantCulture,
            $"{regiao.Latitude:F2},{regiao.Longitude:F2}");
        var agora = _relogio.GetUtcNow();

        if (Cache.TryGetValue(chave, out var emCache)
            && MesmaHora(emCache.BuscadoEm, agora))
            return emCache.Resposta;
        if (!Habilitado || agora < _cooldownAte)
            return Fallback(chave, regiao, agora);

        await TravaBusca.WaitAsync(ct);
        try
        {
            agora = _relogio.GetUtcNow();
            if (Cache.TryGetValue(chave, out emCache)
                && MesmaHora(emCache.BuscadoEm, agora))
                return emCache.Resposta;
            if (agora < _cooldownAte)
                return Fallback(chave, regiao, agora);

            var resposta = await BuscarAsync(regiao, ct);
            if (Cache.Count > CacheTetoRegioes) Cache.Clear();
            Cache[chave] = new EntradaCache(resposta, agora);
            return resposta;
        }
        catch (Exception ex) when (ex is HttpRequestException
            or TaskCanceledException or JsonException
            or InvalidOperationException or KeyNotFoundException
            or FormatException)
        {
            // Fonte fora, lenta ou respondendo lixo: cooldown e
            // cache velho ou indisponivel, sem quebrar a tela. O
            // cancelamento de quem chamou continua subindo.
            if (ct.IsCancellationRequested) throw;
            _cooldownAte = _relogio.GetUtcNow() + CooldownFalha;
            return Fallback(chave, regiao, _relogio.GetUtcNow());
        }
        finally { TravaBusca.Release(); }
    }

    // Cache da hora corrente dispensa a fonte; virada de hora
    // busca de novo, que e o ritmo em que a previsao muda.
    private static bool MesmaHora(DateTimeOffset buscado, DateTimeOffset agora)
    {
        var fuso = TimeSpan.FromHours(-3);
        var b = buscado.ToOffset(fuso);
        var a = agora.ToOffset(fuso);
        return b.Date == a.Date && b.Hour == a.Hour;
    }

    private static ClimaResposta Fallback(
        string chave, (double Latitude, double Longitude) regiao,
        DateTimeOffset agora)
    {
        if (Cache.TryGetValue(chave, out var emCache)
            && agora - emCache.BuscadoEm <= CacheVelhoAproveitavel)
        {
            // Copia rasa: o objeto do cache nao pode ganhar a
            // marca de desatualizado para os proximos pedidos.
            return new ClimaResposta
            {
                Disponivel = true,
                Fonte = emCache.Resposta.Fonte,
                AtualizadoEm = emCache.Resposta.AtualizadoEm,
                Desatualizado = true,
                Latitude = emCache.Resposta.Latitude,
                Longitude = emCache.Resposta.Longitude,
                Atual = emCache.Resposta.Atual,
                ProximasHoras = emCache.Resposta.ProximasHoras,
                ResumoProximas6Horas =
                    emCache.Resposta.ResumoProximas6Horas
            };
        }
        return new ClimaResposta
        {
            Disponivel = false,
            Latitude = regiao.Latitude,
            Longitude = regiao.Longitude
        };
    }

    private async Task<ClimaResposta> BuscarAsync(
        (double Latitude, double Longitude) regiao, CancellationToken ct)
    {
        var url = string.Create(CultureInfo.InvariantCulture,
            $"{BaseUrl}/v1/forecast?latitude={regiao.Latitude:F2}&longitude={regiao.Longitude:F2}&current=temperature_2m,relative_humidity_2m,apparent_temperature,is_day,precipitation,rain,weather_code,wind_speed_10m,wind_gusts_10m&hourly=temperature_2m,apparent_temperature,precipitation_probability,precipitation,weather_code,uv_index,wind_speed_10m&forecast_days=2&timezone=America%2FSao_Paulo");
        var cliente = httpFactory.CreateClient(NomeClienteHttp);
        using var respostaHttp = await cliente.GetAsync(url, ct);
        respostaHttp.EnsureSuccessStatusCode();
        using var documento = JsonDocument.Parse(
            await respostaHttp.Content.ReadAsStringAsync(ct));
        return Interpretar(documento.RootElement, regiao,
            _relogio.GetUtcNow());
    }

    internal static ClimaResposta Interpretar(
        JsonElement raiz, (double Latitude, double Longitude) regiao,
        DateTimeOffset buscadoEm)
    {
        var deslocamento = raiz.TryGetProperty("utc_offset_seconds",
                out var offset)
            && offset.ValueKind == JsonValueKind.Number
            ? TimeSpan.FromSeconds(offset.GetDouble())
            : TimeSpan.FromHours(-3);
        var atual = raiz.GetProperty("current");
        var horarioAtual = LerHorario(atual.GetProperty("time"),
            deslocamento);
        var codigoAtual = Inteiro(atual, "weather_code") ?? 0;

        var horas = LerHoras(raiz, deslocamento, horarioAtual);
        var dtoAtual = new ClimaAtualDto
        {
            Horario = horarioAtual,
            TemperaturaC = Numero(atual, "temperature_2m") ?? 0,
            SensacaoC = Numero(atual, "apparent_temperature") ?? 0,
            UmidadePercentual = Inteiro(atual, "relative_humidity_2m"),
            PrecipitacaoMm = Numero(atual, "precipitation") ?? 0,
            ChuvaMm = Numero(atual, "rain") ?? 0,
            CodigoTempo = codigoAtual,
            Descricao = Descricao(codigoAtual),
            EhDia = (Inteiro(atual, "is_day") ?? 1) == 1,
            VentoKmh = Numero(atual, "wind_speed_10m") ?? 0,
            RajadaKmh = Numero(atual, "wind_gusts_10m"),
            Uv = horas.Count > 0 ? horas[0].Uv : null
        };

        return new ClimaResposta
        {
            Disponivel = true,
            AtualizadoEm = buscadoEm.ToOffset(deslocamento),
            Latitude = regiao.Latitude,
            Longitude = regiao.Longitude,
            Atual = dtoAtual,
            ProximasHoras = horas,
            ResumoProximas6Horas = Resumir(horas.Take(6).ToList())
        };
    }

    // Da hora corrente em diante, no maximo HorasNaResposta. A
    // serie horaria comeca a meia-noite do dia; hora passada nao
    // entra no alerta.
    private static List<ClimaHoraDto> LerHoras(
        JsonElement raiz, TimeSpan deslocamento,
        DateTimeOffset horarioAtual)
    {
        var horas = new List<ClimaHoraDto>();
        if (!raiz.TryGetProperty("hourly", out var horaria)
            || !horaria.TryGetProperty("time", out var tempos))
            return horas;
        var inicioHora = new DateTimeOffset(
            horarioAtual.Year, horarioAtual.Month, horarioAtual.Day,
            horarioAtual.Hour, 0, 0, horarioAtual.Offset);
        var total = tempos.GetArrayLength();
        for (var i = 0; i < total && horas.Count < HorasNaResposta; i++)
        {
            var horario = LerHorario(tempos[i], deslocamento);
            if (horario < inicioHora) continue;
            var codigo = InteiroNaSerie(horaria, "weather_code", i) ?? 0;
            horas.Add(new ClimaHoraDto
            {
                Horario = horario,
                TemperaturaC =
                    NumeroNaSerie(horaria, "temperature_2m", i) ?? 0,
                SensacaoC =
                    NumeroNaSerie(horaria, "apparent_temperature", i) ?? 0,
                ProbabilidadeChuvaPercentual = InteiroNaSerie(
                    horaria, "precipitation_probability", i),
                PrecipitacaoMm =
                    NumeroNaSerie(horaria, "precipitation", i) ?? 0,
                CodigoTempo = codigo,
                Descricao = Descricao(codigo),
                Uv = NumeroNaSerie(horaria, "uv_index", i),
                VentoKmh =
                    NumeroNaSerie(horaria, "wind_speed_10m", i) ?? 0
            });
        }
        return horas;
    }

    private static ClimaResumoDto? Resumir(List<ClimaHoraDto> horas)
    {
        if (horas.Count == 0) return null;
        var probabilidades = horas
            .Select(h => h.ProbabilidadeChuvaPercentual)
            .OfType<int>().ToList();
        var uvs = horas.Select(h => h.Uv).OfType<double>().ToList();
        return new ClimaResumoDto
        {
            MaiorProbabilidadeChuvaPercentual =
                probabilidades.Count > 0 ? probabilidades.Max() : null,
            PrecipitacaoPrevistaMm =
                Math.Round(horas.Sum(h => h.PrecipitacaoMm), 2),
            UvMaximo = uvs.Count > 0 ? uvs.Max() : null,
            TemperaturaMaximaC = horas.Max(h => h.TemperaturaC),
            SensacaoMaximaC = horas.Max(h => h.SensacaoC)
        };
    }

    // Codigos WMO que o Open-Meteo entrega, em portugues direto
    // para a tela nao traduzir codigo.
    internal static string Descricao(int codigo) => codigo switch
    {
        0 => "Céu limpo",
        1 => "Predominantemente limpo",
        2 => "Parcialmente nublado",
        3 => "Nublado",
        45 or 48 => "Neblina",
        51 or 53 or 55 => "Garoa",
        56 or 57 => "Garoa congelante",
        61 => "Chuva fraca",
        63 => "Chuva",
        65 => "Chuva forte",
        66 or 67 => "Chuva congelante",
        71 or 73 or 75 or 77 => "Neve",
        80 => "Pancadas fracas",
        81 => "Pancadas de chuva",
        82 => "Pancadas fortes",
        85 or 86 => "Pancadas de neve",
        95 => "Tempestade",
        96 or 99 => "Tempestade com granizo",
        _ => "Tempo variável"
    };

    private static DateTimeOffset LerHorario(
        JsonElement elemento, TimeSpan deslocamento)
    {
        var texto = elemento.GetString()
            ?? throw new InvalidOperationException(
                "Open-Meteo sem horario.");
        var local = DateTime.Parse(texto, CultureInfo.InvariantCulture);
        return new DateTimeOffset(
            DateTime.SpecifyKind(local, DateTimeKind.Unspecified),
            deslocamento);
    }

    private static double? Numero(JsonElement objeto, string nome) =>
        objeto.TryGetProperty(nome, out var valor)
        && valor.ValueKind == JsonValueKind.Number
            ? valor.GetDouble() : null;

    private static int? Inteiro(JsonElement objeto, string nome) =>
        Numero(objeto, nome) is { } numero
            ? (int)Math.Round(numero) : null;

    private static double? NumeroNaSerie(
        JsonElement horaria, string nome, int indice) =>
        horaria.TryGetProperty(nome, out var serie)
        && serie.ValueKind == JsonValueKind.Array
        && indice < serie.GetArrayLength()
        && serie[indice].ValueKind == JsonValueKind.Number
            ? serie[indice].GetDouble() : null;

    private static int? InteiroNaSerie(
        JsonElement horaria, string nome, int indice) =>
        NumeroNaSerie(horaria, nome, indice) is { } numero
            ? (int)Math.Round(numero) : null;

    // So para teste: cache e cooldown sao estaticos de proposito
    // (o servico e scoped, o clima da regiao nao muda entre
    // pedidos da mesma hora).
    internal static void LimparEstadoParaTeste()
    {
        Cache.Clear();
        _cooldownAte = DateTimeOffset.MinValue;
    }
}
