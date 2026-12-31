namespace NoPonto.Application.GPS;

public sealed class GpsPollingOptions
{
    public const string Secao = "GpsPolling";

    public int    IntervaloSegundos              { get; set; } = 20;
    public int    IntervaloBrtSegundos           { get; set; } = 20;
    public int    TtlAtivoSegundos               { get; set; } = 40;
    public int    TtlRecenteSegundos             { get; set; } = 180;
    public int    TtlLinhaSegundos               { get; set; } = 180;
    public double VelocidadeMaximaKmh            { get; set; } = 90;
    /// <summary>Margem de instabilidade da projeção, não deslocamento do veículo.</summary>
    public double ToleranciaProjecaoMetros       { get; set; } = 50;
    public int    JanelaVelocidadeLeituras        { get; set; } = 3;
    public double DistanciaMaximaRotaMetros       { get; set; } = 250;
    public int    GrauParalelismoEnriquecimento   { get; set; } = 20;
    public int    GrauParalelismoViagemObservada  { get; set; } = 20;
    /// <summary>
    /// Teto só da transação durável estado+outbox. Leitura/enriquecimento
    /// continuam no grau acima; 20 COMMITs simultâneos só enfileiram fsync
    /// no SSD fraco sem aumentar vazão.
    /// </summary>
    public int    MaxTransacoesDuraveisViagem     { get; set; } = 4;
    /// <summary>Group commit local da transação durável, em microssegundos.</summary>
    public int    CommitDelayViagemMicrossegundos { get; set; } = 10_000;
    /// <summary>Transações ativas mínimas para o Postgres aplicar o delay.</summary>
    public int    CommitSiblingsViagem            { get; set; } = 2;
    /// <summary>
    /// Batch writer: escritas duraveis ja decididas de varios veiculos
    /// compartilham uma transacao/commit. Rollback sem deploy via
    /// GpsPolling__BatchViagemHabilitado=false.
    /// </summary>
    public bool   BatchViagemHabilitado           { get; set; } = true;
    /// <summary>Veiculos por transacao do batch writer.</summary>
    public int    TamanhoLoteViagem               { get; set; } = 50;
    /// <summary>Janela para juntar veiculos no lote, em ms.</summary>
    public int    JanelaLoteViagemMs              { get; set; } = 25;
    public int    MaxIdadeGpsSegundos             { get; set; } = 300;
    /// <summary>
    /// Intervalo máximo entre snapshots duráveis não semânticos da viagem.
    /// 600s: checkpoint é só posição, Redis quente/AOF cobre o recente e
    /// passagem/identidade persistem na hora pelo caminho semântico; 180s
    /// gerava transação durável à toa sob I/O saturado. Valor menor ou
    /// igual a zero ativa o modo conservador (persiste toda posição
    /// elegível). Ambiente pode sobrescrever via
    /// GpsPolling__CheckpointViagemSegundos.
    /// </summary>
    public int    CheckpointViagemSegundos        { get; set; } = 600;
    /// <summary>Ativação controlada; ausente/false preserva o fluxo anterior.</summary>
    public bool MudancaOperacionalHabilitada { get; set; } = false;

    /// <summary>
    /// Velocidade mínima em km/h para considerar o bearing do veículo confiável.
    /// </summary>
    public double VelocidadeMinimaBearingKmh { get; set; } = 3;

    /// <summary>
    /// Número de ciclos consecutivos sem encontrar uma rota antes de descartar
    /// o último itinerário confirmado.
    /// </summary>
    public int MaxCiclosSemRota { get; set; } = 3;

    public int TtlSegundos
    {
        get => TtlAtivoSegundos;
        set => TtlAtivoSegundos = value;
    }

    /// <summary>
    /// Habilita a coleta de histórico de passagens para ML.
    /// </summary>
    public bool HistoricoHabilitado { get; set; } = true;

    /// <summary>
    /// Se true, enriquece todos os veículos via PostGIS independente de
    /// terem assinantes no SignalR. Aumenta carga no banco mas coleta
    /// histórico de todas as linhas para o ML.
    /// </summary>
    public bool EnriquecerTodasLinhas { get; set; } = false;
}

/// <summary>
/// Feature flag isolada do ambiente. Somente o literal booleano "true" habilita
/// o matching em lote; valor ausente, inválido ou false mantém o fluxo individual.
/// </summary>
public sealed class GpsMatchingBatchOptions
{
    public bool Enabled { get; init; }
    public bool CombinadoSetBasedEnabled { get; init; }
    internal int TamanhoChunk { get; init; } = 100;

    public static GpsMatchingBatchOptions FromConfiguration(
        string? value,
        string? combinadoSetBased = null) => new()
        {
            Enabled = bool.TryParse(value, out var enabled) && enabled,
            CombinadoSetBasedEnabled = bool.TryParse(combinadoSetBased, out var setBased) && setBased
        };
}
