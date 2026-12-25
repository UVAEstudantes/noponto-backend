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

// Tabela da etapa de favoritos sincronizados. AlvoId estavel do
// cadastro, nunca so o codigo exibido. ApagadoEm e lapide de
// sincronizacao: favorito removido nao reaparece de outro aparelho.
public sealed class ContaFavorito
{
    public Guid Id { get; set; }
    public Guid ContaId { get; set; }
    public string TipoAlvo { get; set; } = "linha";
    public string AlvoId { get; set; } = "";
    public string? Modal { get; set; }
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
