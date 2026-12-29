using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace NoPonto.API.Configuration;

/// <summary>
/// Migrations no deploy: o executor roda este comando na imagem candidata,
/// antes de trocar a API. "verificar" só lista as pendentes; "aplicar"
/// confere a trava de operação destrutiva, pega advisory lock e aplica.
/// Migration aditiva sobe sozinha; destrutiva só com liberação explícita
/// em migrations-liberadas.txt, versionado junto do código.
/// Saída só com ids e status: nunca connection string nem valor de env.
/// </summary>
internal static partial class DeployMigrationsCommand
{
    internal const string Flag = "--deploy-migrations";
    internal const int CodigoDestrutivaBloqueada = 2;
    private const string ArquivoLiberadas = "migrations-liberadas.txt";

    internal static bool IsRequested(string[] args) => args.Contains(Flag);

    internal static async Task<int> ExecuteAsync(string[] args)
    {
        var modo = args.SkipWhile(a => a != Flag).Skip(1).FirstOrDefault();
        if (modo is not ("verificar" or "aplicar"))
        {
            Console.Error.WriteLine("Uso: --deploy-migrations verificar|aplicar");
            return 1;
        }

        try
        {
            var configuration = new ConfigurationBuilder()
                .AddEnvironmentVariables()
                .Build();
            var ambiente = configuration["ASPNETCORE_ENVIRONMENT"]
                ?? configuration["DOTNET_ENVIRONMENT"] ?? "Production";
            var postgres = EnvironmentIsolationConfiguration.ResolvePostgres(
                ambiente, key => configuration[key]);
            var connectionString = new NpgsqlConnectionStringBuilder
            {
                Host = postgres.Host,
                Port = postgres.Port,
                Database = postgres.Database,
                Username = postgres.User,
                Password = postgres.Password,
                ApplicationName = "noponto-deploy-migrations",
                // Falha rapido e nomeada em vez de pendurar ate o timeout
                // do executor do deploy. O Migrate do aplicar mantem os
                // 600 s configurados no EF abaixo.
                Timeout = 15,
                CommandTimeout = 30
            }.ConnectionString;

            // Teto interno do verificar: conectar e ler o historico nao
            // pode pendurar ate o timeout do executor. Aplicar nao usa o
            // token, porque o Migrate legitimo pode passar disso.
            using var limiteVerificar = new CancellationTokenSource(
                TimeSpan.FromSeconds(90));
            var token = modo == "verificar"
                ? limiteVerificar.Token
                : CancellationToken.None;
            await using var connection = new NpgsqlConnection(connectionString);
            Etapa("Migrations: conectando.");
            await connection.OpenAsync(token);
            Etapa("Migrations: conectado.");

            if (modo == "verificar")
            {
                // Verificar nao monta o modelo EF inteiro so para listar
                // pendentes: no servidor fraco, em pico, isso estourou o
                // timeout do deploy em 2026-12-29 mesmo sem migration nova.
                // Ids vem dos atributos da assembly e aplicadas da tabela
                // de historico, por SQL direto.
                Etapa("Migrations: listando declaradas na assembly.");
                var declaradas = IdsDeMigrationsDaAssembly();
                Etapa($"Migrations: {declaradas.Count} declaradas; " +
                      "lendo historico.");
                var pendentesLeves = CalcularPendentes(
                    declaradas,
                    await LerAplicadasAsync(connection, token));
                Console.WriteLine($"PENDENTES {pendentesLeves.Count}");
                foreach (var id in pendentesLeves)
                    Console.WriteLine($"PENDENTE {id}");
                return 0;
            }

            var options = new DbContextOptionsBuilder<TransporteDbContext>()
                .UseNpgsql(connection, npgsql =>
                {
                    npgsql.UseNetTopologySuite();
                    npgsql.CommandTimeout(600);
                })
                .Options;
            await using var db = new TransporteDbContext(options);

            var pendentes = (await db.Database.GetPendingMigrationsAsync()).ToList();
            Console.WriteLine($"PENDENTES {pendentes.Count}");
            foreach (var id in pendentes)
                Console.WriteLine($"PENDENTE {id}");
            if (pendentes.Count == 0 || modo == "verificar")
                return 0;

            var liberadas = LerLiberadas(Path.Combine(AppContext.BaseDirectory, ArquivoLiberadas));
            var bloqueadas = MigrationsDestrutivas(db, pendentes)
                .Where(id => !liberadas.Contains(id))
                .ToList();
            if (bloqueadas.Count > 0)
            {
                foreach (var id in bloqueadas)
                    Console.Error.WriteLine(
                        $"Migration destrutiva sem liberacao: {id}. " +
                        $"Libere em {ArquivoLiberadas} com o id e o motivo, ou aplique manualmente.");
                return CodigoDestrutivaBloqueada;
            }

            // Lock de sessão: duas migrations nunca rodam ao mesmo tempo.
            // A conexão fica aberta durante o Migrate, então o lock vale
            // para a aplicação inteira e cai sozinho se o processo morrer.
            await using (var lockCommand = new NpgsqlCommand(
                "SELECT pg_try_advisory_lock(hashtext('noponto-deploy-migrations'))", connection))
            {
                if (await lockCommand.ExecuteScalarAsync() is not true)
                {
                    Console.Error.WriteLine("Outra aplicacao de migrations esta em andamento.");
                    return 1;
                }
            }

            // Reconfere dentro do lock: quem esperou não reaplica nada.
            pendentes = (await db.Database.GetPendingMigrationsAsync()).ToList();
            if (pendentes.Count == 0)
            {
                Console.WriteLine("Nenhuma migration pendente dentro do lock.");
                return 0;
            }

            await db.Database.MigrateAsync();
            foreach (var id in pendentes)
                Console.WriteLine($"APLICADA {id}");
            return 0;
        }
        catch (Exception ex)
        {
            // Tipo apenas: mensagem do provider pode conter credencial.
            Console.Error.WriteLine($"Falha nas migrations do deploy: {ex.GetType().Name}");
            return 1;
        }
    }

