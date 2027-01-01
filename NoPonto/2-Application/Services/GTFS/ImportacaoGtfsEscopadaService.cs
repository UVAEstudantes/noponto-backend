using System.Data;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.Pois;
using NoPonto.Data.Repositories;
using NoPonto.Data.Tarifas;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.GTFS;

public sealed class ImportacaoGtfsException(int status, string mensagem) : Exception(mensagem)
{
    public int Status { get; } = status;
}

public sealed record IdentidadeCatalogoGtfs(string Fonte, string Tipo, string ExternalId);
public sealed record TarifaCatalogoGtfs(decimal? Valor, string? Fonte, string? Origem);
public sealed record PadraoCatalogoGtfs(
    string Chave, string? NomePublico, Guid? VersaoAtualId, string? HashEstrutural,
    string? TerminalA, string? TerminalB, int QuantidadeParadas);
public sealed record SentidoCatalogoGtfs(string Nome, IReadOnlyList<PadraoCatalogoGtfs> Padroes);
public sealed record LinhaCatalogoGtfs(
    string Codigo, string Nome, string Modal, string TipoRota, string? Consorcio,
    IReadOnlyList<string> RouteIds, IReadOnlyList<IdentidadeCatalogoGtfs> IdentidadesExternas,
    TarifaCatalogoGtfs Tarifa, IReadOnlyList<SentidoCatalogoGtfs> Sentidos);
public sealed record ParadaCatalogoGtfs(
    string Codigo, string Nome, double Latitude, double Longitude, string? Modal,
    string TipoLocal, string? ParadaPaiCodigo, string? Plataforma);
public sealed record CatalogoGtfsResposta(
    DateTimeOffset GeradoEmUtc, string CatalogoHash,
    IReadOnlyList<LinhaCatalogoGtfs> Linhas, IReadOnlyList<ParadaCatalogoGtfs> Paradas);

public sealed record ResumoPacoteGtfs(
    int Rotas, int RotasNovas, int RotasExistentes, int Padroes,
    int ParadasNovas, int ParadasReutilizadas, int TarifasAplicaveis, int TarifasPreservadas);
public sealed record RotaPacoteGtfsResposta(
    string RouteId, string Codigo, string Nome, string Classificacao, string AgenciaId,
    string? Consorcio, string Modal, string TipoRota, decimal? TarifaGtfs,
    IReadOnlyList<string> Bloqueios, IReadOnlyList<string> Avisos, int Padroes, int Paradas);
public sealed record PacoteGtfsResposta(
    string Modo, bool PodeAplicar, string PreparacaoHash, string PacoteSha256,
    IReadOnlyList<string> Bloqueios, IReadOnlyList<string> Avisos, ResumoPacoteGtfs Resumo,
    IReadOnlyList<RotaPacoteGtfsResposta> Rotas, Guid? ImportacaoId, bool JaExistia);

