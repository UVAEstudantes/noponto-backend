namespace NoPonto.Application.DTOs.Conta;

// Perfil publico opcional da conta. Publico ligado exige NomePerfil
// e expoe nomePerfil e instagram em GET /perfis/{nomeExibicao};
// desligado, a rota publica responde 404 generico e os campos
// guardados nao aparecem para ninguem. AvatarTipo e "iniciais" ou
// "opcao"; com "opcao", AvatarOpcao e obrigatorio e vale onibus,
// vlt, trem, barca ou ponto. AvatarCor e hexadecimal #RRGGBB.
// O avatar aparece junto das avaliacoes da pessoa com o perfil
// publico ou privado, porque nao carrega dado pessoal.
public sealed record SalvarPerfilPublicoRequest(
    bool Publico, string? NomePerfil, string? Instagram,
    string? AvatarTipo, string? AvatarCor, string? AvatarOpcao);

// Perfil como a propria conta ve e edita, publico ou privado.
// TrocaNomeObrigatoria avisa que a moderacao mandou trocar o nome
// de exibicao e que avaliar esta bloqueado ate trocar.
public sealed record MeuPerfilPublicoDto(
    bool Publico, string? NomeExibicao, string? NomePerfil,
    string? Instagram, string AvatarTipo, string AvatarCor,
    string? AvatarOpcao, bool TrocaNomeObrigatoria);

// Perfil como qualquer pessoa ve na rota publica. So o que a conta
// escolheu mostrar: nunca login, nunca id da conta, nunca data
// exata de cadastro nem favoritos.
public sealed record PerfilPublicoDto(
    string NomeExibicao, string NomePerfil, string? Instagram,
    string AvatarTipo, string AvatarCor, string? AvatarOpcao,
    string MembroDesdeMesAno, int Avaliacoes);
