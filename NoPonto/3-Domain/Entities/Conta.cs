namespace NoPonto.Domain.Entities;

// Conta opcional com nick e senha. Ao apagar, a linha fica como
// registro anonimo (soft delete hibrido): nick, senha e codigo saem,
// sessoes/favoritos/avaliacoes sao apagados de verdade e o nick fica
// reservado em tabela separada. Nada pessoal recuperavel permanece.
public sealed class ContaUsuario
{
    public Guid Id { get; set; }
    public string? Nick { get; set; }
    public string? NickNormalizado { get; set; }
    // Nome publico, separado do login: e o que aparece para outras
    // pessoas (avaliacoes). O nick e so login e nunca e exibido.
    // Conta antiga fica com null ate definir o nome. A caixa digitada
    // fica em NomeExibicao; a unicidade usa a forma normalizada
    // (minusculas, sem acento).
    public string? NomeExibicao { get; set; }
    public string? NomeExibicaoNormalizado { get; set; }
    public string? SenhaHash { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset? UltimoAcessoEm { get; set; }
    public DateTimeOffset? ApagadaEm { get; set; }
}

public sealed class ContaSessao
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    // SHA-256 do token opaco; o token puro so existe no aparelho.
    public string TokenHash { get; set; } = "";
    public Guid? InstalacaoId { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset UltimoUsoEm { get; set; }
    public DateTimeOffset ExpiraEm { get; set; }
    public DateTimeOffset? RevogadoEm { get; set; }
}

// Nick de conta apagada fica reservado por 12 meses para outra pessoa
// nao pegar o mesmo nome e se passar pela conta antiga.
public sealed class NickReservado
{
    public string NickNormalizado { get; set; } = "";
    public DateTimeOffset ReservadoAte { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
}

// Tabela da proxima etapa (recuperacao), criada junto para nao gerar
// migration nova so para isso. Guarda apenas SHA-256 do codigo longo.
public sealed class ContaCodigoRecuperacao
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    public string CodigoHash { get; set; } = "";
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset? UsadoEm { get; set; }
    public DateTimeOffset? RevogadoEm { get; set; }
}

// Favoritos sincronizados. AlvoId e o linhaId estavel do cadastro,
// nunca so o codigo exibido; Codigo/Nome/ModalId guardam o que o app
// mostra sem precisar recarregar o cadastro. ApagadoEm e lapide de
// sincronizacao: favorito removido nao reaparece de outro aparelho.
// CriadoEm guarda quando a pessoa adicionou (adicionadaEm do app).
public sealed class ContaFavorito
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    public string TipoAlvo { get; set; } = "linha";
    public string AlvoId { get; set; } = "";
    public string? Codigo { get; set; }
    public string? Nome { get; set; }
    public string? Modal { get; set; }
    public string? ModalId { get; set; }
    public int Ordem { get; set; }
    public long Versao { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }
    public DateTimeOffset? ApagadoEm { get; set; }
}

// Tabela da etapa de avaliacoes. AlvoId obrigatorio e estavel evita
// duplicata com coluna nula no indice unico.
public sealed class ContaAvaliacao
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    public string TipoAlvo { get; set; } = "linha";
    public string AlvoId { get; set; } = "";
    public string? Modal { get; set; }
    public int Nota { get; set; }
    public string? Etiquetas { get; set; }
    public DateTimeOffset CriadoEm { get; set; }
    public DateTimeOffset AtualizadoEm { get; set; }
    public DateTimeOffset? ApagadoEm { get; set; }
}
