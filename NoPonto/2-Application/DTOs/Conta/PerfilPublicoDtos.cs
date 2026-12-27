namespace NoPonto.Application.DTOs.Conta;

// Perfil publico opcional da conta. Publico ligado exige NomePerfil
// e expoe nomePerfil e instagram em GET /perfis/{nomeExibicao};
// desligado, a rota publica responde 404 generico e os campos
// guardados nao aparecem para ninguem. AvatarTipo e "iniciais" ou
// "opcao"; com "opcao", AvatarOpcao e obrigatorio e vale onibus,
// vlt, trem, barca ou ponto. AvatarCor e hexadecimal #RRGGBB.
// O avatar aparece junto das avaliacoes da pessoa com o perfil
// publico ou privado, porque nao carrega dado pessoal.
// MostrarFavoritosPublico e escolha separada de ligar o perfil:
// nasce desligado e so expoe os favoritos com o perfil publico
// ligado. Nulo no pedido mantem o valor guardado, para versao do
// app que ainda nao conhece o campo nao desligar a escolha.
public sealed record SalvarPerfilPublicoRequest(
    bool Publico, string? NomePerfil, string? Instagram,
    string? AvatarTipo, string? AvatarCor, string? AvatarOpcao,
    bool? MostrarFavoritosPublico = null,
    // Banner e cor do banner do cabecalho: nulo mantem o
    // guardado, para app antigo nao resetar a escolha. Ids
    // fechados: banner baia/ceu/busao/trilhos/farol, cor
    // dourado/azul/verde/turquesa/roxo/coral.
    string? Banner = null, string? CorBanner = null);

// Perfil como a propria conta ve e edita, publico ou privado.
// TrocaNomeObrigatoria avisa que a moderacao mandou trocar o nome
// de exibicao e que avaliar esta bloqueado ate trocar.
public sealed record MeuPerfilPublicoDto(
    bool Publico, string? NomeExibicao, string? NomePerfil,
    string? Instagram, string AvatarTipo, string AvatarCor,
    string? AvatarOpcao, bool TrocaNomeObrigatoria,
    bool MostrarFavoritosPublico,
    string Banner, string CorBanner);

// Favorito como aparece no perfil publico de outra pessoa: so o
// que identifica a linha ou parada na tela (tipo do alvo, codigo,
// modal e nome quando guardados). Nunca o id interno do favorito,
// a ordem, as datas nem o AlvoId estavel da sincronizacao.
public sealed record FavoritoPublicoDto(
    string TipoAlvo, string? Codigo, string? Modal, string? Nome);

// Perfil como qualquer pessoa ve na rota publica. So o que a conta
// escolheu mostrar: nunca login, nunca id da conta nem data exata
// de cadastro. Favoritos so vem preenchido com o perfil publico
// ligado e MostrarFavoritosPublico ligado; nos outros casos a
// lista vem vazia (perfil privado nem chega aqui, responde 404).
public sealed record PerfilPublicoDto(
    string NomeExibicao, string NomePerfil, string? Instagram,
    string AvatarTipo, string AvatarCor, string? AvatarOpcao,
    string MembroDesdeMesAno, int Avaliacoes,
    IReadOnlyList<FavoritoPublicoDto> Favoritos,
    // Conquistas reais da conta (desbloqueadas, destaque, XP,
    // nivel, banner e cor), so porque o perfil esta publico.
    ConquistasPublicasDto Conquistas);
