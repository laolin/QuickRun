using System.ComponentModel;
using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace QuickRun;

internal sealed class HistoryStore
{
    private readonly string connectionString;
    private readonly Lock writer = new();
    private readonly long ownerStart;

    public HistoryStore(string folder)
    {
        Directory.CreateDirectory(folder);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "history.db"), Pooling = false, DefaultTimeout = 5
        }.ToString();
        using var current = Process.GetCurrentProcess();
        ownerStart = current.StartTime.ToUniversalTime().Ticks;
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS runs (
                run_id TEXT PRIMARY KEY, task_id TEXT NOT NULL COLLATE NOCASE, name TEXT NOT NULL,
                cwd TEXT NOT NULL, log_path TEXT NOT NULL, started INTEGER NOT NULL, state TEXT NOT NULL,
                ended INTEGER, duration INTEGER, exit_code INTEGER, note TEXT,
                truncated INTEGER NOT NULL, incomplete INTEGER NOT NULL,
                owner INTEGER NOT NULL, owner_start INTEGER NOT NULL
            );
            CREATE INDEX IF NOT EXISTS runs_recent ON runs(started DESC, run_id DESC);
            CREATE INDEX IF NOT EXISTS runs_task ON runs(task_id, started DESC, run_id DESC);
            """;
        command.ExecuteNonQuery();
        Recover(db);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        try { db.Open(); return db; }
        catch { db.Dispose(); throw; }
    }

    private static void Recover(SqliteConnection db)
    {
        using var query = db.CreateCommand();
        query.CommandText = "SELECT DISTINCT owner,owner_start FROM runs WHERE ended IS NULL AND state <> 'Interrupted'";
        var missing = new List<(int Id, long Started)>();
        using (var rows = query.ExecuteReader())
        {
            while (rows.Read())
            {
                int id = rows.GetInt32(0);
                long started = rows.GetInt64(1);
                try
                {
                    using var owner = Process.GetProcessById(id);
                    if (owner.StartTime.ToUniversalTime().Ticks == started && !owner.HasExited) continue;
                }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
                catch (Win32Exception) { continue; } // Cannot disprove ownership in another session.
                missing.Add((id, started));
            }
        }
        foreach (var owner in missing)
        {
            using var update = db.CreateCommand();
            update.CommandText = """
                UPDATE runs SET state='Interrupted', incomplete=(log_path <> ''),
                    note='管理程序异常退出。重新发布前请检查上次部署结果。'
                WHERE owner=$id AND owner_start=$started AND ended IS NULL AND state <> 'Interrupted'
                """;
            update.Parameters.AddWithValue("$id", owner.Id);
            update.Parameters.AddWithValue("$started", owner.Started);
            update.ExecuteNonQuery();
        }
    }

    public void Save(RunInfo run)
    {
        lock (writer)
        {
            using var db = Open();
            using var command = db.CreateCommand();
            command.CommandText = """
                INSERT INTO runs(run_id,task_id,name,cwd,log_path,started,state,ended,duration,
                    exit_code,note,truncated,incomplete,owner,owner_start)
                VALUES($id,$task,$name,$cwd,$path,$start,$state,$end,$duration,
                    $code,$note,$truncated,$incomplete,$owner,$ownerStart)
                ON CONFLICT(run_id) DO UPDATE SET state=excluded.state, ended=excluded.ended,
                    duration=excluded.duration, exit_code=excluded.exit_code, note=excluded.note,
                    truncated=excluded.truncated, incomplete=excluded.incomplete
                WHERE runs.ended IS NULL AND runs.state <> 'Interrupted'
                """;
            void Add(string key, object? value) => command.Parameters.AddWithValue(key, value ?? DBNull.Value);
            Add("$id", run.RunId);
            Add("$task", run.TaskId);
            Add("$name", run.Name);
            Add("$cwd", run.Cwd);
            Add("$path", run.LogPath);
            Add("$start", run.Started.ToUnixTimeMilliseconds());
            Add("$state", run.State.ToString());
            Add("$end", run.Ended?.ToUnixTimeMilliseconds());
            Add("$duration", run.DurationMs);
            Add("$code", run.ExitCode);
            Add("$note", run.Note);
            Add("$truncated", run.Truncated);
            Add("$incomplete", run.Incomplete);
            Add("$owner", Environment.ProcessId);
            Add("$ownerStart", ownerStart);
            command.ExecuteNonQuery();
        }
    }

    // The history tab shows completed runs. Live status always comes from TaskManager.
    public List<RunInfo> Query(string filter = "", DateTime? day = null, RunState? state = null,
        int offset = 0, int limit = 101, bool latestPerTask = false)
    {
        using var db = Open();
        using var query = db.CreateCommand();
        var where = new List<string> { "(ended IS NOT NULL OR state='Interrupted')" };
        if (!string.IsNullOrWhiteSpace(filter))
        {
            where.Add("(instr(lower(task_id), lower($filter)) > 0 OR instr(lower(name), lower($filter)) > 0)");
            query.Parameters.AddWithValue("$filter", filter.Trim());
        }
        if (day.HasValue)
        {
            var date = DateTime.SpecifyKind(day.Value.Date, DateTimeKind.Local);
            where.Add("started >= $from AND started < $to");
            query.Parameters.AddWithValue("$from", new DateTimeOffset(date).ToUnixTimeMilliseconds());
            query.Parameters.AddWithValue("$to", new DateTimeOffset(date.AddDays(1)).ToUnixTimeMilliseconds());
        }
        if (state.HasValue)
        {
            where.Add("state = $state");
            query.Parameters.AddWithValue("$state", state.ToString());
        }

        string clause = string.Join(" AND ", where);
        const string order = "started DESC, run_id DESC";
        if (latestPerTask)
        {
            query.CommandText = $"""
                SELECT {Fields} FROM (
                    SELECT {Fields}, row_number() OVER (PARTITION BY task_id ORDER BY {order}) AS rn
                    FROM runs WHERE {clause}
                ) WHERE rn=1
                """;
        }
        else
        {
            query.CommandText = $"SELECT {Fields} FROM runs WHERE {clause} ORDER BY {order} LIMIT $limit OFFSET $offset";
            query.Parameters.AddWithValue("$limit", limit);
            query.Parameters.AddWithValue("$offset", offset);
        }
        return Read(query);
    }

    private const string Fields = "run_id,task_id,name,cwd,log_path,started,state,ended,duration,exit_code,note,truncated,incomplete";

    internal List<(string Id, int Pid, long Started)> ActiveOwners()
    {
        using var db = Open();
        using var query = db.CreateCommand();
        query.CommandText = "SELECT run_id,owner,owner_start FROM runs WHERE ended IS NULL AND state <> 'Interrupted'";
        using var rows = query.ExecuteReader();
        var result = new List<(string, int, long)>();
        while (rows.Read()) result.Add((rows.GetString(0), rows.GetInt32(1), rows.GetInt64(2)));
        return result;
    }

    internal RunInfo? FindRun(string id, bool recover = false)
    {
        using var db = Open();
        if (recover) Recover(db);
        using var query = db.CreateCommand();
        query.CommandText = $"SELECT {Fields} FROM runs WHERE run_id=$id";
        query.Parameters.AddWithValue("$id", id);
        return Read(query).SingleOrDefault();
    }

    private static List<RunInfo> Read(SqliteCommand query)
    {
        using var reader = query.ExecuteReader();
        var result = new List<RunInfo>();
        while (reader.Read())
        {
            DateTimeOffset Time(int position) => DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(position)).ToLocalTime();
            result.Add(new(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetString(3),
                reader.GetString(4), Time(5), Enum.Parse<RunState>(reader.GetString(6)),
                reader.IsDBNull(7) ? null : Time(7), reader.IsDBNull(8) ? null : reader.GetInt64(8),
                reader.IsDBNull(9) ? null : reader.GetInt32(9), reader.IsDBNull(10) ? null : reader.GetString(10),
                reader.GetBoolean(11), reader.GetBoolean(12)));
        }
        return result;
    }
}
