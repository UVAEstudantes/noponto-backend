namespace NoPonto.Application.DTOs.Conta;

// Conquistas da conta: o estado que antes morava so no aparelho
// (conquistados, destaque de ate 3, banner e cor do banner) passa
// a morar na conta. XP e nivel sao calculados no servidor a
// partir do catalogo fechado, nunca aceitos do cliente: o cliente
// manda ids, o servidor soma. A sincronizacao e por uniao:
// conquista ja guardada nunca sai porque um aparelho mandou uma
// lista menor, entao logar num aparelho novo nao perde progresso.
// Id fora do catalogo (app mais novo que o servidor, ou lixo) nao
// e guardado e volta em Ignoradas, sem derrubar o resto da
// sincronizacao.
public sealed record SincronizarConquistasRequest(
    IReadOnlyList<string>? Conquistados,
    // Nulo mantem o destaque guardado; lista vazia limpa. So
    // entram ids ja desbloqueados (neste pedido ou antes), ate 3,
    // na ordem enviada.
    IReadOnlyList<string>? Destaque = null,
    // Nulo mantem o guardado. Ids fechados do catalogo do app.
    string? Banner = null,
    string? CorBanner = null);

// Raridade de uma conquista: percentual das contas ativas que a
// desbloquearam. Abaixo da amostra minima o status e
// "ainda_medindo" e percentual/faixa vem nulos: com pouca conta o
// percentual seria ruido e ainda entregaria quantas contas tem.
// Faixa: comum >= 50%, incomum >= 25%, raro >= 10%, epico >= 3%,
// lendario < 3%.
public sealed record RaridadeConquistaDto(
    string Status, double? Percentual, string? Faixa,
    int AmostraMinima);

public sealed record ConquistaDesbloqueadaDto(
    string Id, int Xp, DateTimeOffset DesbloqueadaEm,
    RaridadeConquistaDto Raridade);

// Estado completo da propria conta, para o app trocar o estado
// local por este sem perder nada: conquistadas, destaque, XP,
// nivel calculado (com titulo e XP do proximo nivel, nulo no
// nivel maximo), banner e cor do banner.
public sealed record MinhasConquistasDto(
    IReadOnlyList<ConquistaDesbloqueadaDto> Conquistadas,
    IReadOnlyList<string> Destaque,
    int Xp, int Nivel, string TituloNivel, int? XpProximoNivel,
    string Banner, string CorBanner,
    IReadOnlyList<string> Ignoradas);

// Conquista como aparece no perfil publico de outra pessoa: id,
// XP e raridade, sem data de desbloqueio.
public sealed record ConquistaPublicaDto(
    string Id, int Xp, RaridadeConquistaDto Raridade);

// Bloco de conquistas do perfil publico. So existe com o perfil
// publico ligado (a rota ja responde 404 com ele desligado);
// perfil privado nao expoe conquista, XP, nivel, banner nem
// destaque para ninguem.
public sealed record ConquistasPublicasDto(
    IReadOnlyList<ConquistaPublicaDto> Conquistadas,
    IReadOnlyList<string> Destaque,
    int Xp, int Nivel, string TituloNivel, int? XpProximoNivel,
    string Banner, string CorBanner);

// Raridade do catalogo inteiro, para a tela de conquistas mostrar
// tambem nas ainda nao desbloqueadas. So agregado: nenhum id de
// conta, nenhum total de contas.
public sealed record RaridadeItemDto(
    string Id, double? Percentual, string? Faixa);

public sealed record RaridadesConquistasDto(
    string Status, int AmostraMinima,
    IReadOnlyList<RaridadeItemDto> Conquistas);
