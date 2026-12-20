namespace NoPonto.Application.Health;

// Historico em memoria da saude das fontes, amostrado a cada minuto pelo
// worker. Anel de 48h: reiniciar a API zera o historico, sem tabela nova.
public sealed class FontesHistoricoService(TransportSourceHealth health, TimeProvider clock)
{
    private static readonly TimeSpan Retencao = TimeSpan.FromHours(48);
    private const int MaxAmostras = 48 * 60 + 1;

    private readonly object _gate = new();
    private readonly List<AmostraFontesDto> _amostras = [];

    // Amostra a foto atual das fontes. Chamado pelo worker a cada 60s.
    public void Coletar() => Registrar(health.Capture());

    internal void Registrar(TransportHealthResponse foto)
    {
        var amostra = new AmostraFontesDto(foto.CheckedAt, new FontesAmostraDto(
            De(foto.Sources.Sppo), De(foto.Sources.Brt), De(foto.Sources.Trem),
            De(foto.Providers.Its), De(foto.Providers.GtfsRt)));
        lock (_gate)
        {
            _amostras.Add(amostra);
            var corte = amostra.Em - Retencao;
            _amostras.RemoveAll(a => a.Em < corte);
            if (_amostras.Count > MaxAmostras)
                _amostras.RemoveRange(0, _amostras.Count - MaxAmostras);
        }
    }

    public FontesHistoricoDto Consultar(int horas)
    {
        horas = Math.Clamp(horas, 1, 48);
        var agora = clock.GetUtcNow();
        var desde = agora.AddHours(-horas);
        AmostraFontesDto[] todas;
        lock (_gate) todas = [.. _amostras];
        var amostras = todas.Where(a => a.Em >= desde).ToArray();
        // A ultima amostra antes da janela entra so como base para a
        // primeira transicao dentro dela nao se perder.
        var baseAnterior = todas.LastOrDefault(a => a.Em < desde);
        var serie = baseAnterior is null ? amostras : [baseAnterior, .. amostras];
        return new FontesHistoricoDto(agora, horas, desde, amostras,
            Transicoes(serie, desde));
    }

    private static IReadOnlyList<TransicaoFonteDto> Transicoes(
        IReadOnlyList<AmostraFontesDto> serie, DateTimeOffset desde)
    {
        var transicoes = new List<TransicaoFonteDto>();
        for (var i = 1; i < serie.Count; i++)
        {
            var anterior = serie[i - 1];
            var atual = serie[i];
            if (atual.Em < desde) continue;
            Comparar("sppo", anterior.Fontes.Sppo, atual.Fontes.Sppo);
            Comparar("brt", anterior.Fontes.Brt, atual.Fontes.Brt);
            Comparar("trem", anterior.Fontes.Trem, atual.Fontes.Trem);
            Comparar("its", anterior.Fontes.Its, atual.Fontes.Its);
            Comparar("gtfsRt", anterior.Fontes.GtfsRt, atual.Fontes.GtfsRt);

            void Comparar(string fonte, FonteAmostraDto de, FonteAmostraDto para)
            {
                if (de.Status != para.Status)
                    transicoes.Add(new TransicaoFonteDto(
                        atual.Em, fonte, de.Status, para.Status, para.Motivo));
            }
        }
        return transicoes;
    }

    private static FonteAmostraDto De(SourceHealthResponse fonte) => new(
        fonte.Status, fonte.AgeSeconds, fonte.DataAgeSeconds,
        fonte.ConsecutiveFailures, fonte.Reason);
}

public sealed record FonteAmostraDto(
    string Status, double? IdadeSegundos, double? IdadeDadoSegundos,
    int Falhas, string? Motivo);

public sealed record FontesAmostraDto(
    FonteAmostraDto Sppo, FonteAmostraDto Brt, FonteAmostraDto Trem,
    FonteAmostraDto Its, FonteAmostraDto GtfsRt);

public sealed record AmostraFontesDto(DateTimeOffset Em, FontesAmostraDto Fontes);

public sealed record TransicaoFonteDto(
    DateTimeOffset Em, string Fonte, string De, string Para, string? Motivo);

public sealed record FontesHistoricoDto(
    DateTimeOffset GeradoEm, int Horas, DateTimeOffset Desde,
    IReadOnlyList<AmostraFontesDto> Amostras,
    IReadOnlyList<TransicaoFonteDto> Transicoes);
