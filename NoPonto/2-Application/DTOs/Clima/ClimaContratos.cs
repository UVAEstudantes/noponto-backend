namespace NoPonto.Application.DTOs.Clima;

// Contrato publico do clima (GET /clima?latitude=&longitude=),
// pensado para o app avisar chuva, sol forte e vento no destino
// ou no caminho da rotina. A fonte e o Open-Meteo (sem chave),
// consultado pelo backend com cache por regiao e hora: o app
// nunca chama a fonte direto. Coordenada fora da area atendida
// (regiao metropolitana do Rio e Costa Verde) e erro 400.
// Quando a fonte nao responde e nao ha cache aproveitavel, a
// resposta continua 200 com disponivel=false e atual=null, para
// a tela simplesmente nao mostrar clima em vez de quebrar. Com
// cache velho (ate 6 h) e fonte fora, disponivel=true e
// desatualizado=true. Horarios saem com fuso de Sao Paulo.
// latitude/longitude da resposta sao o centro da regiao do
// cache (grade de ~1 km), nao o ponto exato pedido.
public sealed class ClimaResposta
{
    public bool Disponivel { get; set; }
    public string Fonte { get; set; } = "open-meteo";
    // Quando o backend buscou na fonte; null se indisponivel.
    public DateTimeOffset? AtualizadoEm { get; set; }
    public bool Desatualizado { get; set; }
    public double Latitude { get; set; }
    public double Longitude { get; set; }
    public ClimaAtualDto? Atual { get; set; }
    // Hora atual e as 11 seguintes, em ordem.
    public List<ClimaHoraDto> ProximasHoras { get; set; } = [];
    // Agregado das proximas 6 horas para o alerta decidir sem
    // varrer a lista; null quando nao ha previsao horaria.
    public ClimaResumoDto? ResumoProximas6Horas { get; set; }
}

public sealed class ClimaAtualDto
{
    public DateTimeOffset Horario { get; set; }
    public double TemperaturaC { get; set; }
    public double SensacaoC { get; set; }
    public int? UmidadePercentual { get; set; }
    // Precipitacao da ultima hora, em mm.
    public double PrecipitacaoMm { get; set; }
    public double ChuvaMm { get; set; }
    // Codigo WMO do Open-Meteo; descricao ja vem traduzida.
    public int CodigoTempo { get; set; }
    public string Descricao { get; set; } = "";
    public bool EhDia { get; set; }
    public double VentoKmh { get; set; }
    public double? RajadaKmh { get; set; }
    // Indice UV da hora atual (a fonte so entrega UV por hora).
    public double? Uv { get; set; }
}

public sealed class ClimaHoraDto
{
    public DateTimeOffset Horario { get; set; }
    public double TemperaturaC { get; set; }
    public double SensacaoC { get; set; }
    public int? ProbabilidadeChuvaPercentual { get; set; }
    public double PrecipitacaoMm { get; set; }
    public int CodigoTempo { get; set; }
    public string Descricao { get; set; } = "";
    public double? Uv { get; set; }
    public double VentoKmh { get; set; }
}

public sealed class ClimaResumoDto
{
    public int? MaiorProbabilidadeChuvaPercentual { get; set; }
    // Soma da precipitacao prevista nas proximas 6 horas, em mm.
    public double PrecipitacaoPrevistaMm { get; set; }
    public double? UvMaximo { get; set; }
    public double TemperaturaMaximaC { get; set; }
    public double SensacaoMaximaC { get; set; }
}
