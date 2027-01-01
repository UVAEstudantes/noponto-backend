using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.GTFS;
using NoPonto.Domain.Entities;

namespace NoPonto.Data.Repositories;

public sealed class GtfsDatarioPlanPersister(TransporteDbContext db) : IGtfsDatarioPlanPersister
{
    public const string SourceCode = "DATARIO_GTFS";
    public const string AlgorithmVersion = "DATARIO_GTFS_V1";
    public const string ScopedAlgorithmVersion = "DATARIO_GTFS_ESCOPADO_V1";

    public Task<GtfsDatarioPersistenceReport> PersistAsync(
        GtfsDatarioImportPlan plan, CancellationToken cancellationToken) =>
        PersistAsync(plan, new GtfsDatarioPersistOptions(), cancellationToken);

    public async Task<GtfsDatarioPersistenceReport> PersistAsync(
        GtfsDatarioImportPlan plan, GtfsDatarioPersistOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(options);
        if (plan.Report.Errors.Count > 0) throw new InvalidDataException("Plano contém gates bloqueadores.");
        if (options.TransacaoAtual && db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Persistência escopada exige transação ativa.");
        var watch = Stopwatch.StartNew();
        await using var transaction = options.TransacaoAtual ? null
            : await db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var source = await db.FontesEstruturais.SingleOrDefaultAsync(x => x.Codigo == SourceCode, cancellationToken);
            if (source is null)
            {
                source = new FonteEstrutural { Id = Guid.NewGuid(), Codigo = SourceCode, Nome = "GTFS Data.Rio" };
                db.FontesEstruturais.Add(source);
            }
            var contentHash = options.ConteudoHash ?? ContentHash(plan);
            var algoritmoImportacao = options.AlgoritmoImportacao ?? AlgorithmVersion;
            var import = await db.ImportacoesEstruturais.SingleOrDefaultAsync(x =>
                x.FonteEstruturalId == source.Id && x.ConteudoHash == contentHash
                && x.AlgoritmoVersao == algoritmoImportacao
                && x.Status == StatusImportacaoEstrutural.Concluida, cancellationToken);
            if (import is null)
            {
                import = new ImportacaoEstrutural
                {
                    Id = Guid.NewGuid(), FonteEstruturalId = source.Id,
                    Status = StatusImportacaoEstrutural.EmProcessamento,
                    IniciadaEmUtc = DateTimeOffset.UtcNow,
                    ConteudoHash = contentHash, AlgoritmoVersao = algoritmoImportacao,
                    Relatorio = "{}"
                };
                db.ImportacoesEstruturais.Add(import);
            }
            var modal = await db.Modais.SingleOrDefaultAsync(x => x.Nome == "Ônibus", cancellationToken);
            if (modal is null) { modal = new Modal { Id = Guid.NewGuid(), Nome = "Ônibus" }; db.Modais.Add(modal); }
            await db.SaveChangesAsync(cancellationToken);

            var importacaoJaExistia = import.ConcluidaEmUtc is not null;
            var stopResult = await PersistStopsAsync(plan, source, options.Escopado, cancellationToken);
            var lineResult = await PersistLinesAsync(plan, source, modal, options, cancellationToken);
            var directionResult = await PersistDirectionsAsync(plan, source, lineResult.Map, cancellationToken);
            var structural = await PersistPatternsAsync(plan, source, import, directionResult.Map, stopResult.Map, cancellationToken);
            import.Status = StatusImportacaoEstrutural.Concluida;
            import.ConcluidaEmUtc ??= DateTimeOffset.UtcNow;
            import.Relatorio = JsonSerializer.Serialize(new
            {
                Routes = plan.Feed.Routes.Count,
                Patterns = plan.Patterns.Count,
                Occurrences = plan.Patterns.Sum(x => x.Occurrences.Count)
            });
            await db.SaveChangesAsync(cancellationToken);
            if (transaction is not null) await transaction.CommitAsync(cancellationToken);
            watch.Stop();
            return new(import.Id, lineResult.Counts, directionResult.Counts, stopResult.Counts,
                structural.Patterns, structural.Versions, structural.Occurrences,
                watch.ElapsedMilliseconds, plan.Report.Warnings)
            {
                LinhasPorRouteId = lineResult.Map.ToDictionary(
                    x => x.Key, x => x.Value.Id, StringComparer.OrdinalIgnoreCase),
                ParadasNovasIds = stopResult.NewIds,
                ImportacaoJaExistia = importacaoJaExistia
            };
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                db.ChangeTracker.Clear();
            }
            throw;
        }
    }

    private async Task<(Dictionary<string, Parada> Map, GtfsDatarioEntityCounts Counts, Guid[] NewIds)>
        PersistStopsAsync(GtfsDatarioImportPlan plan, FonteEstrutural source, bool escopado,
            CancellationToken ct)
    {
        var codes = plan.Feed.Stops.Select(x => x.StopId).ToArray();
        var map = (await db.Paradas.Where(x => codes.Contains(x.Codigo)).ToArrayAsync(ct))
            .ToDictionary(x => x.Codigo, StringComparer.OrdinalIgnoreCase);
        var created = 0; var reused = map.Count; var updated = 0;
        var newIds = new List<Guid>();
        var existingIds = map.Values.Select(x => x.Id).ToHashSet();
        foreach (var item in plan.Feed.Stops.OrderByDescending(x => x.LocationType == "1"))
        {
            if (!map.TryGetValue(item.StopId, out var stop))
            {
                stop = new Parada { Id = Guid.NewGuid(), Codigo = item.StopId, Nome = item.StopName,
                    Localizacao = new NetTopologySuite.Geometries.Point(item.Longitude, item.Latitude) { SRID = 4326 },
                    TipoLocal = item.LocationType == "1" ? TiposLocalParada.Estacao :
                        item.PlatformCode.Length > 0 ? TiposLocalParada.Plataforma : TiposLocalParada.Parada,
                    Plataforma = EmptyToNull(item.PlatformCode) };
                db.Paradas.Add(stop); map.Add(item.StopId, stop); created++; newIds.Add(stop.Id);
            }
            else if (!escopado)
            {
                var desiredType = item.LocationType == "1" ? TiposLocalParada.Estacao :
                    item.PlatformCode.Length > 0 ? TiposLocalParada.Plataforma : stop.TipoLocal;
                if (stop.Nome != item.StopName || stop.Plataforma != EmptyToNull(item.PlatformCode) || stop.TipoLocal != desiredType)
                { stop.Nome = item.StopName; stop.Plataforma = EmptyToNull(item.PlatformCode); stop.TipoLocal = desiredType; updated++; }
            }
        }
        await db.SaveChangesAsync(ct); // materializa IDs dos pais antes de ligar filhos
        foreach (var item in plan.Feed.Stops.Where(x => x.ParentStation.Length > 0))
        {
            if (!map.TryGetValue(item.ParentStation, out var parent))
                throw new InvalidDataException($"parent_station inexistente: {item.StopId}->{item.ParentStation}");
            var child = map[item.StopId];
            // Escopado nao muta parada que ja existia; pai so entra em parada nova.
            if (child.ParadaPaiId != parent.Id && (!escopado || !existingIds.Contains(child.Id)))
            { child.ParadaPaiId = parent.Id; updated++; }
        }
        var identities = (await db.ParadasIdentidadesExternas.Where(x => x.FonteEstruturalId == source.Id
            && x.Tipo == "STOP_ID" && codes.Contains(x.ExternalId)).ToArrayAsync(ct))
            .Select(x => x.ExternalId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        db.ParadasIdentidadesExternas.AddRange(codes.Where(x => !identities.Contains(x)).Select(x => new ParadaIdentidadeExterna
        { Id = Guid.NewGuid(), ParadaId = map[x].Id, FonteEstruturalId = source.Id, Tipo = "STOP_ID", ExternalId = x }));
        await db.SaveChangesAsync(ct);
        return (map, new(created, reused, updated), newIds.ToArray());
    }

    private async Task<(Dictionary<string, Linha> Map, GtfsDatarioEntityCounts Counts)> PersistLinesAsync(
        GtfsDatarioImportPlan plan, FonteEstrutural source, Modal modal,
        GtfsDatarioPersistOptions options, CancellationToken ct)
    {
        var routes = plan.Feed.Routes.ToDictionary(x => x.RouteId, StringComparer.OrdinalIgnoreCase);
        var codes = routes.Values.Select(x => x.RouteShortName)
            .Concat(plan.Crosswalk.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var byCode = (await db.Linhas.Where(x => codes.Contains(x.Codigo)).ToArrayAsync(ct))
            .ToDictionary(x => x.Codigo, StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<string, Linha>(StringComparer.OrdinalIgnoreCase); var created=0;var reused=0;
        foreach (var route in routes.Values)
        {
            var mappedCode = plan.Crosswalk.FirstOrDefault(x => string.Equals(x.Value, route.RouteShortName,
                StringComparison.OrdinalIgnoreCase)).Key ?? route.RouteShortName;
            if (!byCode.TryGetValue(mappedCode, out var line))
            {
                line = new Linha { Id=Guid.NewGuid(), Codigo=route.RouteShortName,
                    Nome=route.RouteLongName.Length>0?route.RouteLongName:route.RouteShortName,
                    ModalId=await GtfsLinhaModal.ParaNovaLinhaAsync(db, route.RouteType, modal.Id, ct),
                    TipoRota=GtfsLinhaModal.TipoRota(route.RouteType),
                    Consorcio=ConsorcioDe(options, route.RouteId) };
                db.Linhas.Add(line); byCode.Add(line.Codigo,line); created++;
            }
            else
            {
                reused++;
                // Consorcio so preenche campo vazio; nunca sobrescreve cadastro existente.
                if (options.Escopado && string.IsNullOrWhiteSpace(line.Consorcio))
                    line.Consorcio = ConsorcioDe(options, route.RouteId);
            }
            map[route.RouteId]=line;
        }
        await db.SaveChangesAsync(ct);
        var ext=routes.Keys.ToArray();
        var identities=(await db.LinhasIdentidadesExternas.Where(x=>x.FonteEstruturalId==source.Id&&x.Tipo=="ROUTE_ID"&&ext.Contains(x.ExternalId)).ToArrayAsync(ct))
            .Select(x=>x.ExternalId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        db.LinhasIdentidadesExternas.AddRange(ext.Where(x=>!identities.Contains(x)).Select(x=>new LinhaIdentidadeExterna
        {Id=Guid.NewGuid(),LinhaId=map[x].Id,FonteEstruturalId=source.Id,Tipo="ROUTE_ID",ExternalId=x}));
        var lineIds = map.Values.Select(x => x.Id).ToArray();
        var expectedKeys = routes.Values.SelectMany(r => EvidenceKeys(r)).Select(k => k.ExternalId).ToArray();
        var existingEvidence = await db.LinhasIdentidadesExternas.Where(x => x.FonteEstruturalId == source.Id
            && (x.Tipo == "ROUTE_AGENCY" || x.Tipo == "ROUTE_ORIGIN_V1")
            && (lineIds.Contains(x.LinhaId) || expectedKeys.Contains(x.ExternalId))).ToArrayAsync(ct);
        db.LinhasIdentidadesExternas.AddRange(PlanMissingRouteEvidence(routes.Values.ToArray(), source.Id,
            map.ToDictionary(x => x.Key, x => x.Value.Id, StringComparer.Ordinal), existingEvidence));
        await db.SaveChangesAsync(ct); return(map,new(created,reused));
    }

    // Same evidence generator for full imports and the bounded repair of pre-evidence catalogs.
    private static (string Type, string ExternalId)[] EvidenceKeys(GtfsRoute route) =>
        (string.IsNullOrWhiteSpace(route.AgencyId) ? Array.Empty<(string, string)>()
            : [("ROUTE_AGENCY", $"{route.RouteId}:{route.AgencyId}")])
        .Append(("ROUTE_ORIGIN_V1", $"{route.RouteId}:{RealtimeOrigin(route) ?? "UNKNOWN"}")).ToArray();

    internal static LinhaIdentidadeExterna[] PlanMissingRouteEvidence(IReadOnlyList<GtfsRoute> routes, Guid source,
        IReadOnlyDictionary<string, Guid> bindings, IReadOnlyList<LinhaIdentidadeExterna> existing)
    {
        var missing = new List<LinhaIdentidadeExterna>();
        foreach (var route in routes)
        {
            if (!bindings.TryGetValue(route.RouteId, out var line) || line == Guid.Empty)
                throw new InvalidDataException("Route binding missing.");
            foreach (var key in EvidenceKeys(route))
            {
                var peers = existing.Where(x => x.FonteEstruturalId == source && x.Tipo == key.Type
                    && x.ExternalId.StartsWith(route.RouteId + ":", StringComparison.Ordinal)).ToArray();
                if (peers.Length > 1 || peers.Any(x => x.LinhaId != line))
                    throw new InvalidDataException("Conflicting route metadata; explicit review required.");
                if (peers.Length == 1 && peers[0].ExternalId != key.ExternalId)
                {
                    var unknown = route.RouteId + ":UNKNOWN";
                    if (key.Type != "ROUTE_ORIGIN_V1" || peers[0].ExternalId != unknown
                        || key.ExternalId == unknown)
                        throw new InvalidDataException("Conflicting route metadata; explicit review required.");
                    peers[0].ExternalId = key.ExternalId;
                    peers[0].Justificativa = "Origem realtime confirmada por agência e tipo de rota do GTFS.";
                    continue;
                }
                if (peers.Length == 0) missing.Add(new() { Id = Guid.NewGuid(), FonteEstruturalId = source,
                    LinhaId = line, Tipo = key.Type, ExternalId = key.ExternalId });
            }
        }
        return missing.ToArray();
    }

    public async Task<RouteEvidenceJournal> ReconcileRouteEvidenceAsync(IReadOnlyList<GtfsRoute> routes,
        string feedSha256, bool apply, CancellationToken ct, Func<RouteEvidenceJournal, CancellationToken, Task>? prepareJournal = null)
    {
        if (routes.Count is < 1 or > 10 || routes.Select(r => r.RouteId).Distinct(StringComparer.Ordinal).Count() != routes.Count
            || routes.Any(r => string.IsNullOrWhiteSpace(r.AgencyId) || RealtimeOrigin(r) is null)
            || !System.Text.RegularExpressions.Regex.IsMatch(feedSha256, "^[a-f0-9]{64}$") || db.ChangeTracker.HasChanges() || apply && prepareJournal is null)
            throw new InvalidDataException("Invalid bounded route evidence scope.");
        await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
        if (!apply) await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY", ct);
        await db.Database.ExecuteSqlRawAsync("SET LOCAL statement_timeout='3s'; SET LOCAL lock_timeout='500ms'", ct);
        var source = await db.FontesEstruturais.AsNoTracking().SingleAsync(x => x.Codigo == SourceCode, ct);
        var ids = routes.Select(x => x.RouteId).ToArray();
        var links = await db.LinhasIdentidadesExternas.AsNoTracking().Include(x => x.Linha)
            .Where(x => x.FonteEstruturalId == source.Id && x.Tipo == "ROUTE_ID" && ids.Contains(x.ExternalId)).ToArrayAsync(ct);
        var bindings = new Dictionary<string, Guid>(StringComparer.Ordinal);
        foreach (var route in routes)
        {
            var found = links.Where(x => x.ExternalId == route.RouteId).ToArray();
            if (found.Length != 1 || found[0].Linha.Codigo != route.RouteShortName)
                throw new InvalidDataException("Route/catalog binding absent or ambiguous.");
            bindings.Add(route.RouteId, found[0].LinhaId);
        }
        // Prefix selection is bounded to at most ten explicit route identities, including wrong-owner evidence.
        var parameter = System.Linq.Expressions.Expression.Parameter(typeof(LinhaIdentidadeExterna), "x");
        System.Linq.Expressions.Expression predicate = System.Linq.Expressions.Expression.Constant(false);
        foreach (var id in ids)
            predicate = System.Linq.Expressions.Expression.OrElse(predicate,
                System.Linq.Expressions.Expression.Call(System.Linq.Expressions.Expression.Property(parameter, nameof(LinhaIdentidadeExterna.ExternalId)),
                    nameof(string.StartsWith), Type.EmptyTypes, System.Linq.Expressions.Expression.Constant(id + ":")));
        var filter = System.Linq.Expressions.Expression.Lambda<Func<LinhaIdentidadeExterna, bool>>(predicate, parameter);
        var before = await db.LinhasIdentidadesExternas.AsNoTracking().Where(x => x.FonteEstruturalId == source.Id
            && (x.Tipo == "ROUTE_AGENCY" || x.Tipo == "ROUTE_ORIGIN_V1")).Where(filter).ToArrayAsync(ct);
        var missing = PlanMissingRouteEvidence(routes, source.Id, bindings, before);
        foreach (var row in missing) row.Justificativa = "GTFS_ROUTE_EVIDENCE_V1:" + feedSha256;
        var journal = new RouteEvidenceJournal("GTFS_ROUTE_EVIDENCE_V1", feedSha256, source.Id, apply, routes.Select(r => r.RouteId).ToArray(),
            before.Select(RouteEvidenceRow.From).ToArray(), missing.Select(RouteEvidenceRow.From).ToArray());
        // Persist undo identities durably before committing; a prepared journal can safely
        // describe a transaction that later rolls back (undo verifies every row).
        if (prepareJournal is not null) await prepareJournal(journal, ct);
        if (apply)
        {
            db.LinhasIdentidadesExternas.AddRange(missing);
            await db.SaveChangesAsync(ct); await tx.CommitAsync(ct);
        }
        else await tx.RollbackAsync(ct);
        return journal;
    }

    private async Task<(Dictionary<(string,string), Sentido> Map, GtfsDatarioEntityCounts Counts)> PersistDirectionsAsync(
        GtfsDatarioImportPlan plan, FonteEstrutural source, IReadOnlyDictionary<string,Linha> lines, CancellationToken ct)
    {
        var keys=plan.Feed.Trips.Select(x=>(x.RouteId,x.DirectionId)).Distinct().ToArray();
        var externals=keys.Select(x=>$"{x.RouteId}:{x.DirectionId}").ToArray();
        var existing=(await db.SentidosIdentidadesExternas.Include(x=>x.Sentido)
            .Where(x=>x.FonteEstruturalId==source.Id&&x.Tipo=="GTFS_DIRECTION"&&externals.Contains(x.ExternalId)).ToArrayAsync(ct))
            .ToDictionary(x=>x.ExternalId,x=>x.Sentido,StringComparer.OrdinalIgnoreCase);
        var map=new Dictionary<(string,string),Sentido>();var created=0;var reused=0;
        foreach(var key in keys){var external=$"{key.RouteId}:{key.DirectionId}";
            if(!existing.TryGetValue(external,out var direction)){var names=plan.Feed.Trips.Where(x=>x.RouteId==key.RouteId&&x.DirectionId==key.DirectionId)
                    .Select(x=>x.TripHeadsign).Where(x=>x.Length>0).Distinct().ToArray();
                direction=new Sentido{Id=Guid.NewGuid(),LinhaId=lines[key.RouteId].Id,Nome=names.Length==1?names[0]:$"Direção {key.DirectionId}"};
                db.Sentidos.Add(direction);db.SentidosIdentidadesExternas.Add(new(){Id=Guid.NewGuid(),SentidoId=direction.Id,FonteEstruturalId=source.Id,Tipo="GTFS_DIRECTION",ExternalId=external});created++;}
            else reused++;map[key]=direction;}
        await db.SaveChangesAsync(ct);return(map,new(created,reused));
    }

    private async Task<(GtfsDatarioEntityCounts Patterns,GtfsDatarioEntityCounts Versions,GtfsDatarioEntityCounts Occurrences)> PersistPatternsAsync(
        GtfsDatarioImportPlan plan, FonteEstrutural source, ImportacaoEstrutural import,
        IReadOnlyDictionary<(string,string),Sentido> directions,
        IReadOnlyDictionary<string,Parada> stops, CancellationToken ct)
    {
        var keys=plan.Patterns.Select(x=>x.StructuralKey).ToArray();
        var identities=(await db.PadroesIdentidadesExternas.Include(x=>x.PadraoOperacional)
            .Where(x=>x.FonteEstruturalId==source.Id&&x.Tipo=="STRUCTURAL_KEY"&&keys.Contains(x.ExternalId)).ToArrayAsync(ct))
            .ToDictionary(x=>x.ExternalId,x=>x.PadraoOperacional,StringComparer.OrdinalIgnoreCase);
        var shapeIds=plan.Patterns.Select(x=>x.ShapeId).Distinct(StringComparer.Ordinal).ToArray();
        var shapeIdentities=(await db.PadroesIdentidadesExternas
            .Where(x=>x.FonteEstruturalId==source.Id&&x.Tipo=="SHAPE_ID"&&shapeIds.Contains(x.ExternalId)).ToArrayAsync(ct))
            .ToDictionary(x=>x.ExternalId,StringComparer.Ordinal);
        var pc=0;var pr=0;var vc=0;var vr=0;var oc=0;var oru=0;
        var versionIds = new HashSet<Guid>();
        foreach(var item in plan.Patterns)
        {
            if(!identities.TryGetValue(item.StructuralKey,out var pattern))
            { pattern=new PadraoOperacional{Id=Guid.NewGuid(),SentidoId=directions[(item.RouteId,item.DirectionId)].Id,
                Chave=item.StructuralKey,TipoServico="GTFS",NomePublico=item.Headsigns.FirstOrDefault()};
              db.PadroesOperacionais.Add(pattern);db.PadroesIdentidadesExternas.Add(new(){Id=Guid.NewGuid(),PadraoOperacionalId=pattern.Id,
                FonteEstruturalId=source.Id,Tipo="STRUCTURAL_KEY",ExternalId=item.StructuralKey});identities[item.StructuralKey]=pattern;pc++;await db.SaveChangesAsync(ct); }
            else pr++;
            if(shapeIdentities.TryGetValue(item.ShapeId,out var shapeIdentity))
            {
                if(shapeIdentity.PadraoOperacionalId!=pattern.Id)
                    throw new InvalidDataException($"SHAPE_ID associado a outro padrão: {item.ShapeId}.");
            }
            else
            {
                shapeIdentity=new PadraoIdentidadeExterna{Id=Guid.NewGuid(),PadraoOperacionalId=pattern.Id,
                    FonteEstruturalId=source.Id,Tipo="SHAPE_ID",ExternalId=item.ShapeId};
                db.PadroesIdentidadesExternas.Add(shapeIdentity);shapeIdentities[item.ShapeId]=shapeIdentity;
            }
            var version=await db.PadroesVersoes.SingleOrDefaultAsync(x=>x.PadraoOperacionalId==pattern.Id&&x.HashEstrutural==item.StructuralHash,ct);
            if(version is not null){vr++;versionIds.Add(version.Id);var count=await db.OcorrenciasParadasPadroes.CountAsync(x=>x.PadraoVersaoId==version.Id,ct);
                if(count!=item.Occurrences.Count)throw new InvalidDataException($"Versão idêntica com ocorrências inconsistentes: {item.StructuralKey}.");oru+=count;continue;}
            var number=(await db.PadroesVersoes.Where(x=>x.PadraoOperacionalId==pattern.Id).MaxAsync(x=>(int?)x.Numero,ct)??0)+1;
            version=new PadraoVersao{Id=Guid.NewGuid(),PadraoOperacionalId=pattern.Id,Numero=number,Geometria=item.Geometry,
                Topologia=item.Circular?TopologiasPadrao.Circular:TopologiasPadrao.Linear,ComprimentoMetros=item.ShapeDistanceMetres,
                HashEstrutural=item.StructuralHash,MetodoConstrucao="GTFS_DATARIO",Confianca=1,AlgoritmoVersao=AlgorithmVersion,
                ResultadoValidacao=ResultadosValidacaoPadrao.Valida,Relatorio=JsonSerializer.Serialize(new{item.RouteId,item.DirectionId,item.ShapeId,item.TripCount}),CriadoEmUtc=DateTimeOffset.UtcNow};
            db.PadroesVersoes.Add(version);versionIds.Add(version.Id);vc++;
            var max=item.ShapeDistanceMetres;
            db.OcorrenciasParadasPadroes.AddRange(item.Occurrences.Select((x,index)=>new OcorrenciaParadaPadrao{Id=Guid.NewGuid(),PadraoVersaoId=version.Id,
                ParadaId=stops[x.StopId].Id,Ordem=index+1,SourceSequence=x.StopSequence,
                PosicaoTracado=max>0&&x.ShapeDistTraveledMetros.HasValue?Math.Clamp(x.ShapeDistTraveledMetros.Value/max,0,1):0,
                DistanciaAcumuladaMetros=x.ShapeDistTraveledMetros??0,DistanciaDaLinhaMetros=0,SourceShapeDistTraveledMetros=x.ShapeDistTraveledMetros}));oc+=item.Occurrences.Count;
        }
        var roles = new[] { PapeisImportacaoPadrao.Membership, PapeisImportacaoPadrao.Geometria,
            PapeisImportacaoPadrao.Paradas, PapeisImportacaoPadrao.Metadados };
        var existingLinks = (await db.PadroesVersoesImportacoes
            .Where(x => x.ImportacaoEstruturalId == import.Id && versionIds.Contains(x.PadraoVersaoId))
            .Select(x => new { x.PadraoVersaoId, x.Papel }).ToArrayAsync(ct))
            .Select(x => (x.PadraoVersaoId, x.Papel)).ToHashSet();
        db.PadroesVersoesImportacoes.AddRange(versionIds.SelectMany(versionId => roles.Select(role => (versionId, role)))
            .Where(x => !existingLinks.Contains(x))
            .Select(x => new PadraoVersaoImportacao
            { PadraoVersaoId = x.versionId, ImportacaoEstruturalId = import.Id, Papel = x.role }));
        return(new(pc,pr),new(vc,vr),new(oc,oru));
    }

    private static string ContentHash(GtfsDatarioImportPlan plan)
    {
        var canonical = string.Join('\n', plan.Patterns.OrderBy(x => x.StructuralKey, StringComparer.Ordinal)
            .Select(x => $"{x.StructuralKey}|{x.StructuralHash}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
    }

    private static string? EmptyToNull(string value)=>value.Length==0?null:value;

    private static string? ConsorcioDe(GtfsDatarioPersistOptions options, string routeId) =>
        options.ConsorcioPorRouteId is not null
        && options.ConsorcioPorRouteId.TryGetValue(routeId, out var nome)
        && !string.IsNullOrWhiteSpace(nome) ? nome.Trim() : null;

    internal static string? RealtimeOrigin(GtfsRoute route)
    {
        // Publisher exceptions pinned to exact route + code + agency, not prefixes or all MOBI-Rio lines.
        var exception = (route.RouteId, route.RouteShortName, route.RouteType) is
            ("20000281130", "28", "700") or ("20000671130", "67", "700")
            or ("20000681130", "68", "700") or ("s0cv", "54", "700")
            or ("ss01", "91", "700") or ("ss02", "95", "700")
            or ("20000EXEC1110", "ESP01", "200");
        if (route.AgencyId == "20001")
        {
            if (route.RouteType == "702" || exception) return "BRT";
            return (route.RouteId, route.RouteShortName, route.RouteType) == ("O0634AAA0A", "634", "700")
                ? "BUS" : null;
        }
        if (route.AgencyId is "22002" or "22003" or "22004" or "22005" or "A2" or "B2")
            return route.RouteType is "700" or "200" ? "BUS" : null;
        return null;
    }
}

public sealed record RouteEvidenceRow(Guid Id, Guid LinhaId, Guid FonteEstruturalId, string Tipo, string ExternalId)
{
    public static RouteEvidenceRow From(LinhaIdentidadeExterna row) => new(row.Id, row.LinhaId, row.FonteEstruturalId, row.Tipo, row.ExternalId);
}
public sealed record RouteEvidenceJournal(string Version, string FeedSha256, Guid SourceId, bool Applied,
    string[] Routes, RouteEvidenceRow[] Before, RouteEvidenceRow[] Created);
