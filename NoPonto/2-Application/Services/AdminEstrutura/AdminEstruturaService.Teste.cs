using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NoPonto.Application.DTOs.EstruturaAdmin;
using NoPonto.Domain.Entities;

namespace NoPonto.Application.AdminEstrutura;

// Ativacao em teste de versao de padrao: a versao entra como atual
// por tempo limitado (padrao 10 minutos) e, sem confirmacao, volta
// sozinha para a anterior. O estado do teste mora no proprio
// PadraoOperacional, entao sobrevive a restart; a expiracao roda num
// worker periodico barato e tambem de forma preguicosa nas leituras
// e escritas do padrao. O app nao muda: ele so le VersaoAtualId, e
// veiculo em viagem segue na versao antiga pela histerese existente.
public sealed partial class AdminEstruturaService
{
    internal const int DuracaoTestePadraoMinutos = 10;
    internal const int DuracaoTesteMinimaMinutos = 1;
    internal const int DuracaoTesteMaximaMinutos = 60;

    internal static int ValidarDuracaoTeste(int? duracaoMinutos)
    {
        var duracao = duracaoMinutos ?? DuracaoTestePadraoMinutos;
        if (duracao is < DuracaoTesteMinimaMinutos or > DuracaoTesteMaximaMinutos)
            throw Erro(400,
                $"duracaoMinutos deve ficar entre {DuracaoTesteMinimaMinutos} " +
                $"e {DuracaoTesteMaximaMinutos}.",
                "duracao_invalida");
        return duracao;
    }

    internal static TestePadraoAdminResposta? MontarTeste(
        Guid? testeVersaoId, Guid? testeVersaoAnteriorId,
        DateTimeOffset? iniciadoEmUtc, DateTimeOffset? expiraEmUtc) =>
        testeVersaoId.HasValue && iniciadoEmUtc.HasValue && expiraEmUtc.HasValue
            ? new TestePadraoAdminResposta(testeVersaoId.Value, testeVersaoAnteriorId,
                iniciadoEmUtc.Value, expiraEmUtc.Value)
            : null;

    // Encerrar o teste sem confirmar (recusar ou expirar) so volta a
    // versao anterior se a atual ainda e a versao em teste. Se outro
    // caminho trocou a atual durante o teste (importacao, por
    // exemplo), a troca nova fica e so o teste e limpo.
    internal static bool DeveReverterTeste(Guid? versaoAtualId, Guid testeVersaoId) =>
        versaoAtualId == testeVersaoId;

