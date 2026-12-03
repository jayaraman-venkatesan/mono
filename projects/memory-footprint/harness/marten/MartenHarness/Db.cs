using Marten;
using Npgsql;

namespace MartenHarness;

public static class Db
{
    // db.sh runs PostgreSQL with trust auth on this port.
    const string DefaultConnection = "Host=127.0.0.1;Port=54329;Database=marten;Username=postgres;SSL Mode=Disable";

    public static string Connection => Environment.GetEnvironmentVariable("MF_CONNECTION") ?? DefaultConnection;

    /// <summary>Marten's defaults for 9.x, plus the harness's two types.</summary>
    public static DocumentStore Store(string connection, string schema) => DocumentStore.For(options =>
    {
        options.Connection(connection);
        options.DatabaseSchemaName = schema;
        options.Events.AddEventType<GrainEvent>();
        options.Schema.For<GrainDocument>();
    });

    public static async Task DropSchemaAsync(string connection, string schema) =>
        await ExecuteAsync(connection, $"drop schema if exists {schema} cascade");

    /// <summary>A store on an empty schema, with every table and function created.</summary>
    public static async Task<DocumentStore> FreshStoreAsync(string connection, string schema)
    {
        await DropSchemaAsync(connection, schema);
        var store = Store(connection, schema);
        await store.Storage.ApplyAllConfiguredChangesToDatabaseAsync();
        return store;
    }

    /// <summary>
    /// Cuts every stream in the schema back to <paramref name="version"/> events, so each
    /// benchmark iteration starts from the same database state.
    /// </summary>
    public static Task ResetStreamsAsync(string connection, string schema, long version) => ExecuteAsync(connection,
        $"delete from {schema}.mt_events where version > {version}; " +
        $"update {schema}.mt_streams set version = {version} where version > {version}");

    public static async Task<long> ScalarAsync(string connection, string sql)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var command = new NpgsqlCommand(sql, conn);
        return Convert.ToInt64(await command.ExecuteScalarAsync());
    }

    static async Task ExecuteAsync(string connection, string sql)
    {
        await using var conn = new NpgsqlConnection(connection);
        await conn.OpenAsync();
        await using var command = new NpgsqlCommand(sql, conn);
        await command.ExecuteNonQueryAsync();
    }
}