// Importacao escopada de poucas rotas do GTFS oficial, a partir do pacote
// preparado no PC. Dry-run so le; aplicar revalida tudo dentro de uma
// transacao com advisory lock, publica so os padroes do pacote e audita.
public sealed class ImportacaoGtfsEscopadaService(
    TransporteDbContext db,
    GtfsFeedParser parser,
    IGtfsDatarioPlanPersister persister,
    GtfsDatarioPublicationService publisher,
    TarifasStore tarifas)
{
    private const long AdvisoryLockKey = 0x4E6F506F6E746F01;
    private const int MaxPacoteBytes = 32 * 1024 * 1024;
    private const int MaxEntradas = 32;
    private const long MaxDescompactadoBytes = 128L * 1024 * 1024;
    private const int MaxRotas = 50;
    private const int MaxParadas = 20_000;
    private static readonly HashSet<string> ArquivosGtfs = new(StringComparer.OrdinalIgnoreCase)
    {
        "agency.txt", "routes.txt", "trips.txt", "stop_times.txt", "stops.txt",
        "shapes.txt", "fare_attributes.txt", "fare_rules.txt", "feed_info.txt",
        "calendar.txt", "calendar_dates.txt"
    };

    public async Task<CatalogoGtfsResposta> CatalogoAsync(CancellationToken ct = default)
    {
        var linhas = await db.Linhas.AsNoTracking().Include(x => x.Modal)
            .OrderBy(x => x.Modal.Nome).ThenBy(x => x.Codigo).ToArrayAsync(ct);
        var linhaIds = linhas.Select(x => x.Id).ToArray();
        var identidades = await db.LinhasIdentidadesExternas.AsNoTracking()
            .Where(x => linhaIds.Contains(x.LinhaId))
            .Select(x => new { x.LinhaId, Fonte = x.FonteEstrutural.Codigo, x.Tipo, x.ExternalId })
            .ToArrayAsync(ct);
        var tarifasTodas = await db.Tarifas.AsNoTracking().ToArrayAsync(ct);
        var padroes = await db.PadroesOperacionais.AsNoTracking()
            .Select(x => new
            {
                LinhaId = x.Sentido.LinhaId,
                SentidoNome = x.Sentido.Nome,
                x.Chave,
                x.NomePublico,
                x.VersaoAtualId,
                Hash = x.VersaoAtual == null ? null : x.VersaoAtual.HashEstrutural
            }).ToArrayAsync(ct);
        var versaoIds = padroes.Where(x => x.VersaoAtualId != null)
            .Select(x => x.VersaoAtualId!.Value).Distinct().ToArray();
        var ocorrencias = await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => versaoIds.Contains(x.PadraoVersaoId))
            .Select(x => new { x.PadraoVersaoId, x.Ordem, Nome = x.Parada.Nome, Codigo = x.Parada.Codigo })
            .ToArrayAsync(ct);
        var terminais = ocorrencias.GroupBy(x => x.PadraoVersaoId).ToDictionary(x => x.Key, x =>
        {
            var ordenadas = x.OrderBy(y => y.Ordem).ToArray();
            return (A: ordenadas[0].Nome, B: ordenadas[^1].Nome, Total: ordenadas.Length);
        });
        var paradas = await db.Paradas.AsNoTracking().Include(x => x.Modal).Include(x => x.ParadaPai)
            .OrderBy(x => x.Codigo).ToArrayAsync(ct);

        var linhasResposta = linhas.Select(linha =>
        {
            var ids = identidades.Where(x => x.LinhaId == linha.Id)
                .OrderBy(x => x.Fonte).ThenBy(x => x.Tipo).ThenBy(x => x.ExternalId).ToArray();
            var tarifaLinha = tarifasTodas.FirstOrDefault(x => x.LinhaId == linha.Id);
            var tarifaModal = tarifasTodas.FirstOrDefault(x => x.ModalId == linha.ModalId && x.LinhaId == null);
            var tarifa = tarifaLinha ?? tarifaModal;
            var sentidos = padroes.Where(x => x.LinhaId == linha.Id)
                .GroupBy(x => x.SentidoNome).OrderBy(x => x.Key, StringComparer.Ordinal)
                .Select(grupo => new SentidoCatalogoGtfs(grupo.Key, grupo
                    .OrderBy(x => x.Chave, StringComparer.Ordinal).Select(p =>
                    {
                        (string? A, string? B, int Total) terminal =
                            p.VersaoAtualId is Guid vid
                            && terminais.TryGetValue(vid, out var t)
                                ? (t.A, t.B, t.Total) : (null, null, 0);
                        return new PadraoCatalogoGtfs(p.Chave, p.NomePublico, p.VersaoAtualId,
                            p.Hash, terminal.A, terminal.B, terminal.Total);
                    }).ToArray())).ToArray();
            return new LinhaCatalogoGtfs(linha.Codigo, linha.Nome, linha.Modal.Nome, linha.TipoRota,
                linha.Consorcio,
                ids.Where(x => x.Tipo == "ROUTE_ID").Select(x => x.ExternalId).ToArray(),
                ids.Select(x => new IdentidadeCatalogoGtfs(x.Fonte, x.Tipo, x.ExternalId)).ToArray(),
                new TarifaCatalogoGtfs(tarifa?.Valor, tarifa?.Fonte,
                    tarifa is null ? null : tarifaLinha is not null ? "LINHA" : "MODAL"),
                sentidos);
        }).ToArray();
        var paradasResposta = paradas.Select(x => new ParadaCatalogoGtfs(
            x.Codigo, x.Nome, x.Localizacao.Y, x.Localizacao.X, x.Modal?.Nome,
            x.TipoLocal, x.ParadaPai?.Codigo, x.Plataforma)).ToArray();
        var hash = Sha256(JsonSerializer.Serialize(new { linhasResposta, paradasResposta }));
        return new(DateTimeOffset.UtcNow, hash, linhasResposta, paradasResposta);
    }

    public async Task<PacoteGtfsResposta> DryRunAsync(
        byte[] pacote, string sha256Informado, CancellationToken ct = default)
    {
        var analise = await AnalisarAsync(pacote, sha256Informado, ct);
        return Resposta("dry-run", analise, null, false);
    }

    public async Task<PacoteGtfsResposta> AplicarAsync(
        byte[] pacote, string sha256Informado, string? preparacaoHash, string ator,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(preparacaoHash))
            throw new ImportacaoGtfsException(400,
                "Informe preparacaoHash devolvido pelo dry-run deste pacote.");
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable, ct);
        try
        {
            var locked = await db.Database
                .SqlQueryRaw<bool>("SELECT pg_try_advisory_xact_lock({0}) AS \"Value\"", AdvisoryLockKey)
                .SingleAsync(ct);
            if (!locked)
                throw new ImportacaoGtfsException(409,
                    "Outra importação estrutural está em execução; tente de novo em instantes.");

            var analise = await AnalisarAsync(pacote, sha256Informado, ct);
            var existente = await ImportacaoExistenteAsync(analise.ConteudoHash, ct);
            if (existente is not null)
            {
                if (!await PublicacaoConfereAsync(existente.Id, ct))
                    throw new ImportacaoGtfsException(409,
                        "Este pacote já foi aplicado, mas os ponteiros atuais divergem da publicação registrada.");
                await transaction.RollbackAsync(ct);
                return Resposta("aplicar", analise, existente.Id, true);
            }
            if (analise.Bloqueios.Count > 0
                || analise.Rotas.Any(x => x.Bloqueios.Count > 0))
            {
                await transaction.RollbackAsync(ct);
                return Resposta("aplicar", analise, null, false);
            }
            if (!string.Equals(preparacaoHash, analise.PreparacaoHash, StringComparison.OrdinalIgnoreCase))
            {
                analise.Bloqueios.Add(
                    "preparacaoHash não confere com o pacote e o banco atuais; rode o dry-run de novo.");
                await transaction.RollbackAsync(ct);
                return Resposta("aplicar", analise, null, false);
            }

            var persistido = await persister.PersistAsync(analise.Plano, new GtfsDatarioPersistOptions(
                Escopado: true, TransacaoAtual: true, ConteudoHash: analise.ConteudoHash,
                AlgoritmoImportacao: GtfsDatarioPlanPersister.ScopedAlgorithmVersion,
                ConsorcioPorRouteId: analise.ConsorcioPorRouteId), ct);
            var manifesto = await publisher.PrepararAsync(
                persistido.ImportacaoEstruturalId, analise.Plano.Patterns.Count, ct);
            await publisher.PublicarNaTransacaoAtualAsync(manifesto, ct);

            var tarifasAplicadas = 0;
            foreach (var rota in analise.Rotas.Where(x => x.TarifaAplicavel is not null))
            {
                var linhaId = persistido.LinhasPorRouteId[rota.Route.RouteId];
                tarifasAplicadas += await tarifas.SalvarAsync(
                    null, linhaId, rota.TarifaAplicavel!.Value, "GTFS_SMTR", ct);
            }
            var ligacoesPoi = await LigacoesPoiParada.RecalcularParadasAsync(
                db, persistido.ParadasNovasIds, ct);

            foreach (var rota in analise.Rotas)
            {
                db.AuditoriaAdminEstrutura.Add(new AuditoriaAdminEstrutura
                {
                    Id = Guid.NewGuid(), CriadoEmUtc = DateTimeOffset.UtcNow, Ator = ator,
                    Acao = AcoesAuditoriaAdminEstrutura.ImportacaoGtfsEscopadaAplicada,
                    EntidadeTipo = "IMPORTACAO_GTFS_ESCOPADA",
                    EntidadeId = persistido.ImportacaoEstruturalId,
                    LinhaId = persistido.LinhasPorRouteId[rota.Route.RouteId],
                    Depois = JsonSerializer.Serialize(new
                    {
                        rota.Route.RouteId, rota.Route.RouteShortName,
                        rota.Classificacao, rota.Consorcio, TarifaGtfs = rota.TarifaAplicavel
                    }),
                    Justificativa = $"Pacote GTFS escopado sha256 {analise.PacoteSha256}."
                });
            }
            var importacao = await db.ImportacoesEstruturais
                .SingleAsync(x => x.Id == persistido.ImportacaoEstruturalId, ct);
            importacao.Relatorio = JsonSerializer.Serialize(new
            {
                PacoteSha256 = analise.PacoteSha256,
                Rotas = analise.Rotas.Select(x => x.Route.RouteId).ToArray(),
                PadroesPublicados = manifesto.Entries.Count,
                TarifasAplicadas = tarifasAplicadas,
                LigacoesPoiParadasNovas = ligacoesPoi,
                ParadasNovas = persistido.ParadasNovasIds.Count,
                Publicacao = manifesto.Entries.Select(x => new
                {
                    x.PadraoOperacionalId, x.VersaoAnteriorId, x.VersaoNovaId
                }).ToArray()
            });
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return Resposta("aplicar", analise, persistido.ImportacaoEstruturalId, false);
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None);
            db.ChangeTracker.Clear();
            throw;
        }
    }

    private async Task<ImportacaoEstrutural?> ImportacaoExistenteAsync(string conteudoHash, CancellationToken ct)
    {
        var fonte = await db.FontesEstruturais.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Codigo == GtfsDatarioPlanPersister.SourceCode, ct);
        if (fonte is null) return null;
        return await db.ImportacoesEstruturais.AsNoTracking().SingleOrDefaultAsync(x =>
            x.FonteEstruturalId == fonte.Id && x.ConteudoHash == conteudoHash
            && x.AlgoritmoVersao == GtfsDatarioPlanPersister.ScopedAlgorithmVersion
            && x.Status == StatusImportacaoEstrutural.Concluida, ct);
    }

    private async Task<bool> PublicacaoConfereAsync(Guid importacaoId, CancellationToken ct)
    {
        var links = await db.PadroesVersoesImportacoes.AsNoTracking()
            .Where(x => x.ImportacaoEstruturalId == importacaoId
                && x.Papel == PapeisImportacaoPadrao.Membership)
            .Select(x => new
            {
                x.PadraoVersaoId,
                Atual = x.PadraoVersao.PadraoOperacional.VersaoAtualId
            }).ToArrayAsync(ct);
        return links.Length > 0 && links.All(x => x.Atual == x.PadraoVersaoId);
    }

    private sealed record RotaManifesto(string RouteId, string Codigo, string Classificacao, string? Acao);
    private sealed class RotaAnalise(GtfsRoute route, string classificacao)
    {
        public GtfsRoute Route { get; } = route;
        public string Classificacao { get; } = classificacao;
        public string? Consorcio { get; set; }
        public string Modal { get; set; } = "Ônibus";
        public decimal? TarifaAplicavel { get; set; }
        public bool TarifaPreservada { get; set; }
        public bool Existente { get; set; }
        public List<string> Bloqueios { get; } = [];
        public List<string> Avisos { get; } = [];
    }
    private sealed class Analise(
        GtfsDatarioImportPlan plano, string pacoteSha256, string conteudoHash,
        string preparacaoHash, List<RotaAnalise> rotas, List<string> bloqueios,
        List<string> avisos, int paradasNovas, int paradasReutilizadas)
    {
        public GtfsDatarioImportPlan Plano { get; } = plano;
        public string PacoteSha256 { get; } = pacoteSha256;
        public string ConteudoHash { get; } = conteudoHash;
        public string PreparacaoHash { get; } = preparacaoHash;
        public List<RotaAnalise> Rotas { get; } = rotas;
        public List<string> Bloqueios { get; } = bloqueios;
        public List<string> Avisos { get; } = avisos;
        public int ParadasNovas { get; } = paradasNovas;
        public int ParadasReutilizadas { get; } = paradasReutilizadas;
        public Dictionary<string, string> ConsorcioPorRouteId => Rotas
            .Where(x => x.Consorcio is not null)
            .ToDictionary(x => x.Route.RouteId, x => x.Consorcio!, StringComparer.OrdinalIgnoreCase);
    }

    private static PacoteGtfsResposta Resposta(
        string modo, Analise analise, Guid? importacaoId, bool jaExistia)
    {
        var rotas = analise.Rotas.Select(rota => new RotaPacoteGtfsResposta(
            rota.Route.RouteId, rota.Route.RouteShortName,
            rota.Route.RouteLongName.Length > 0 ? rota.Route.RouteLongName : rota.Route.RouteShortName,
            rota.Classificacao, rota.Route.AgencyId, rota.Consorcio, rota.Modal,
            GtfsLinhaModal.TipoRota(rota.Route.RouteType), rota.TarifaAplicavel,
            rota.Bloqueios, rota.Avisos,
            analise.Plano.Patterns.Count(x => x.RouteId == rota.Route.RouteId),
            analise.Plano.Patterns.Where(x => x.RouteId == rota.Route.RouteId)
                .SelectMany(x => x.Occurrences).Select(x => x.StopId)
                .Distinct(StringComparer.OrdinalIgnoreCase).Count())).ToArray();
        var bloqueios = analise.Bloqueios
            .Concat(analise.Rotas.SelectMany(x => x.Bloqueios)).Distinct().ToArray();
        var avisos = analise.Avisos
            .Concat(analise.Rotas.SelectMany(x => x.Avisos)).Distinct().ToArray();
        return new(modo, bloqueios.Length == 0, analise.PreparacaoHash, analise.PacoteSha256,
            bloqueios, avisos,
            new(analise.Rotas.Count, analise.Rotas.Count(x => !x.Existente),
                analise.Rotas.Count(x => x.Existente), analise.Plano.Patterns.Count,
                analise.ParadasNovas, analise.ParadasReutilizadas,
                analise.Rotas.Count(x => x.TarifaAplicavel is not null),
                analise.Rotas.Count(x => x.TarifaPreservada)),
            rotas, importacaoId, jaExistia);
    }

    private async Task<Analise> AnalisarAsync(byte[] pacote, string sha256Informado, CancellationToken ct)
    {
        if (pacote.Length == 0 || pacote.Length > MaxPacoteBytes)
            throw new ImportacaoGtfsException(400,
                $"Pacote vazio ou acima de {MaxPacoteBytes / 1024 / 1024} MB.");
        var pacoteSha = Convert.ToHexString(SHA256.HashData(pacote)).ToLowerInvariant();
        if (!string.Equals(pacoteSha, sha256Informado?.Trim(), StringComparison.OrdinalIgnoreCase))
            throw new ImportacaoGtfsException(400, "sha256 informado não confere com o arquivo recebido.");

        var (manifestoJson, gtfsZip) = ExtrairPacote(pacote);
        var (rotasManifesto, catalogoHashManifesto) = LerManifesto(manifestoJson);
        GtfsFeed feed;
        try
        {
            using var stream = new MemoryStream(gtfsZip);
            feed = parser.Parse(stream);
        }
        catch (Exception ex) when (ex is InvalidDataException or FormatException or OverflowException)
        {
            throw new ImportacaoGtfsException(400, $"GTFS do pacote inválido: {ex.Message}");
        }
        if (feed.Routes.Count is 0 or > MaxRotas)
            throw new ImportacaoGtfsException(400, $"Pacote deve ter de 1 a {MaxRotas} rotas.");
        if (feed.Stops.Count > MaxParadas)
            throw new ImportacaoGtfsException(400, $"Pacote acima de {MaxParadas} paradas.");

        var bloqueios = new List<string>();
        var avisos = new List<string>();
        var manifestoPorRoute = rotasManifesto.ToDictionary(x => x.RouteId, StringComparer.OrdinalIgnoreCase);
        foreach (var route in feed.Routes.Where(x => !manifestoPorRoute.ContainsKey(x.RouteId)))
            bloqueios.Add($"Rota {route.RouteId} está no GTFS e fora do manifesto.");
        foreach (var rota in rotasManifesto.Where(x =>
                     feed.Routes.All(y => !string.Equals(y.RouteId, x.RouteId, StringComparison.OrdinalIgnoreCase))))
            bloqueios.Add($"Rota {rota.RouteId} está no manifesto e fora do GTFS.");

        var plano = GtfsDatarioImportService.BuildPlan(feed, GtfsDatarioExistingState.Empty);
        bloqueios.AddRange(plano.Report.Errors.Select(x => $"Plano GTFS bloqueado: {x}"));
        avisos.AddRange(plano.Report.Warnings);

        var agencias = feed.Agencies.ToDictionary(x => x.AgencyId, StringComparer.OrdinalIgnoreCase);
        var rotas = new List<RotaAnalise>();
        foreach (var route in feed.Routes.OrderBy(x => x.RouteShortName, StringComparer.Ordinal))
        {
            var manifesto = manifestoPorRoute.GetValueOrDefault(route.RouteId);
            var analiseRota = new RotaAnalise(route, manifesto?.Classificacao ?? "sem_manifesto");
            rotas.Add(analiseRota);
            if (manifesto is null) continue;
            if (!string.Equals(manifesto.Codigo, route.RouteShortName, StringComparison.OrdinalIgnoreCase))
                analiseRota.Bloqueios.Add(
                    $"Código do manifesto ({manifesto.Codigo}) difere do GTFS ({route.RouteShortName}).");
            var classificacaoOk = manifesto.Classificacao is "nova_provavel" or "existente"
                || manifesto.Acao is "nova" or "existente";
            if (!classificacaoOk)
                analiseRota.Bloqueios.Add(
                    $"Classificação {manifesto.Classificacao} não entra nesta fatia; " +
                    "renumeração, variante, especial e ambígua exigem decisão própria.");
            analiseRota.Modal = route.RouteType == "702" ? "BRT" : "Ônibus";
            if (route.RouteType is not ("700" or "200" or "702"))
                analiseRota.Bloqueios.Add($"route_type {route.RouteType} não é ônibus nem BRT.");
            if (string.IsNullOrWhiteSpace(route.AgencyId)
                || !agencias.TryGetValue(route.AgencyId, out var agencia)
                || string.IsNullOrWhiteSpace(agencia.AgencyName))
                analiseRota.Bloqueios.Add("Agência da rota ausente em agency.txt; consórcio não comprovado.");
            else
                analiseRota.Consorcio = agencia.AgencyName.Trim();
            if (GtfsDatarioPlanPersister.RealtimeOrigin(route) is null)
                analiseRota.Bloqueios.Add(
                    $"Origem realtime não comprovada para agência {route.AgencyId} e route_type {route.RouteType}.");
            if (plano.Patterns.All(x => x.RouteId != route.RouteId))
                analiseRota.Bloqueios.Add("Rota sem padrão operacional no GTFS do pacote.");
            DecidirTarifa(feed, analiseRota);
        }

        var estado = await ConferirBancoAsync(feed, plano, rotas, bloqueios, avisos, ct);
        if (!string.IsNullOrWhiteSpace(catalogoHashManifesto) && estado.CatalogoHash is not null
            && !string.Equals(catalogoHashManifesto, estado.CatalogoHash, StringComparison.OrdinalIgnoreCase))
            avisos.Add("Catálogo mudou desde a preparação do pacote; a revalidação usou o banco atual.");
        var conteudoHash = Sha256(pacoteSha + "|" + string.Join('|',
            rotas.Select(x => $"{x.Route.RouteId}:{x.TarifaAplicavel?.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) ?? "-"}")));
        var preparacaoHash = Sha256($"{pacoteSha}|{estado.EstadoHash}|{conteudoHash}");
        return new(plano, pacoteSha, conteudoHash, preparacaoHash, rotas, bloqueios, avisos,
            estado.ParadasNovas, estado.ParadasReutilizadas);
    }

    private static void DecidirTarifa(GtfsFeed feed, RotaAnalise rota)
    {
        var regras = feed.FareRules.Where(x =>
            string.Equals(x.RouteId, rota.Route.RouteId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (regras.Length == 0)
        {
            rota.Avisos.Add("Sem fare_rules para a rota; tarifa não será gravada.");
            return;
        }
        var simples = regras.Where(x => x.OriginId.Length == 0 && x.DestinationId.Length == 0
            && x.ContainsId.Length == 0).ToArray();
        if (simples.Length != 1)
        {
            rota.Avisos.Add("Regra de tarifa não é simples e única; tarifa não será gravada.");
            return;
        }
        var atributo = feed.FareAttributes.SingleOrDefault(x =>
            string.Equals(x.FareId, simples[0].FareId, StringComparison.OrdinalIgnoreCase));
        if (atributo is null || atributo.CurrencyType != "BRL" || atributo.Price <= 0
            || atributo.AgencyId.Length > 0
                && !string.Equals(atributo.AgencyId, rota.Route.AgencyId, StringComparison.OrdinalIgnoreCase))
        {
            rota.Avisos.Add("Tarifa GTFS sem atributo BRL válido da agência; tarifa não será gravada.");
            return;
        }
        rota.TarifaAplicavel = atributo.Price;
    }

    private sealed record EstadoBanco(
        string EstadoHash, string? CatalogoHash, int ParadasNovas, int ParadasReutilizadas);

    private async Task<EstadoBanco> ConferirBancoAsync(
        GtfsFeed feed, GtfsDatarioImportPlan plano, List<RotaAnalise> rotas,
        List<string> bloqueios, List<string> avisos, CancellationToken ct)
    {
        var fonte = await db.FontesEstruturais.AsNoTracking()
            .SingleOrDefaultAsync(x => x.Codigo == GtfsDatarioPlanPersister.SourceCode, ct);
        var codigos = rotas.Select(x => x.Route.RouteShortName).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var linhasPorCodigo = (await db.Linhas.AsNoTracking().Include(x => x.Modal)
                .Where(x => codigos.Contains(x.Codigo)).ToArrayAsync(ct))
            .GroupBy(x => x.Codigo, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(x => x.Key, x => x.ToArray(), StringComparer.OrdinalIgnoreCase);
        var routeIds = rotas.Select(x => x.Route.RouteId).ToArray();
        var identidadesRota = fonte is null ? [] : await db.LinhasIdentidadesExternas.AsNoTracking()
            .Include(x => x.Linha).ThenInclude(x => x.Modal)
            .Where(x => x.FonteEstruturalId == fonte.Id && x.Tipo == "ROUTE_ID"
                && routeIds.Contains(x.ExternalId)).ToArrayAsync(ct);
        var tarifasLinha = await db.Tarifas.AsNoTracking()
            .Where(x => x.LinhaId != null).ToArrayAsync(ct);

        foreach (var rota in rotas)
        {
            var identidade = identidadesRota.SingleOrDefault(x =>
                string.Equals(x.ExternalId, rota.Route.RouteId, StringComparison.OrdinalIgnoreCase));
            var linhasCodigo = linhasPorCodigo.GetValueOrDefault(rota.Route.RouteShortName) ?? [];
            if (identidade is null)
            {
                if (linhasCodigo.Length > 0)
                    rota.Bloqueios.Add(
                        $"Código {rota.Route.RouteShortName} já existe sem este route_id; " +
                        "pode ser renumeração ou variante e não entra como linha nova.");
                continue;
            }
            rota.Existente = true;
            var linha = identidade.Linha;
            if (!string.Equals(linha.Codigo, rota.Route.RouteShortName, StringComparison.OrdinalIgnoreCase))
                rota.Bloqueios.Add(
                    $"route_id já ligado à linha {linha.Codigo}, diferente do código {rota.Route.RouteShortName}.");
            if (linha.Modal.Nome != rota.Modal)
                rota.Bloqueios.Add($"Linha existente é {linha.Modal.Nome} e o GTFS indica {rota.Modal}.");
            if (linha.TipoRota != GtfsLinhaModal.TipoRota(rota.Route.RouteType))
                rota.Bloqueios.Add("Tipo de rota existente difere do GTFS; alteração de linha existente não entra nesta fatia.");
            if (!string.IsNullOrWhiteSpace(linha.Consorcio) && rota.Consorcio is not null
                && !string.Equals(linha.Consorcio, rota.Consorcio, StringComparison.OrdinalIgnoreCase))
                rota.Avisos.Add($"Consórcio cadastrado ({linha.Consorcio}) difere da agência GTFS ({rota.Consorcio}); cadastro preservado.");

            var padroesPlano = plano.Patterns.Where(x => x.RouteId == rota.Route.RouteId).ToArray();
            var chavesPlano = padroesPlano.Select(x => x.StructuralKey)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var existentes = fonte is null ? [] : await db.PadroesIdentidadesExternas.AsNoTracking()
                .Where(x => x.FonteEstruturalId == fonte.Id && x.Tipo == "STRUCTURAL_KEY"
                    && x.PadraoOperacional.Sentido.LinhaId == linha.Id)
                .Select(x => new
                {
                    x.ExternalId,
                    HashAtual = x.PadraoOperacional.VersaoAtual == null
                        ? null : x.PadraoOperacional.VersaoAtual.HashEstrutural
                }).ToArrayAsync(ct);
            var chavesExistentes = existentes.Select(x => x.ExternalId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (!chavesPlano.SetEquals(chavesExistentes)
                || padroesPlano.Any(p => existentes.SingleOrDefault(x =>
                        string.Equals(x.ExternalId, p.StructuralKey, StringComparison.OrdinalIgnoreCase))
                    ?.HashAtual != p.StructuralHash))
                rota.Bloqueios.Add(
                    "Linha existente com padrões diferentes dos atuais; alteração de linha existente não entra nesta fatia.");
        }

        foreach (var rota in rotas.Where(x => x.TarifaAplicavel is not null))
        {
            var linhaId = identidadesRota.SingleOrDefault(x =>
                string.Equals(x.ExternalId, rota.Route.RouteId, StringComparison.OrdinalIgnoreCase))?.LinhaId;
            var tarifaAtual = linhaId is null ? null
                : tarifasLinha.SingleOrDefault(x => x.LinhaId == linhaId);
            if (tarifaAtual?.Fonte == "MANUAL")
            {
                rota.TarifaPreservada = true;
                rota.Avisos.Add("Tarifa manual existente preservada; valor GTFS não sobrescreve.");
                rota.TarifaAplicavel = null;
            }
        }

        var stopIds = feed.Stops.Select(x => x.StopId).ToArray();
        var paradasExistentes = await db.Paradas.AsNoTracking()
            .Where(x => stopIds.Contains(x.Codigo)).ToArrayAsync(ct);
        var codigosExistentes = paradasExistentes.Select(x => x.Codigo)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var parada in feed.Stops.Where(x => x.ParentStation.Length > 0
                     && !stopIds.Contains(x.ParentStation, StringComparer.OrdinalIgnoreCase)))
        {
            var paiExiste = await db.Paradas.AsNoTracking()
                .AnyAsync(x => x.Codigo == parada.ParentStation, ct);
            if (!paiExiste)
                bloqueios.Add($"Parada {parada.StopId} aponta para estação pai inexistente {parada.ParentStation}.");
            else
                avisos.Add($"Estação pai {parada.ParentStation} reutilizada do cadastro atual.");
        }
        if (fonte is not null)
        {
            var identidadesParada = await db.ParadasIdentidadesExternas.AsNoTracking()
                .Include(x => x.Parada)
                .Where(x => x.FonteEstruturalId == fonte.Id && x.Tipo == "STOP_ID"
                    && stopIds.Contains(x.ExternalId)).ToArrayAsync(ct);
            foreach (var identidade in identidadesParada.Where(x =>
                         !string.Equals(x.Parada.Codigo, x.ExternalId, StringComparison.OrdinalIgnoreCase)))
                bloqueios.Add($"STOP_ID {identidade.ExternalId} já ligado à parada {identidade.Parada.Codigo}.");
            var directionIds = feed.Trips.Select(x => $"{x.RouteId}:{x.DirectionId}")
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            var identidadesSentido = await db.SentidosIdentidadesExternas.AsNoTracking()
                .Include(x => x.Sentido)
                .Where(x => x.FonteEstruturalId == fonte.Id && x.Tipo == "GTFS_DIRECTION"
                    && directionIds.Contains(x.ExternalId)).ToArrayAsync(ct);
            foreach (var identidade in identidadesSentido)
            {
                var routeId = identidade.ExternalId.Split(':')[0];
                var linhaEsperada = identidadesRota.SingleOrDefault(x =>
                    string.Equals(x.ExternalId, routeId, StringComparison.OrdinalIgnoreCase))?.LinhaId;
                if (linhaEsperada is not null && identidade.Sentido.LinhaId != linhaEsperada)
                    bloqueios.Add($"Sentido {identidade.ExternalId} já ligado a outra linha.");
            }
            var chaves = plano.Patterns.Select(x => x.StructuralKey).ToArray();
            var identidadesPadrao = await db.PadroesIdentidadesExternas.AsNoTracking()
                .Where(x => x.FonteEstruturalId == fonte.Id && x.Tipo == "STRUCTURAL_KEY"
                    && chaves.Contains(x.ExternalId))
                .Select(x => new { x.ExternalId, LinhaId = x.PadraoOperacional.Sentido.LinhaId })
                .ToArrayAsync(ct);
            foreach (var identidade in identidadesPadrao)
            {
                var padrao = plano.Patterns.Single(x =>
                    string.Equals(x.StructuralKey, identidade.ExternalId, StringComparison.OrdinalIgnoreCase));
                var linhaEsperada = identidadesRota.SingleOrDefault(x =>
                    string.Equals(x.ExternalId, padrao.RouteId, StringComparison.OrdinalIgnoreCase))?.LinhaId;
                if (linhaEsperada is null || identidade.LinhaId != linhaEsperada)
                    bloqueios.Add($"Padrão {identidade.ExternalId} já ligado a outra linha.");
            }
            var shapeIds = plano.Patterns.Select(x => x.ShapeId).Distinct().ToArray();
            var identidadesShape = await db.PadroesIdentidadesExternas.AsNoTracking()
                .Where(x => x.FonteEstruturalId == fonte.Id && x.Tipo == "SHAPE_ID"
                    && shapeIds.Contains(x.ExternalId))
                .Select(x => new
                {
                    x.ExternalId,
                    ChavePadrao = x.PadraoOperacional.Chave
                }).ToArrayAsync(ct);
            foreach (var identidade in identidadesShape)
            {
                var padrao = plano.Patterns.SingleOrDefault(x => x.ShapeId == identidade.ExternalId);
                if (padrao is not null && !string.Equals(
                        padrao.StructuralKey, identidade.ChavePadrao, StringComparison.OrdinalIgnoreCase))
                    bloqueios.Add($"SHAPE_ID {identidade.ExternalId} já ligado a outro padrão.");
            }
        }

        var estadoCanonico = string.Join('\n',
            linhasPorCodigo.Values.SelectMany(x => x)
                .Select(x => $"LINHA|{x.Codigo}|{x.Modal.Nome}|{x.TipoRota}|{x.Consorcio}")
                .Concat(identidadesRota.Select(x => $"ROUTE|{x.ExternalId}|{x.Linha.Codigo}"))
                .Concat(paradasExistentes.Select(x => $"PARADA|{x.Codigo}"))
                .Concat(tarifasLinha.Where(x => identidadesRota.Any(y => y.LinhaId == x.LinhaId))
                    .Select(x => $"TARIFA|{x.LinhaId}|{x.Valor}|{x.Fonte}"))
                .OrderBy(x => x, StringComparer.Ordinal));
        return new(Sha256(estadoCanonico), null,
            feed.Stops.Count(x => !codigosExistentes.Contains(x.StopId)),
            feed.Stops.Count(x => codigosExistentes.Contains(x.StopId)));
    }

    private static (string Manifesto, byte[] GtfsZip) ExtrairPacote(byte[] pacote)
    {
        try
        {
            using var entrada = new ZipArchive(new MemoryStream(pacote), ZipArchiveMode.Read);
            if (entrada.Entries.Count is 0 or > MaxEntradas)
                throw new ImportacaoGtfsException(400, $"Pacote deve ter até {MaxEntradas} entradas.");
            if (entrada.Entries.Sum(x => x.Length) > MaxDescompactadoBytes)
                throw new ImportacaoGtfsException(400, "Pacote descompactado acima do limite.");
            string? manifesto = null;
            var nomes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using var saida = new MemoryStream();
            using (var gtfs = new ZipArchive(saida, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in entrada.Entries)
                {
                    var nome = entry.FullName.Replace('\\', '/').Trim('/');
                    if (nome.Length == 0 || nome.Contains("..") || nome.StartsWith('/'))
                        throw new ImportacaoGtfsException(400, $"Entrada inválida no pacote: {entry.FullName}.");
                    if (!nomes.Add(nome))
                        throw new ImportacaoGtfsException(400, $"Entrada duplicada no pacote: {nome}.");
                    if (nome == "manifesto.json")
                    {
                        using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                        manifesto = reader.ReadToEnd();
                        continue;
                    }
                    var arquivo = Path.GetFileName(nome);
                    if (!nome.StartsWith("gtfs/", StringComparison.OrdinalIgnoreCase)
                        || !ArquivosGtfs.Contains(arquivo))
                        throw new ImportacaoGtfsException(400, $"Entrada não permitida no pacote: {nome}.");
                    var destino = gtfs.CreateEntry($"gtfs/{arquivo}", CompressionLevel.Fastest);
                    using var origem = entry.Open();
                    using var destinoStream = destino.Open();
                    origem.CopyTo(destinoStream);
                }
            }
            if (manifesto is null)
                throw new ImportacaoGtfsException(400, "Pacote sem manifesto.json.");
            return (manifesto, saida.ToArray());
        }
        catch (InvalidDataException ex)
        {
            throw new ImportacaoGtfsException(400, $"Pacote ZIP inválido: {ex.Message}");
        }
    }

    private static (List<RotaManifesto> Rotas, string? CatalogoHash) LerManifesto(string json)
    {
        JsonDocument documento;
        try { documento = JsonDocument.Parse(json); }
        catch (JsonException ex)
        {
            throw new ImportacaoGtfsException(400, $"manifesto.json inválido: {ex.Message}");
        }
        using (documento)
        {
            var raiz = documento.RootElement;
            if (Texto(raiz, "formato") != "noponto-gtfs-pacote-v1")
                throw new ImportacaoGtfsException(400, "Manifesto fora do formato noponto-gtfs-pacote-v1.");
            if (!raiz.TryGetProperty("rotas", out var rotasElemento)
                || rotasElemento.ValueKind != JsonValueKind.Array
                || rotasElemento.GetArrayLength() is 0 or > MaxRotas)
                throw new ImportacaoGtfsException(400, $"Manifesto deve listar de 1 a {MaxRotas} rotas.");
            var rotas = new List<RotaManifesto>();
            foreach (var item in rotasElemento.EnumerateArray())
            {
                var routeId = Texto(item, "routeId");
                var codigo = Texto(item, "codigo");
                var classificacao = Texto(item, "classificacao");
                if (string.IsNullOrWhiteSpace(routeId) || string.IsNullOrWhiteSpace(codigo)
                    || string.IsNullOrWhiteSpace(classificacao))
                    throw new ImportacaoGtfsException(400,
                        "Rota do manifesto sem routeId, codigo ou classificacao.");
                string? acao = null;
                if (item.TryGetProperty("decisao", out var decisao)
                    && decisao.ValueKind == JsonValueKind.Object)
                    acao = Texto(decisao, "acao");
                rotas.Add(new(routeId, codigo, classificacao, acao));
            }
            if (rotas.GroupBy(x => x.RouteId, StringComparer.OrdinalIgnoreCase).Any(x => x.Count() > 1))
                throw new ImportacaoGtfsException(400, "Manifesto com routeId duplicado.");
            string? catalogoHash = null;
            if (raiz.TryGetProperty("catalogo", out var catalogo)
                && catalogo.ValueKind == JsonValueKind.Object)
                catalogoHash = Texto(catalogo, "catalogoHash") ?? Texto(catalogo, "hash");
            return (rotas, catalogoHash);
        }
    }

    private static string? Texto(JsonElement elemento, string propriedade) =>
        elemento.ValueKind == JsonValueKind.Object
        && elemento.TryGetProperty(propriedade, out var valor)
        && valor.ValueKind == JsonValueKind.String ? valor.GetString() : null;

    private static string Sha256(string texto) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(texto))).ToLowerInvariant();
}
