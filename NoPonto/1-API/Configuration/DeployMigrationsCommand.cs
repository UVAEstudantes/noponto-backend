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
                ApplicationName = "noponto-deploy-migrations"
            }.ConnectionString;

            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync();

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
