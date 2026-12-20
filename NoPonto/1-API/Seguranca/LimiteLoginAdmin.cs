namespace NoPonto.API.Seguranca;

// Limite de tentativas do login do painel, por IP: 5 senhas erradas em
// 15 minutos bloqueiam novas tentativas por 15 minutos, dobrando a cada
// bloqueio seguinte (30, depois 60, teto) enquanto nao houver um login
// certo. Sucesso apaga o historico do IP. Soma ao rate limiting geral das
// rotas administrativas, que limita requisicoes mas nao distingue senha
// errada de acerto.
//
// Estado em memoria, limitado: painel tem um usuario so e o processo e
// unico, entao nao vale tabela nem Redis para isto; reiniciar a API zera os
// bloqueios, aceitavel com o teto global administrativo de pe. O IP vem de
// RemoteIpAddress, que o middleware de proxy ja reescreve com o
// X-Forwarded-For quando Seguranca:CONFIAR_PROXY esta ligado; sem confiar
// no proxy, vale o IP da conexao e o header e ignorado.
// Ajustes no ambiente: SEGURANCA__LOGIN_ADMIN_MAX_FALHAS,
// SEGURANCA__LOGIN_ADMIN_JANELA_MINUTOS e
// SEGURANCA__LOGIN_ADMIN_BLOQUEIO_MINUTOS.
public sealed class LimiteLoginAdmin
{
    // Teto de IPs acompanhados ao mesmo tempo. Cheio, entram os novos
    // derrubando quem esta parado ha mais tempo sem bloqueio vigente.
    private const int MaxIpsAcompanhados = 4096;
    private const int MaxBloqueiosEscalados = 3;

    private readonly int _maxFalhas;
    private readonly TimeSpan _janela;
    private readonly TimeSpan _bloqueioBase;
    private readonly object _trava = new();
    private readonly Dictionary<string, Estado> _porIp = new(StringComparer.Ordinal);

    public LimiteLoginAdmin(IConfiguration configuration)
    {
        _maxFalhas = Math.Clamp(
            Positivo(configuration["Seguranca:LOGIN_ADMIN_MAX_FALHAS"]
                ?? configuration["Seguranca:LoginAdminMaxFalhas"], 5), 1, 100);
        _janela = TimeSpan.FromMinutes(Math.Clamp(
            Positivo(configuration["Seguranca:LOGIN_ADMIN_JANELA_MINUTOS"]
                ?? configuration["Seguranca:LoginAdminJanelaMinutos"], 15), 1, 1440));
        _bloqueioBase = TimeSpan.FromMinutes(Math.Clamp(
            Positivo(configuration["Seguranca:LOGIN_ADMIN_BLOQUEIO_MINUTOS"]
                ?? configuration["Seguranca:LoginAdminBloqueioMinutos"], 15), 1, 1440));
    }

    // Bloqueio vigente do IP, se houver. Consultar antes de conferir a
    // senha: bloqueado nao gasta PBKDF2 e nem a senha certa entra.
    public bool Bloqueado(string ip, DateTimeOffset agora, out TimeSpan espera)
    {
        lock (_trava)
        {
            espera = TimeSpan.Zero;
            if (!_porIp.TryGetValue(ip, out var estado)) return false;
            if (estado.BloqueadoAte <= agora) return false;
            espera = estado.BloqueadoAte - agora;
            return true;
        }
    }

    // Registra uma senha errada. Devolve quanto falta de bloqueio quando
    // esta falha fecha o limite e o IP entra em bloqueio; null nas demais.
    public TimeSpan? RegistrarFalha(string ip, DateTimeOffset agora)
    {
        lock (_trava)
        {
            var estado = ObterOuCriar(ip, agora);
            estado.UltimoUso = agora;
            // Falha durante o bloqueio nao estende nem conta: o controller
            // nem chega aqui bloqueado, mas a guarda mantem a regra local.
            if (estado.BloqueadoAte > agora) return estado.BloqueadoAte - agora;

            while (estado.Falhas.Count > 0 && estado.Falhas.Peek() <= agora - _janela)
                estado.Falhas.Dequeue();
            estado.Falhas.Enqueue(agora);
            if (estado.Falhas.Count < _maxFalhas) return null;

            // Escala so vale com bloqueios recentes: um dia sem bloquear
            // volta ao bloqueio base.
            if (agora - estado.UltimoBloqueio > TimeSpan.FromHours(24))
                estado.BloqueiosSeguidos = 0;
            estado.BloqueiosSeguidos = Math.Min(
                estado.BloqueiosSeguidos + 1, MaxBloqueiosEscalados);
            var duracao = _bloqueioBase * (1 << (estado.BloqueiosSeguidos - 1));
            estado.BloqueadoAte = agora + duracao;
            estado.UltimoBloqueio = agora;
            estado.Falhas.Clear();
            return duracao;
        }
    }

    // Login certo zera falhas e escala do IP.
    public void RegistrarSucesso(string ip)
    {
        lock (_trava)
            _porIp.Remove(ip);
    }

    private Estado ObterOuCriar(string ip, DateTimeOffset agora)
    {
        if (_porIp.TryGetValue(ip, out var estado)) return estado;
        if (_porIp.Count >= MaxIpsAcompanhados) AbrirEspaco(agora);
        estado = new Estado { UltimoUso = agora };
        _porIp[ip] = estado;
        return estado;
    }

    // Mantem o dicionario no teto: primeiro sai quem ja nao bloqueia nem
    // tem falha na janela; se todos bloqueiam, sai o bloqueio que vence
    // antes. Rotacao de IP nao infla a memoria do servidor.
    private void AbrirEspaco(DateTimeOffset agora)
    {
        var parados = _porIp
            .Where(par => par.Value.BloqueadoAte <= agora
                && (par.Value.Falhas.Count == 0
                    || par.Value.Falhas.Peek() <= agora - _janela)
                && agora - par.Value.UltimoBloqueio > TimeSpan.FromHours(24))
            .Select(par => par.Key)
            .ToList();
        foreach (var chave in parados) _porIp.Remove(chave);
        while (_porIp.Count >= MaxIpsAcompanhados)
        {
            var vitima = _porIp
                .OrderBy(par => par.Value.BloqueadoAte > agora ? 1 : 0)
                .ThenBy(par => par.Value.BloqueadoAte > agora
                    ? par.Value.BloqueadoAte
                    : par.Value.UltimoUso)
                .First().Key;
            _porIp.Remove(vitima);
        }
    }

    private static int Positivo(string? valor, int padrao) =>
        int.TryParse(valor, out var numero) && numero > 0 ? numero : padrao;

    private sealed class Estado
    {
        public Queue<DateTimeOffset> Falhas { get; } = new();
        public DateTimeOffset BloqueadoAte { get; set; }
        public DateTimeOffset UltimoBloqueio { get; set; } = DateTimeOffset.MinValue;
        public DateTimeOffset UltimoUso { get; set; }
        public int BloqueiosSeguidos { get; set; }
    }
}
