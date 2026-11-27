using System.Runtime.InteropServices;
using System.Text;

sealed class Database
{
    private readonly object gate = new();
    private readonly string path;

    public Database(string path, string schema)
    {
        this.path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(this.path)!);
        using var connection = new Sqlite(this.path);
        connection.Script(schema);
    }

    public T Read<T>(Func<Sqlite, T> operation)
    {
        lock (gate)
        {
            using var connection = new Sqlite(path);
            return operation(connection);
        }
    }

    public T Write<T>(Func<Sqlite, T> operation) => Read(connection =>
    {
        connection.Script("BEGIN IMMEDIATE");
        try
        {
            var result = operation(connection);
            connection.Script("COMMIT");
            return result;
        }
        catch
        {
            connection.Script("ROLLBACK");
            throw;
        }
    });
}

sealed class Row(Dictionary<string, object?> values)
{
    public int Int(string key) => Convert.ToInt32(values[key]);
    public long Long(string key) => Convert.ToInt64(values[key]);
    public double Double(string key) => Convert.ToDouble(values[key]);
    public bool Bool(string key) => Int(key) != 0;
    public string Text(string key) => (string?)values[key] ?? "";
    public int? OptionalInt(string key) => values[key] is null ? null : Int(key);
}

sealed class Sqlite : IDisposable
{
    private const string Library = "practice-sqlite";
    private IntPtr handle;

    static Sqlite() => NativeLibrary.SetDllImportResolver(typeof(Sqlite).Assembly, (name, _, _) =>
        name == Library ? NativeLibrary.Load(OperatingSystem.IsWindows() ? "winsqlite3.dll" : "libsqlite3.so.0") : IntPtr.Zero);

    public Sqlite(string path)
    {
        int result = sqlite3_open(Bytes(path), out handle);
        if (result != 0)
        {
            var error = Error();
            Dispose();
            throw error;
        }
        Script("PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
    }

    public long LastId => sqlite3_last_insert_rowid(handle);

    public void Script(string sql)
    {
        if (sqlite3_exec(handle, Bytes(sql), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0) throw Error();
    }

    public int Execute(string sql, params object?[] parameters)
    {
        Query(sql, parameters);
        return sqlite3_changes(handle);
    }

    public Row? One(string sql, params object?[] parameters) => Query(sql, parameters).SingleOrDefault();

    public List<Row> Query(string sql, params object?[] parameters)
    {
        if (sqlite3_prepare_v2(handle, Bytes(sql), -1, out var statement, IntPtr.Zero) != 0) throw Error();
        try
        {
            for (int i = 0; i < parameters.Length; i++)
            {
                int index = i + 1;
                int result = parameters[i] switch
                {
                    null => sqlite3_bind_null(statement, index),
                    string value => sqlite3_bind_text(statement, index, Bytes(value), Encoding.UTF8.GetByteCount(value), new IntPtr(-1)),
                    bool value => sqlite3_bind_int64(statement, index, value ? 1 : 0),
                    int value => sqlite3_bind_int64(statement, index, value),
                    long value => sqlite3_bind_int64(statement, index, value),
                    _ => throw new ArgumentException("Unsupported SQLite parameter.")
                };
                if (result != 0) throw Error();
            }

            var rows = new List<Row>();
            int step;
            while ((step = sqlite3_step(statement)) == 100)
            {
                var values = new Dictionary<string, object?>();
                for (int column = 0; column < sqlite3_column_count(statement); column++)
                {
                    string name = Text(sqlite3_column_name(statement, column));
                    values.Add(name, sqlite3_column_type(statement, column) switch
                    {
                        1 => sqlite3_column_int64(statement, column),
                        2 => sqlite3_column_double(statement, column),
                        3 => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, column), sqlite3_column_bytes(statement, column)),
                        5 => null,
                        _ => throw new InvalidOperationException("Unsupported SQLite column.")
                    });
                }
                rows.Add(new Row(values));
            }
            if (step != 101) throw Error();
            return rows;
        }
        finally { sqlite3_finalize(statement); }
    }

    public void Dispose()
    {
        if (handle != IntPtr.Zero) sqlite3_close(handle);
        handle = IntPtr.Zero;
    }

    private Exception Error() => new InvalidOperationException(Text(sqlite3_errmsg(handle)));
    private static string Text(IntPtr pointer) => Marshal.PtrToStringUTF8(pointer) ?? "";
    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text + '\0');

    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_open(byte[] path, out IntPtr db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_close(IntPtr db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, IntPtr error);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int bytes, out IntPtr statement, IntPtr tail);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_null(IntPtr statement, int index);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_bind_text(IntPtr statement, int index, byte[] value, int bytes, IntPtr destructor);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_count(IntPtr statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_name(IntPtr statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_type(IntPtr statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern long sqlite3_column_int64(IntPtr statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern double sqlite3_column_double(IntPtr statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_column_bytes(IntPtr statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern long sqlite3_last_insert_rowid(IntPtr db);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)] private static extern int sqlite3_changes(IntPtr db);
}