    public async Task<PadraoDetalheEstruturaAdminResposta> AtivarTesteVersaoAsync(
        Guid padraoOperacionalId, Guid versaoId,
        AtivarTesteVersaoPadraoAdminRequest body, string? ator,
        CancellationToken ct = default)
    {
        var justificativa = ValidarJustificativa(body.Justificativa);
        var duracao = ValidarDuracaoTeste(body.DuracaoMinutos);
        var agora = _clock.GetUtcNow();
        await ExpirarTestesVencidosAsync(agora,
            padraoOperacionalId: padraoOperacionalId, ct: ct);

        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var (padrao, linhaId) = await TravarPadraoAsync(padraoOperacionalId, ct);
        if (padrao.TesteVersaoId.HasValue)
            throw Erro(409,
                "Ja ha uma ativacao em teste vigente neste padrao; confirme, " +
                "recuse ou espere expirar antes de ativar outra.",
                "teste_em_andamento");
        if (padrao.VersaoAtualId != body.VersaoEsperadaId)
            throw Erro(409,
                "A versao atual do padrao mudou desde a leitura; recarregue e tente de novo.",
                "versao_desatualizada");
        var versao = await db.PadroesVersoes.SingleOrDefaultAsync(x =>
            x.Id == versaoId && x.PadraoOperacionalId == padraoOperacionalId, ct)
            ?? throw Erro(404, "Versao nao encontrada neste padrao.", "versao_nao_encontrada");
        if (versao.ResultadoValidacao == ResultadosValidacaoPadrao.Rejeitada)
            throw Erro(409, "Versao rejeitada nao pode ser ativada em teste.",
                "versao_rejeitada");
        if (versao.Id == padrao.VersaoAtualId)
            throw Erro(409, "Esta versao ja e a atual do padrao.", "versao_ja_atual");

        var anteriorId = padrao.VersaoAtualId;
        var antes = EstadoTesteJson(padrao);
        // Rascunho em teste vira versao valida publicada, como na
        // publicacao direta; recusar nao desfaz esse registro. Grava
        // antes de a versao virar a atual, na mesma transacao: o
        // trigger TR_PadroesVersoes_Imutavel bloqueia UPDATE em versao
        // que ja e a atual, e num SaveChanges unico a ordem dos
        // UPDATEs do lote nao e garantida.
        if (versao.ResultadoValidacao == ResultadosValidacaoPadrao.Pendente)
            versao.ResultadoValidacao = ResultadosValidacaoPadrao.Valida;
        versao.PublicadoEmUtc ??= agora;
        await db.SaveChangesAsync(ct);
        padrao.VersaoAtualId = versao.Id;
        padrao.TesteVersaoId = versao.Id;
        padrao.TesteVersaoAnteriorId = anteriorId;
        padrao.TesteIniciadoEmUtc = agora;
        padrao.TesteExpiraEmUtc = agora.AddMinutes(duracao);
        padrao.UpdatedAt = DateTime.UtcNow;
        RegistrarAuditoriaTeste(padrao, linhaId, versao.Id,
            AcoesAuditoriaAdminEstrutura.VersaoTesteAtivada, ValidarAtor(ator),
            anteriorId, versao.Id, antes, EstadoTesteJson(padrao), justificativa, agora);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return await BuscarPadraoAsync(padraoOperacionalId, ct);
    }

    // Torna definitiva a versao em teste: limpa o teste e grava os
    // overrides do diff, como a publicacao direta faria.
    public async Task<PadraoDetalheEstruturaAdminResposta> ConfirmarTesteAsync(
        Guid padraoOperacionalId, DecisaoTestePadraoAdminRequest body, string? ator,
        CancellationToken ct = default)
    {
        var justificativa = ValidarJustificativa(body.Justificativa);
        var agora = _clock.GetUtcNow();
        await ExpirarTestesVencidosAsync(agora,
            padraoOperacionalId: padraoOperacionalId, ct: ct);

        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var (padrao, linhaId) = await TravarPadraoAsync(padraoOperacionalId, ct);
        var testeVersaoId = padrao.TesteVersaoId
            ?? throw Erro(409, "Nao ha ativacao em teste vigente neste padrao.",
                "sem_teste_em_andamento");
        if (padrao.VersaoAtualId != testeVersaoId)
            throw Erro(409,
                "A versao atual mudou durante o teste; recarregue e decida de novo.",
                "versao_desatualizada");

        var anteriorId = padrao.TesteVersaoAnteriorId;
        var antes = EstadoTesteJson(padrao);
        var ocorrenciasAnteriores = anteriorId.HasValue
            ? await OcorrenciasDaVersaoAsync(anteriorId.Value, ct) : [];
        var ocorrenciasNovas = await OcorrenciasDaVersaoAsync(testeVersaoId, ct);
        LimparTeste(padrao);
        await GravarOverridesAsync(padrao.Id, ocorrenciasAnteriores, ocorrenciasNovas,
            justificativa, ator, ct);
        RegistrarAuditoriaTeste(padrao, linhaId, testeVersaoId,
            AcoesAuditoriaAdminEstrutura.VersaoTesteConfirmada, ValidarAtor(ator),
            testeVersaoId, testeVersaoId, antes, EstadoTesteJson(padrao),
            justificativa, agora);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return await BuscarPadraoAsync(padraoOperacionalId, ct);
    }

