using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NoPonto.Application.EventosParada;
using NoPonto.Application.GPS;

namespace NoPonto.Application.Services.BackgroundServices;

// Coleta automatica do shadow: a cada ciclo consulta poucas paradas em
// rotacao pelo mesmo servico que alimenta a folha de chegadas, entao a
// previsao capturada e o numero que o app mostraria, com a mesma
// suavizacao. Sem isso a amostra dependia de usuario abrindo parada.
// Leve para o servidor caseiro: consultas sequenciais, orcamento de tempo
// por ciclo, catalogo de paradas em cache e disjuntor que pausa a coleta
// apos falhas seguidas. Falha aqui degrada a coleta, nunca o app.
public sealed class EtaShadowColetaWorker(IServiceScopeFactory scopes,
    EtaShadowService shadow, ILogger<EtaShadowColetaWorker> logger) : BackgroundService
{
    private static readonly TimeSpan ValidadeCatalogo = TimeSpan.FromHours(1);
    private static readonly TimeSpan PausaDisjuntor = TimeSpan.FromMinutes(10);
    private IReadOnlyList<EtaShadowParadaCatalogo> _catalogoAmostradas = [];
    private string[] _codigosOutrasLinhas = [];
    private DateTimeOffset _catalogoEm = DateTimeOffset.MinValue;
    private int _falhasSeguidas;
    private DateTimeOffset _pausadoAte = DateTimeOffset.MinValue;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Primeiro ciclo logo apos a subida, para a coleta nao esperar um
        // intervalo inteiro depois de cada deploy.
        var espera = TimeSpan.FromSeconds(15);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(espera, stoppingToken);
                espera = TimeSpan.FromSeconds(shadow.Options.IntervaloColetaSegundos);
                if (!shadow.Ativo || !shadow.Options.ColetaAutomatica) continue;
                if (DateTimeOffset.UtcNow < _pausadoAte) continue;
                // Pendentes perto do teto: pula o ciclo em vez de capturar
                // previsao que seria descartada sem fechamento.
                if (shadow.Pendentes >= shadow.Options.MaxPendentes * 3 / 4) continue;
                await ColetarAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                RegistrarFalha(ex);
            }
        }
    }

    private async Task ColetarAsync(CancellationToken stoppingToken)
    {
        var opcoes = shadow.Options;
        var agora = DateTimeOffset.UtcNow;
        using var orcamento = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        orcamento.CancelAfter(TimeSpan.FromSeconds(opcoes.OrcamentoCicloSegundos));
        var ct = orcamento.Token;
        using var escopo = scopes.CreateScope();
        var db = escopo.ServiceProvider.GetRequiredService<TransporteDbContext>();
        var eventos = escopo.ServiceProvider.GetRequiredService<IEventosParadaService>();

        if (agora - _catalogoEm >= ValidadeCatalogo)
            await AtualizarCatalogoAsync(db, ct);

        var incluirOutras = opcoes.AmostraOutrasLinhasPercentual > 0
            && _codigosOutrasLinhas.Length > 0;
        var catalogo = new List<EtaShadowParadaCatalogo>(_catalogoAmostradas);
        if (incluirOutras)
            catalogo.AddRange(await ParadasDasOutrasLinhasAsync(db, agora, ct));

        // Ciclo derivado do relogio: a rotacao continua de onde parou
        // depois de reiniciar, sem guardar estado.
        var ciclo = agora.ToUnixTimeSeconds() / opcoes.IntervaloColetaSegundos;
        var paradas = EtaShadowColetaSeletor.Selecionar(catalogo,
            opcoes.LinhasAmostradas, ciclo, opcoes.MaxParadasPorCiclo, incluirOutras);

        var consultadas = 0;
        var falhas = 0;
        foreach (var paradaId in paradas)
        {
            if (ct.IsCancellationRequested) break;
            try
            {
                // A captura acontece dentro do servico, igual a consulta
                // de um usuario abrindo a parada.
                await eventos.ListarAsync(paradaId, DateTimeOffset.UtcNow, ct);
                consultadas++;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                falhas++;
            }
        }

        shadow.RegistrarColetaAutomatica(DateTimeOffset.UtcNow, consultadas, falhas);
        if (consultadas == 0 && paradas.Count > 0)
            RegistrarFalha(null);
        else
            _falhasSeguidas = 0;
    }

    private void RegistrarFalha(Exception? ex)
    {
        _falhasSeguidas++;
        if (ex is not null)
            logger.LogWarning(ex, "EtaShadow coleta automatica falhou; segue no proximo ciclo.");
        if (_falhasSeguidas >= 3)
        {
            _falhasSeguidas = 0;
            _pausadoAte = DateTimeOffset.UtcNow.Add(PausaDisjuntor);
            logger.LogWarning(
                "EtaShadow coleta automatica pausada por {Minutos} min apos falhas seguidas.",
                PausaDisjuntor.TotalMinutes);
        }
    }

    // Catalogo leve: paradas das linhas sempre amostradas e codigos das
    // demais linhas rodoviarias. Trem fica fora, a previsao dele nao vem
    // deste caminho.
    private async Task AtualizarCatalogoAsync(TransporteDbContext db, CancellationToken ct)
    {
        var amostradas = shadow.Options.LinhasAmostradas
            .Select(linha => linha.ToUpperInvariant()).ToArray();
        _catalogoAmostradas = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => amostradas.Contains(
                    x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo.ToUpper())
                && (x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId
                    || x.PadraoVersao.PublicadoEmUtc != null))
            .Select(x => new EtaShadowParadaCatalogo(
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo.ToUpper(), x.ParadaId))
            .Distinct().ToArrayAsync(ct);
        _codigosOutrasLinhas = await db.Linhas.AsNoTracking()
            .Where(x => !amostradas.Contains(x.Codigo.ToUpper())
                && x.TipoRota != "trem" && !x.Codigo.StartsWith("TREM-"))
            .Select(x => x.Codigo.ToUpper()).Distinct()
            .OrderBy(codigo => codigo).ToArrayAsync(ct);
        _catalogoEm = DateTimeOffset.UtcNow;
    }

    // Poucas linhas das demais por ciclo, em rotacao, so para o seletor
    // completar o orcamento; a captura filtra os veiculos amostrados.
    private async Task<IReadOnlyList<EtaShadowParadaCatalogo>> ParadasDasOutrasLinhasAsync(
        TransporteDbContext db, DateTimeOffset agora, CancellationToken ct)
    {
        var quantidade = Math.Min(3, _codigosOutrasLinhas.Length);
        var ciclo = agora.ToUnixTimeSeconds() / shadow.Options.IntervaloColetaSegundos;
        var inicio = (int)(Math.Abs(ciclo) * quantidade % _codigosOutrasLinhas.Length);
        var codigos = Enumerable.Range(0, quantidade)
            .Select(i => _codigosOutrasLinhas[(inicio + i) % _codigosOutrasLinhas.Length])
            .ToArray();
        return await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => codigos.Contains(
                    x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo.ToUpper())
                && (x.PadraoVersao.PadraoOperacional.VersaoAtualId == x.PadraoVersaoId
                    || x.PadraoVersao.PublicadoEmUtc != null))
            .Select(x => new EtaShadowParadaCatalogo(
                x.PadraoVersao.PadraoOperacional.Sentido.Linha.Codigo.ToUpper(), x.ParadaId))
            .Distinct().ToArrayAsync(ct);
    }
}
