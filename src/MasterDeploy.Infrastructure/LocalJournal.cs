using MasterDeploy.Application;
using MasterDeploy.Domain;
using Microsoft.Data.Sqlite;

namespace MasterDeploy.Infrastructure;

public sealed class LocalJournal : IOperationJournal
{
    private readonly string connectionString;
    private const int SchemaVersion = 1;

    public LocalJournal(string path)
    {
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString();
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "PRAGMA user_version;";
        var version = (long)command.ExecuteScalar()!;
        if (version > SchemaVersion)
            throw new InvalidDataException("Versão do histórico incompatível com esta aplicação.");
        if (version == 0)
        {
            command.CommandText = """
                CREATE TABLE simulation_event (
                    seq INTEGER PRIMARY KEY,
                    operation_id TEXT NOT NULL,
                    at TEXT NOT NULL,
                    state INTEGER NOT NULL,
                    step INTEGER,
                    detail TEXT NOT NULL
                ) STRICT;
                CREATE INDEX simulation_event_by_operation ON simulation_event(operation_id, seq);
                PRAGMA user_version = 1;
                """;
            command.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    public void Append(OperationEvent entry)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO simulation_event(operation_id, at, state, step, detail)
            VALUES ($id, $at, $state, $step, $detail);
            """;
        command.Parameters.AddWithValue("$id", entry.Id.ToString("D"));
        command.Parameters.AddWithValue("$at", entry.At.ToString("O"));
        command.Parameters.AddWithValue("$state", (int)entry.State);
        command.Parameters.AddWithValue("$step", entry.Step is { } step ? (int)step : DBNull.Value);
        command.Parameters.AddWithValue("$detail", entry.Detail);
        command.ExecuteNonQuery();
    }

    public IReadOnlyList<OperationEvent> Read(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT operation_id, at, state, step, detail FROM simulation_event ORDER BY seq DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var entries = new List<OperationEvent>();
        while (reader.Read())
        {
            entries.Add(new OperationEvent(Guid.Parse(reader.GetString(0)),
                DateTimeOffset.ParseExact(reader.GetString(1), "O", null), (OperationState)reader.GetInt32(2),
                reader.IsDBNull(3) ? null : (OperationStep)reader.GetInt32(3), reader.GetString(4)));
        }
        return entries;
    }

    public int MarkInterrupted()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO simulation_event(operation_id, at, state, step, detail)
            SELECT operation_id, $at, $interrupted, step, 'Aplicação encerrada durante a simulação.'
            FROM simulation_event
            WHERE state = $running AND seq IN (SELECT MAX(seq) FROM simulation_event GROUP BY operation_id);
            """;
        command.Parameters.AddWithValue("$at", DateTimeOffset.UtcNow.ToString("O"));
        command.Parameters.AddWithValue("$interrupted", (int)OperationState.Interrupted);
        command.Parameters.AddWithValue("$running", (int)OperationState.Running);
        return command.ExecuteNonQuery();
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString) { DefaultTimeout = 5 };
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }
}
