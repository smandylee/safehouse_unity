using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using Safehouse.Data;

namespace Safehouse.Server
{
    /// <summary>
    /// Everything the server keeps, in one SQLite file: players, their sign-in tokens, and every file of every
    /// player's data folder (the cloud save) with a revision that goes up on each write. Plain SQL on purpose,
    /// so moving to PostgreSQL later is a matter of swapping the connection, not rewriting a model.
    /// </summary>
    public sealed class Store
    {
        public const int SchemaVersion = 1;
        private const int Iterations = 120_000;
        private static readonly TimeSpan TokenLife = TimeSpan.FromDays(30);

        private readonly string _connection;

        public Store(string databasePath)
        {
            _connection = new SqliteConnectionStringBuilder { DataSource = databasePath, ForeignKeys = true }.ToString();
            using var db = Open();
            Run(db, @"
PRAGMA journal_mode = WAL;
CREATE TABLE IF NOT EXISTS meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS users (
    id INTEGER PRIMARY KEY,
    name TEXT NOT NULL UNIQUE COLLATE NOCASE,
    password_hash BLOB NOT NULL,
    salt BLOB NOT NULL,
    iterations INTEGER NOT NULL,
    created TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS tokens (
    hash BLOB PRIMARY KEY,
    user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    expires TEXT NOT NULL);
CREATE TABLE IF NOT EXISTS documents (
    user_id INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    path TEXT NOT NULL,
    content BLOB,
    hash TEXT,
    revision INTEGER NOT NULL,
    deleted INTEGER NOT NULL DEFAULT 0,
    updated TEXT NOT NULL,
    PRIMARY KEY (user_id, path));
INSERT OR IGNORE INTO meta (key, value) VALUES ('schema', '1');");
        }

        private SqliteConnection Open()
        {
            var db = new SqliteConnection(_connection);
            db.Open();
            return db;
        }

        private static void Run(SqliteConnection db, string sql, params (string Name, object Value)[] values)
        {
            using var command = Command(db, sql, values);
            command.ExecuteNonQuery();
        }

        private static SqliteCommand Command(SqliteConnection db, string sql, params (string Name, object Value)[] values)
        {
            var command = db.CreateCommand();
            command.CommandText = sql;
            foreach (var (name, value) in values)
            {
                command.Parameters.AddWithValue(name, value ?? DBNull.Value);
            }

            return command;
        }

        private static string Now => DateTimeOffset.UtcNow.ToString("o");

        private static byte[] TokenHash(string token) => SHA256.HashData(Encoding.UTF8.GetBytes(token));

        // ---- players ----

        /// <summary>Makes a player; false if the name is taken (names ignore case).</summary>
        public bool Register(string name, string password)
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            using var db = Open();
            try
            {
                Run(db, "INSERT INTO users (name, password_hash, salt, iterations, created) VALUES ($n, $h, $s, $i, $c)",
                    ("$n", name), ("$h", Derive(password, salt, Iterations)), ("$s", salt), ("$i", Iterations), ("$c", Now));
                return true;
            }
            catch (SqliteException error) when (error.SqliteErrorCode == 19) // a constraint: the name exists
            {
                return false;
            }
        }

        /// <summary>A fresh sign-in token for a right name and password, otherwise null. Only its hash is kept.</summary>
        public string SignIn(string name, string password)
        {
            using var db = Open();
            long id;
            byte[] hash, salt;
            int iterations;
            using (var read = Command(db, "SELECT id, password_hash, salt, iterations FROM users WHERE name = $n", ("$n", name)))
            using (var row = read.ExecuteReader())
            {
                if (!row.Read())
                {
                    Derive(password, new byte[16], Iterations); // the same work either way, so timing does not tell
                    return null;
                }

                id = row.GetInt64(0);
                hash = (byte[])row[1];
                salt = (byte[])row[2];
                iterations = row.GetInt32(3);
            }

            if (!CryptographicOperations.FixedTimeEquals(hash, Derive(password, salt, iterations)))
            {
                return null;
            }

            var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            Run(db, "DELETE FROM tokens WHERE expires < $now", ("$now", Now));
            Run(db, "INSERT INTO tokens (hash, user_id, expires) VALUES ($h, $u, $e)",
                ("$h", TokenHash(token)), ("$u", id), ("$e", DateTimeOffset.UtcNow.Add(TokenLife).ToString("o")));
            return token;
        }

        /// <summary>The player a token belongs to, or null if it is unknown or expired.</summary>
        public (long Id, string Name)? Who(string token)
        {
            if (string.IsNullOrEmpty(token) || token.Length > 100)
            {
                return null;
            }

            using var db = Open();
            using var read = Command(db, @"SELECT users.id, users.name FROM tokens JOIN users ON users.id = tokens.user_id
                WHERE tokens.hash = $h AND tokens.expires > $now", ("$h", TokenHash(token)), ("$now", Now));
            using var row = read.ExecuteReader();
            return row.Read() ? (row.GetInt64(0), row.GetString(1)) : null;
        }

        public string Name(long user)
        {
            using var db = Open();
            using var read = Command(db, "SELECT name FROM users WHERE id = $u", ("$u", user));
            return read.ExecuteScalar() as string ?? "?";
        }

        public void SignOut(string token)
        {
            using var db = Open();
            Run(db, "DELETE FROM tokens WHERE hash = $h", ("$h", TokenHash(token)));
        }

        private static byte[] Derive(string password, byte[] salt, int iterations) =>
            Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, 32);

        // ---- the cloud save ----

        public IReadOnlyList<RemoteFile> Files(long user)
        {
            using var db = Open();
            using var read = Command(db, "SELECT path, revision, hash, deleted FROM documents WHERE user_id = $u ORDER BY path", ("$u", user));
            using var row = read.ExecuteReader();
            var files = new List<RemoteFile>();
            while (row.Read())
            {
                files.Add(new RemoteFile(row.GetString(0), row.GetInt64(1), row.IsDBNull(2) ? null : row.GetString(2), row.GetInt64(3) != 0));
            }

            return files;
        }

        public (byte[] Content, long Revision)? Read(long user, string path)
        {
            using var db = Open();
            using var read = Command(db, "SELECT content, revision FROM documents WHERE user_id = $u AND path = $p AND deleted = 0",
                ("$u", user), ("$p", path));
            using var row = read.ExecuteReader();
            return row.Read() ? ((byte[])row[0], row.GetInt64(1)) : null;
        }

        /// <summary>The player whose live copy of the file this is (ids are random, so at most one), or null.</summary>
        public long? Owner(string path)
        {
            using var db = Open();
            using var read = Command(db, "SELECT user_id FROM documents WHERE path = $p AND deleted = 0 LIMIT 1", ("$p", path));
            var value = read.ExecuteScalar();
            return value == null ? null : (long)value;
        }

        /// <summary>
        /// Writes a file whatever its revision: for the server's own writes (a live table saving its session, a
        /// character brought to the table). The owner's next sync downloads it, or just records it if the bytes match.
        /// </summary>
        public long Overwrite(long user, string path, byte[] content)
        {
            for (var attempt = 0; ; attempt++)
            {
                var current = Files(user).FirstOrDefault(file => file.Path == path)?.Revision ?? 0;
                var (written, revision) = Write(user, path, content, current);
                if (written || attempt >= 3)
                {
                    return revision;
                }
            }
        }

        /// <summary>
        /// Writes (content) or deletes (null) a file, but only if the caller saw the current revision
        /// (<paramref name="expected"/>; 0 means "the server has none"). Written is false on a conflict - the
        /// caller is out of date and nothing changed - and Revision is then the server's current one.
        /// </summary>
        public (bool Written, long Revision) Write(long user, string path, byte[] content, long expected)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: false);
            long current = 0;
            using (var read = Command(db, "SELECT revision FROM documents WHERE user_id = $u AND path = $p", ("$u", user), ("$p", path)))
            {
                read.Transaction = transaction;
                var value = read.ExecuteScalar();
                if (value != null)
                {
                    current = (long)value;
                }
            }

            if (current != expected)
            {
                return (false, current);
            }

            var next = current + 1;
            using (var write = Command(db, @"INSERT INTO documents (user_id, path, content, hash, revision, deleted, updated)
                VALUES ($u, $p, $c, $h, $r, $d, $t)
                ON CONFLICT (user_id, path) DO UPDATE SET content = $c, hash = $h, revision = $r, deleted = $d, updated = $t",
                ("$u", user), ("$p", path), ("$c", content), ("$h", content == null ? null : CloudProtocol.Hash(content)),
                ("$r", next), ("$d", content == null ? 1 : 0), ("$t", Now)))
            {
                write.Transaction = transaction;
                write.ExecuteNonQuery();
            }

            transaction.Commit();
            return (true, next);
        }
    }
}