    // Recusa o teste: volta a versao anterior guardada. Se a atual
    // mudou por outro caminho durante o teste, so limpa o teste.
    public async Task<PadraoDetalheEstruturaAdminResposta> RecusarTesteAsync(
        Guid padraoOperacionalId, DecisaoTestePadraoAdminRequest body, string? ator,
        CancellationToken ct = default)
    {
        var justificativa = ValidarJustificativa(body.Justificativa);
        var agora = _clock.GetUtcNow();
        await ExpirarTestesVencidosAsync(agora,
            padraoOperacionalId: padraoOperacionalId, ct: ct);

        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var (padrao, linhaId) = await TravarPadraoAsync(padraoOperacionalId, ct);
        var testeVersaoId = padrao.TesteVersaoId
            ?? throw Erro(409, "Nao ha ativacao em teste vigente neste padrao.",
                "sem_teste_em_andamento");

        var antes = EstadoTesteJson(padrao);
        var revertido = EncerrarTesteSemConfirmar(padrao);
        RegistrarAuditoriaTeste(padrao, linhaId, testeVersaoId,
            AcoesAuditoriaAdminEstrutura.VersaoTesteRecusada, ValidarAtor(ator),
            testeVersaoId, padrao.VersaoAtualId, antes,
            EstadoTesteJson(padrao, revertido), justificativa, agora);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return await BuscarPadraoAsync(padraoOperacionalId, ct);
    }

    // Expira testes vencidos sem confirmacao, voltando cada padrao
    // para a versao anterior guardada. Consulta so linhas em teste
    // vencidas (indice parcial), com teto por chamada; cada padrao
    // expira na propria transacao, com a linha travada. Falha num
    // padrao nao segura os demais: o erro sobe no fim da varredura.
    public async Task<int> ExpirarTestesVencidosAsync(
        DateTimeOffset agora, int limite = 50,
        Guid? padraoOperacionalId = null, Guid? linhaId = null,
        CancellationToken ct = default)
    {
        var vencidos = await ConsultaTestesVencidos(agora, padraoOperacionalId, linhaId)
            .Take(limite).ToListAsync(ct);

        var expirados = 0;
        Exception? primeiraFalha = null;
        foreach (var id in vencidos)
        {
            try
            {
                if (await ExpirarTesteDoPadraoAsync(id, agora, ct)) expirados++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                primeiraFalha ??= ex;
                db.ChangeTracker.Clear();
            }
        }
        if (primeiraFalha is not null) throw primeiraFalha;
        return expirados;
    }

    internal IQueryable<Guid> ConsultaTestesVencidos(
        DateTimeOffset agora, Guid? padraoOperacionalId = null, Guid? linhaId = null)
    {
        var query = db.PadroesOperacionais.AsNoTracking()
            .Where(x => x.TesteExpiraEmUtc != null && x.TesteExpiraEmUtc <= agora);
        if (padraoOperacionalId.HasValue)
            query = query.Where(x => x.Id == padraoOperacionalId.Value);
        if (linhaId.HasValue)
            query = query.Where(x => x.Sentido.LinhaId == linhaId.Value);
        return query.OrderBy(x => x.TesteExpiraEmUtc).ThenBy(x => x.Id)
            .Select(x => x.Id);
    }

