using System.Data;
using Microsoft.EntityFrameworkCore;
using NoPonto.Domain.Entities;

namespace NoPonto.Data.Repositories;

public sealed record GtfsDatarioPublicationEntry(
    Guid PadraoOperacionalId,
    Guid? VersaoAnteriorId,
    Guid VersaoNovaId,
    string StructuralHash);

public sealed record GtfsDatarioPublicationManifest(
    Guid ImportacaoEstruturalId,
    DateTimeOffset PublicadoEmUtc,
    IReadOnlyList<GtfsDatarioPublicationEntry> Entries);

public sealed class GtfsDatarioPublicationService(TransporteDbContext db)
{
    private static readonly string[] RequiredRoles =
    [
        PapeisImportacaoPadrao.Membership,
        PapeisImportacaoPadrao.Geometria,
        PapeisImportacaoPadrao.Paradas,
        PapeisImportacaoPadrao.Metadados
    ];

    // O escopo vem dos vinculos desta importacao. Importacao completa passa a
    // quantidade esperada para continuar detectando padrao faltante; pacote
    // escopado publica somente as rotas que trouxe.
    public async Task<GtfsDatarioPublicationManifest> PrepararAsync(
        Guid importacaoEstruturalId, int? quantidadePadroesEsperada = null,
        CancellationToken ct = default)
    {
        var candidates = await ValidateAndReadCandidatesAsync(importacaoEstruturalId, ct);
        if (quantidadePadroesEsperada is not null && candidates.Length != quantidadePadroesEsperada)
            throw new InvalidDataException(
                $"Importação com {candidates.Length} padrões elegíveis; esperados {quantidadePadroesEsperada}.");
        return new(importacaoEstruturalId, DateTimeOffset.UtcNow,
            candidates.OrderBy(x => x.PatternId).Select(x => new GtfsDatarioPublicationEntry(
                x.PatternId, x.CurrentVersionId, x.NewVersionId, x.StructuralHash)).ToArray());
    }

    public Task PublicarAsync(GtfsDatarioPublicationManifest manifest, CancellationToken ct = default) =>
        AplicarAsync(manifest, reverter: false, transacaoAtual: false, ct);

    public Task PublicarNaTransacaoAtualAsync(
        GtfsDatarioPublicationManifest manifest, CancellationToken ct = default) =>
        AplicarAsync(manifest, reverter: false, transacaoAtual: true, ct);

    public Task ReverterAsync(GtfsDatarioPublicationManifest manifest, CancellationToken ct = default) =>
        AplicarAsync(manifest, reverter: true, transacaoAtual: false, ct);

    public Task ReverterNaTransacaoAtualAsync(
        GtfsDatarioPublicationManifest manifest, CancellationToken ct = default) =>
        AplicarAsync(manifest, reverter: true, transacaoAtual: true, ct);