    /// <summary>Ids de migration declarados na assembly, em ordem.</summary>
    internal static List<string> IdsDeMigrationsDaAssembly() =>
        typeof(TransporteDbContext).Assembly.GetTypes()
            .Select(tipo => tipo.GetCustomAttributes(typeof(MigrationAttribute), false)
                .Cast<MigrationAttribute>().FirstOrDefault()?.Id)
            .Where(id => id is not null)
            .Select(id => id!)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToList();

    // Etapa com flush imediato: com a saida em pipe, sem flush o log do
    // deploy fica mudo e um passo lento parece travamento sem pista.
    private static void Etapa(string mensagem)
    {
        Console.WriteLine(mensagem);
        Console.Out.Flush();
    }

    private static async Task<HashSet<string>> LerAplicadasAsync(
        NpgsqlConnection connection, CancellationToken token)
    {
        var aplicadas = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            await using var command = new NpgsqlCommand(
                "SELECT \"MigrationId\" FROM \"__EFMigrationsHistory\"", connection);
            await using var reader = await command.ExecuteReaderAsync(token);
            while (await reader.ReadAsync(token))
                aplicadas.Add(reader.GetString(0));
        }
        catch (PostgresException ex) when (ex.SqlState == "42P01")
        {
            // Banco novo, sem historico: tudo esta pendente.
        }
        return aplicadas;
    }

    /// <summary>Pendentes = declaradas na assembly e fora do historico.</summary>
    internal static List<string> CalcularPendentes(
        List<string> declaradas, HashSet<string> aplicadas) =>
        declaradas.Where(id => !aplicadas.Contains(id)).ToList();

    /// <summary>Ids pendentes cujo SQL gerado contém operação destrutiva.</summary>
    internal static List<string> MigrationsDestrutivas(TransporteDbContext db, List<string> pendentes)
    {
        var migrator = db.GetService<IMigrator>();
        var todas = db.Database.GetMigrations().ToList();
        var destrutivas = new List<string>();
        foreach (var id in pendentes)
        {
            var indice = todas.IndexOf(id);
            var anterior = indice > 0 ? todas[indice - 1] : null;
            var script = migrator.GenerateScript(anterior, id, MigrationsSqlGenerationOptions.Default);
            if (ContemOperacaoDestrutiva(script))
                destrutivas.Add(id);
        }
        return destrutivas;
    }

    internal static HashSet<string> LerLiberadas(string caminho)
    {
        var liberadas = new HashSet<string>(StringComparer.Ordinal);
        if (!File.Exists(caminho))
            return liberadas;
        foreach (var linha in File.ReadAllLines(caminho))
        {
            var texto = linha.Trim();
            if (texto.Length == 0 || texto.StartsWith('#'))
                continue;
            // Formato: <MigrationId> # motivo da liberacao
            var id = texto.Split('#', 2)[0].Trim();
            if (id.Length > 0)
                liberadas.Add(id);
        }
        return liberadas;
    }

    /// <summary>
    /// Operações que apagam ou mudam dado existente. Criar tabela, coluna,
    /// índice e constraint nova não entra: é o caminho aditivo normal.
    /// Literais e comentários saem antes da leitura para um texto gravado
    /// numa migration não disparar a trava por engano.
    /// </summary>
    internal static bool ContemOperacaoDestrutiva(string script)
    {
        var limpo = LiteralRegex().Replace(script, "''");
        limpo = ComentarioRegex().Replace(limpo, " ");
        return DestrutivaRegex().IsMatch(limpo);
    }

    [GeneratedRegex(@"'(?:[^']|'')*'", RegexOptions.Singleline)]
    private static partial Regex LiteralRegex();

    [GeneratedRegex(@"--[^\n]*|/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex ComentarioRegex();

    [GeneratedRegex(
        @"\bDROP\s+(TABLE|COLUMN|CONSTRAINT|TYPE|SEQUENCE|VIEW|FUNCTION|SCHEMA)\b" +
        @"|\bRENAME\s+(TO|COLUMN)\b|\bRENAME\s+\""[^\""]+\""\s+TO\b" +
        @"|\bALTER\s+COLUMN\b[^;]*\bTYPE\b" +
        @"|\bALTER\s+COLUMN\b[^;]*\bSET\s+NOT\s+NULL\b" +
        @"|\bTRUNCATE\b|\bDELETE\s+FROM\b",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex DestrutivaRegex();
}