    private async Task<bool> ExpirarTesteDoPadraoAsync(
        Guid padraoOperacionalId, DateTimeOffset agora, CancellationToken ct)
    {
        await using var transacao = await db.Database.BeginTransactionAsync(ct);
        var padrao = await db.PadroesOperacionais
            .FromSqlInterpolated(
                $"SELECT * FROM \"PadroesOperacionais\" WHERE \"Id\" = {padraoOperacionalId} FOR UPDATE")
            .SingleOrDefaultAsync(ct);
        if (padrao is not null) await db.Entry(padrao).ReloadAsync(ct);
        // Confirmado, recusado ou ja expirado por outra via entre a
        // listagem e a trava: nada a fazer.
        if (padrao?.TesteVersaoId is not { } testeVersaoId
            || padrao.TesteExpiraEmUtc is not { } expiraEmUtc || expiraEmUtc > agora)
        {
            await transacao.CommitAsync(ct);
            return false;
        }
        var linhaId = await db.Sentidos.AsNoTracking()
            .Where(x => x.Id == padrao.SentidoId).Select(x => x.LinhaId)
            .SingleAsync(ct);
        var antes = EstadoTesteJson(padrao);
        var revertido = EncerrarTesteSemConfirmar(padrao);
        RegistrarAuditoriaTeste(padrao, linhaId, testeVersaoId,
            AcoesAuditoriaAdminEstrutura.VersaoTesteExpirada,
            AtoresAdminEstrutura.Sistema,
            testeVersaoId, padrao.VersaoAtualId, antes,
            EstadoTesteJson(padrao, revertido), null, agora);
        await db.SaveChangesAsync(ct);
        await transacao.CommitAsync(ct);
        return true;
    }

    // Volta para a anterior guardada quando a atual ainda e a versao
    // em teste; divergindo, preserva a atual e so limpa o teste.
    private static bool EncerrarTesteSemConfirmar(PadraoOperacional padrao)
    {
        var revertido = padrao.TesteVersaoId.HasValue
            && DeveReverterTeste(padrao.VersaoAtualId, padrao.TesteVersaoId.Value);
        if (revertido) padrao.VersaoAtualId = padrao.TesteVersaoAnteriorId;
        LimparTeste(padrao);
        return revertido;
    }

    private static void LimparTeste(PadraoOperacional padrao)
    {
        padrao.TesteVersaoId = null;
        padrao.TesteVersaoAnteriorId = null;
        padrao.TesteIniciadoEmUtc = null;
        padrao.TesteExpiraEmUtc = null;
        padrao.UpdatedAt = DateTime.UtcNow;
    }

    private async Task<IReadOnlyList<Guid>> OcorrenciasDaVersaoAsync(
        Guid versaoId, CancellationToken ct) =>
        await db.OcorrenciasParadasPadroes.AsNoTracking()
            .Where(x => x.PadraoVersaoId == versaoId)
            .OrderBy(x => x.Ordem).Select(x => x.ParadaId).ToListAsync(ct);

    private static string EstadoTesteJson(PadraoOperacional padrao, bool? revertido = null) =>
        JsonSerializer.Serialize(new
        {
            versaoAtualId = padrao.VersaoAtualId,
            teste = padrao.TesteVersaoId.HasValue
                ? new
                {
                    versaoId = padrao.TesteVersaoId,
                    versaoAnteriorId = padrao.TesteVersaoAnteriorId,
                    iniciadoEmUtc = padrao.TesteIniciadoEmUtc,
                    expiraEmUtc = padrao.TesteExpiraEmUtc
                }
                : null,
            revertido
        });

    // PadraoVersaoAnteriorId e a versao atual antes da acao e
    // PadraoVersaoNovaId a atual depois dela, como nas demais
    // acoes de versao da auditoria.
    private void RegistrarAuditoriaTeste(
        PadraoOperacional padrao, Guid linhaId, Guid testeVersaoId,
        string acao, string ator, Guid? versaoAnteriorId, Guid? versaoNovaId,
        string antes, string depois, string? justificativa, DateTimeOffset agora)
    {
        db.AuditoriaAdminEstrutura.Add(new AuditoriaAdminEstrutura
        {
            Id = Guid.NewGuid(),
            CriadoEmUtc = agora,
            Ator = ator,
            Acao = acao,
            EntidadeTipo = "PADRAO_VERSAO",
            EntidadeId = testeVersaoId,
            LinhaId = linhaId,
            PadraoOperacionalId = padrao.Id,
            PadraoVersaoAnteriorId = versaoAnteriorId,
            PadraoVersaoNovaId = versaoNovaId,
            Antes = antes,
            Depois = depois,
            Justificativa = justificativa
        });
    }
}