    private async Task AplicarAsync(GtfsDatarioPublicationManifest manifest, bool reverter,
        bool transacaoAtual, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ValidateManifestShape(manifest);
        if (transacaoAtual && db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Publicação escopada exige transação ativa.");
        await using var transaction = transacaoAtual ? null
            : await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
        try
        {
            var candidates = await ValidateAndReadCandidatesAsync(manifest.ImportacaoEstruturalId, ct);
            ValidateManifestCandidates(manifest, candidates);
            foreach (var entry in manifest.Entries)
            {
                var affected = reverter
                    ? await db.Database.ExecuteSqlInterpolatedAsync($@"
                        UPDATE ""PadroesOperacionais""
                        SET ""VersaoAtualId"" = {entry.VersaoAnteriorId}
                        WHERE ""Id"" = {entry.PadraoOperacionalId}
                          AND ""VersaoAtualId"" = {entry.VersaoNovaId}", ct)
                    : await db.Database.ExecuteSqlInterpolatedAsync($@"
                        UPDATE ""PadroesOperacionais""
                        SET ""VersaoAtualId"" = {entry.VersaoNovaId}
                        WHERE ""Id"" = {entry.PadraoOperacionalId}
                          AND ""VersaoAtualId"" IS NOT DISTINCT FROM {entry.VersaoAnteriorId}", ct);
                if (affected != 1)
                    throw new DBConcurrencyException(reverter
                        ? $"Rollback concorrente divergente para PadraoOperacional {entry.PadraoOperacionalId}."
                        : $"Ponteiro concorrente divergente para PadraoOperacional {entry.PadraoOperacionalId}.");
            }
            if (transaction is not null) await transaction.CommitAsync(ct);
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

    private async Task<Candidate[]> ValidateAndReadCandidatesAsync(Guid importId, CancellationToken ct)
    {
        var import = await db.ImportacoesEstruturais.AsNoTracking()
            .Include(x => x.FonteEstrutural).SingleOrDefaultAsync(x => x.Id == importId, ct)
            ?? throw new InvalidDataException($"Importação estrutural {importId} inexistente.");
        if (import.FonteEstrutural.Codigo != GtfsDatarioPlanPersister.SourceCode
            || import.AlgoritmoVersao is not (GtfsDatarioPlanPersister.AlgorithmVersion
                or GtfsDatarioPlanPersister.ScopedAlgorithmVersion)
            || import.Status != StatusImportacaoEstrutural.Concluida)
            throw new InvalidDataException("Importação não é uma operação Data.Rio concluída e elegível.");

        var links = await db.PadroesVersoesImportacoes.AsNoTracking()
            .Where(x => x.ImportacaoEstruturalId == importId)
            .Select(x => new
            {
                x.PadraoVersaoId,
                x.Papel,
                PatternId = x.PadraoVersao.PadraoOperacionalId,
                CurrentVersionId = x.PadraoVersao.PadraoOperacional.VersaoAtualId,
                Modal = x.PadraoVersao.PadraoOperacional.Sentido.Linha.Modal.Nome,
                x.PadraoVersao.HashEstrutural,
                x.PadraoVersao.AlgoritmoVersao,
                x.PadraoVersao.ResultadoValidacao
            }).ToArrayAsync(ct);
        if (links.Length == 0)
            throw new InvalidDataException("Importação sem padrões vinculados.");
        if (links.Any(x => x.Modal is not ("Ônibus" or "BRT")))
            throw new InvalidDataException("A publicação Data.Rio contém padrão fora dos modais Ônibus e BRT.");

        var patternIds = links.Select(x => x.PatternId).Distinct().ToArray();
        var identities = await db.PadroesIdentidadesExternas.AsNoTracking()
            .Where(x => x.FonteEstruturalId == import.FonteEstruturalId
                && x.Tipo == "STRUCTURAL_KEY" && patternIds.Contains(x.PadraoOperacionalId))
            .Select(x => new { PatternId = x.PadraoOperacionalId, x.ExternalId })
            .ToArrayAsync(ct);
        if (identities.GroupBy(x => x.PatternId).Any(x => x.Count() != 1)
            || patternIds.Any(id => identities.All(x => x.PatternId != id)))
            throw new InvalidDataException("Identidade STRUCTURAL_KEY inconsistente para padrão Data.Rio.");

        var result = new List<Candidate>(patternIds.Length);
        foreach (var patternLinks in links.GroupBy(x => x.PatternId))
        {
            var versions = patternLinks.GroupBy(x => x.PadraoVersaoId).ToArray();
            if (versions.Length != 1)
                throw new InvalidDataException(
                    $"Padrão {patternLinks.Key} possui {versions.Length} versões elegíveis.");
            var version = versions[0];
            var sample = version.First();
            if (sample.AlgoritmoVersao != GtfsDatarioPlanPersister.AlgorithmVersion)
                throw new InvalidDataException($"Algoritmo inválido na versão {sample.PadraoVersaoId}.");
            if (sample.ResultadoValidacao != ResultadosValidacaoPadrao.Valida
                || string.IsNullOrWhiteSpace(sample.HashEstrutural))
                throw new InvalidDataException($"Versão estruturalmente inválida: {sample.PadraoVersaoId}.");
            var roles = version.Select(x => x.Papel).ToHashSet(StringComparer.Ordinal);
            if (RequiredRoles.Any(x => !roles.Contains(x)))
                throw new InvalidDataException($"Proveniência incompleta na versão {sample.PadraoVersaoId}.");
            result.Add(new(patternLinks.Key, sample.CurrentVersionId, sample.PadraoVersaoId,
                sample.HashEstrutural));
        }
        return result.ToArray();
    }

    private static void ValidateManifestShape(GtfsDatarioPublicationManifest manifest)
    {
        if (manifest.ImportacaoEstruturalId == Guid.Empty || manifest.Entries.Count == 0)
            throw new InvalidDataException("Manifesto de publicação vazio ou inválido.");
        if (manifest.Entries.Any(x => x.PadraoOperacionalId == Guid.Empty || x.VersaoNovaId == Guid.Empty
            || string.IsNullOrWhiteSpace(x.StructuralHash)))
            throw new InvalidDataException("Manifesto contém entrada inválida.");
        if (manifest.Entries.GroupBy(x => x.PadraoOperacionalId).Any(x => x.Count() != 1))
            throw new InvalidDataException("Manifesto contém padrão duplicado.");
    }

    private static void ValidateManifestCandidates(
        GtfsDatarioPublicationManifest manifest, IReadOnlyCollection<Candidate> candidates)
    {
        if (manifest.Entries.Count != candidates.Count)
            throw new InvalidDataException("Manifesto não contém exatamente o escopo da importação.");
        var expected = candidates.ToDictionary(x => x.PatternId);
        foreach (var entry in manifest.Entries)
        {
            if (!expected.TryGetValue(entry.PadraoOperacionalId, out var candidate)
                || candidate.NewVersionId != entry.VersaoNovaId
                || !string.Equals(candidate.StructuralHash, entry.StructuralHash, StringComparison.Ordinal))
                throw new InvalidDataException($"Manifesto divergente para padrão {entry.PadraoOperacionalId}.");
        }
    }

    private sealed record Candidate(
        Guid PatternId, Guid? CurrentVersionId, Guid NewVersionId, string StructuralHash);
}
