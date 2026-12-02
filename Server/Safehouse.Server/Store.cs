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
CREATE TABLE IF NOT EXISTS seats (
    owner INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    profile_id TEXT NOT NULL,
    gm INTEGER NOT NULL REFERENCES users(id) ON DELETE CASCADE,
    session_id TEXT NOT NULL,
    prior TEXT NOT NULL,
    PRIMARY KEY (owner, profile_id));
CREATE TABLE IF NOT EXISTS invites (hash BLOB PRIMARY KEY, uses INTEGER NOT NULL);
CREATE TABLE IF NOT EXISTS audit (id INTEGER PRIMARY KEY, at TEXT NOT NULL, who TEXT NOT NULL, what TEXT NOT NULL);
INSERT OR IGNORE INTO meta (key, value) VALUES ('schema', '1');");
            Column(db, "users", "gm");
            Column(db, "users", "blocked");
            Column(db, "invites", "gm");
        }

        /// <summary>Adds a 0/1 column a database from before it does not have yet.</summary>
        private static void Column(SqliteConnection db, string table, string name)
        {
            using (var read = Command(db, $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = $n", ("$n", name)))
            {
                if ((long)read.ExecuteScalar() > 0)
                {
                    return;
                }
            }

            Run(db, $"ALTER TABLE {table} ADD COLUMN {name} INTEGER NOT NULL DEFAULT 0");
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

        /// <summary>
        /// Makes a player, using up one use of the invite (not needed when <paramref name="open"/>). Returns why it
        /// could not, or null. A taken name does not spend the invite: both happen in one transaction or neither.
        /// </summary>
        public string Register(string name, string password, string invite, bool open)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: false);
            var hash = TokenHash((invite ?? "").Trim().ToUpperInvariant());
            long gm = 0;
            using (var rank = Command(db, "SELECT gm FROM invites WHERE hash = $h AND uses > 0", ("$h", hash)))
            {
                rank.Transaction = transaction;
                gm = rank.ExecuteScalar() as long? ?? 0;
            }

            if (!open || gm != 0)
            {
                using var spend = Command(db, "UPDATE invites SET uses = uses - 1 WHERE hash = $h AND uses > 0",
                    ("$h", hash));
                spend.Transaction = transaction;
                if (spend.ExecuteNonQuery() != 1)
                {
                    return "That invite code is not valid, or is used up.";
                }
            }

            var salt = RandomNumberGenerator.GetBytes(16);
            try
            {
                using var insert = Command(db, "INSERT INTO users (name, password_hash, salt, iterations, created, gm) VALUES ($n, $h, $s, $i, $c, $g)",
                    ("$n", name), ("$h", Derive(password, salt, Iterations)), ("$s", salt), ("$i", Iterations), ("$c", Now), ("$g", gm));
                insert.Transaction = transaction;
                insert.ExecuteNonQuery();
            }
            catch (SqliteException error) when (error.SqliteErrorCode == 19) // a constraint: the name exists
            {
                return "That name is taken.";
            }

            transaction.Commit();
            return null;
        }

        /// <summary>A new invite code good for that many accounts (GM ones, if asked). Only its hash is kept, so it is shown once.</summary>
        public string Invite(int uses, bool gm = false)
        {
            const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789";
            var code = new string(Enumerable.Range(0, 20).Select(_ => letters[RandomNumberGenerator.GetInt32(letters.Length)]).ToArray());
            using var db = Open();
            Run(db, "INSERT INTO invites (hash, uses, gm) VALUES ($h, $u, $g)", ("$h", TokenHash(code)), ("$u", uses), ("$g", gm ? 1 : 0));
            return code;
        }

        /// <summary>A fresh sign-in token for a right name and password, otherwise null. Only its hash is kept.</summary>
        public string SignIn(string name, string password)
        {
            using var db = Open();
            long id;
            byte[] hash, salt;
            int iterations;
            using (var read = Command(db, "SELECT id, password_hash, salt, iterations FROM users WHERE name = $n AND blocked = 0", ("$n", name)))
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
                WHERE tokens.hash = $h AND tokens.expires > $now AND users.blocked = 0", ("$h", TokenHash(token)), ("$now", Now));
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

        // ---- GMs ----

        public sealed class Player
        {
            public long Id;
            public string Name;
            public bool Gm;
            public bool Blocked;
            public string Created;
            public string Seen;
            public int Characters;
            public int Seated;
        }

        private const string PlayerColumns = @"SELECT id, name, gm, blocked, created,
            (SELECT MAX(updated) FROM documents WHERE user_id = users.id),
            (SELECT COUNT(*) FROM documents WHERE user_id = users.id AND deleted = 0 AND path LIKE 'saves/%'),
            (SELECT COUNT(*) FROM seats WHERE owner = users.id) FROM users ";

        private static IReadOnlyList<Player> ReadPlayers(SqliteCommand command)
        {
            using var row = command.ExecuteReader();
            var players = new List<Player>();
            while (row.Read())
            {
                players.Add(new Player
                {
                    Id = row.GetInt64(0), Name = row.GetString(1), Gm = row.GetInt64(2) != 0, Blocked = row.GetInt64(3) != 0,
                    Created = row.GetString(4), Seen = row.IsDBNull(5) ? null : row.GetString(5),
                    Characters = row.GetInt32(6), Seated = row.GetInt32(7),
                });
            }

            return players;
        }

        public IReadOnlyList<Player> Players()
        {
            using var db = Open();
            using var read = Command(db, PlayerColumns + "ORDER BY gm DESC, name");
            return ReadPlayers(read);
        }

        public Player Find(string name)
        {
            using var db = Open();
            using var read = Command(db, PlayerColumns + "WHERE name = $n", ("$n", name));
            return ReadPlayers(read).FirstOrDefault();
        }

        /// <summary>Whether the account is a GM's now - asked every time, so taking it away works at once.</summary>
        public bool IsGm(long user)
        {
            using var db = Open();
            using var read = Command(db, "SELECT COUNT(*) FROM users WHERE id = $u AND gm = 1 AND blocked = 0", ("$u", user));
            return (long)read.ExecuteScalar() > 0;
        }

        public bool SetGm(string name, bool gm)
        {
            using var db = Open();
            using var write = Command(db, "UPDATE users SET gm = $g WHERE name = $n", ("$g", gm ? 1 : 0), ("$n", name));
            return write.ExecuteNonQuery() == 1;
        }

        public void SetBlocked(long user, bool blocked)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: false);
            foreach (var sql in blocked
                ? new[] { "UPDATE users SET blocked = 1 WHERE id = $u", "DELETE FROM tokens WHERE user_id = $u" }
                : new[] { "UPDATE users SET blocked = 0 WHERE id = $u" })
            {
                using var write = Command(db, sql, ("$u", user));
                write.Transaction = transaction;
                write.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        private static void SetPassword(SqliteConnection db, SqliteTransaction transaction, long user, string password, byte[] keep)
        {
            var salt = RandomNumberGenerator.GetBytes(16);
            using var write = Command(db, "UPDATE users SET password_hash = $h, salt = $s, iterations = $i WHERE id = $u",
                ("$h", Derive(password, salt, Iterations)), ("$s", salt), ("$i", Iterations), ("$u", user));
            write.Transaction = transaction;
            write.ExecuteNonQuery();
            using var away = Command(db, "DELETE FROM tokens WHERE user_id = $u AND hash <> $k", ("$u", user), ("$k", keep ?? new byte[0]));
            away.Transaction = transaction;
            away.ExecuteNonQuery();
        }

        /// <summary>A new temporary password, returned once; every PC of theirs is signed out.</summary>
        public string ResetPassword(long user)
        {
            const string letters = "abcdefghjkmnpqrstuvwxyz23456789";
            var password = new string(Enumerable.Range(0, 14).Select(_ => letters[RandomNumberGenerator.GetInt32(letters.Length)]).ToArray());
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: false);
            SetPassword(db, transaction, user, password, null);
            transaction.Commit();
            return password;
        }

        /// <summary>The player's own change: needs the old password, and signs out every PC but this one.</summary>
        public bool ChangePassword(long user, string old, string password, string token)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: false);
            using (var read = Command(db, "SELECT password_hash, salt, iterations FROM users WHERE id = $u", ("$u", user)))
            {
                read.Transaction = transaction;
                using var row = read.ExecuteReader();
                if (!row.Read() || !CryptographicOperations.FixedTimeEquals((byte[])row[0], Derive(old, (byte[])row[1], row.GetInt32(2))))
                {
                    return false;
                }
            }

            SetPassword(db, transaction, user, password, TokenHash(token));
            transaction.Commit();
            return true;
        }

        public IReadOnlyList<(long Id, int Uses, bool Gm)> Invites()
        {
            using var db = Open();
            using var read = Command(db, "SELECT rowid, uses, gm FROM invites WHERE uses > 0 ORDER BY rowid DESC");
            using var row = read.ExecuteReader();
            var invites = new List<(long, int, bool)>();
            while (row.Read())
            {
                invites.Add((row.GetInt64(0), row.GetInt32(1), row.GetInt64(2) != 0));
            }

            return invites;
        }

        /// <summary>Cancels a player's invite. A GM's one is only the server's to cancel.</summary>
        public bool Uninvite(long id)
        {
            using var db = Open();
            using var write = Command(db, "DELETE FROM invites WHERE rowid = $i AND gm = 0", ("$i", id));
            return write.ExecuteNonQuery() == 1;
        }

        /// <summary>The record of what GMs (and whoever runs the server) did to it. Never holds a code or a password.</summary>
        public void Audit(string who, string what)
        {
            using var db = Open();
            Run(db, "INSERT INTO audit (at, who, what) VALUES ($a, $w, $t)", ("$a", Now), ("$w", who), ("$t", what));
        }

        public IReadOnlyList<(string At, string Who, string What)> Log(int count)
        {
            using var db = Open();
            using var read = Command(db, "SELECT at, who, what FROM audit ORDER BY id DESC LIMIT $c", ("$c", count));
            using var row = read.ExecuteReader();
            var lines = new List<(string, string, string)>();
            while (row.Read())
            {
                lines.Add((row.GetString(0), row.GetString(1), row.GetString(2)));
            }

            return lines;
        }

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

        // ---- seats: which characters are at which table. Only the owner sitting down makes one. ----

        public sealed class Seat
        {
            public long Owner;
            public string ProfileId;
            public long Gm;
            public string SessionId;
            public string Prior;

            public string Path => "saves/" + ProfileId + ".json";
        }

        private static IReadOnlyList<Seat> ReadSeats(SqliteCommand command)
        {
            using var row = command.ExecuteReader();
            var seats = new List<Seat>();
            while (row.Read())
            {
                seats.Add(new Seat
                {
                    Owner = row.GetInt64(0), ProfileId = row.GetString(1), Gm = row.GetInt64(2),
                    SessionId = row.GetString(3), Prior = row.GetString(4),
                });
            }

            return seats;
        }

        public IReadOnlyList<Seat> SeatsAt(long gm, string sessionId)
        {
            using var db = Open();
            using var read = Command(db, "SELECT seats.owner, seats.profile_id, seats.gm, seats.session_id, seats.prior FROM seats WHERE gm = $g AND session_id = $s",
                ("$g", gm), ("$s", sessionId));
            return ReadSeats(read);
        }

        /// <summary>The seats of the player with that name, for the admin's "release".</summary>
        public IReadOnlyList<Seat> SeatsOf(string player)
        {
            using var db = Open();
            using var read = Command(db, @"SELECT seats.owner, seats.profile_id, seats.gm, seats.session_id, seats.prior FROM seats
                JOIN users ON users.id = seats.owner WHERE users.name = $n", ("$n", player));
            return ReadSeats(read);
        }

        /// <summary>Takes the seat and writes the locked save, together. False if the character already has one.</summary>
        public bool TakeSeat(Seat seat, byte[] locked)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: false);
            using var insert = Command(db, "INSERT OR IGNORE INTO seats (owner, profile_id, gm, session_id, prior) VALUES ($o, $p, $g, $s, $r)",
                ("$o", seat.Owner), ("$p", seat.ProfileId), ("$g", seat.Gm), ("$s", seat.SessionId), ("$r", seat.Prior));
            insert.Transaction = transaction;
            if (insert.ExecuteNonQuery() != 1)
            {
                return false;
            }

            Put(db, transaction, seat.Owner, seat.Path, locked);
            transaction.Commit();
            return true;
        }

        /// <summary>
        /// Ends seats and writes their saves - and the GM's session, if given - in one transaction: all or none.
        /// </summary>
        public void EndSeats(IReadOnlyList<(Seat Seat, byte[] Save)> seats, long gm = 0, string sessionPath = null, byte[] session = null)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: false);
            foreach (var (seat, save) in seats)
            {
                using var delete = Command(db, "DELETE FROM seats WHERE owner = $o AND profile_id = $p AND gm = $g AND session_id = $s",
                    ("$o", seat.Owner), ("$p", seat.ProfileId), ("$g", seat.Gm), ("$s", seat.SessionId));
                delete.Transaction = transaction;
                if (delete.ExecuteNonQuery() != 1)
                {
                    throw new StorageException("A character is no longer at this table. Open the table again.");
                }

                Put(db, transaction, seat.Owner, seat.Path, save);
            }

            if (session != null)
            {
                Put(db, transaction, gm, sessionPath, session);
            }

            transaction.Commit();
        }

        private static void Put(SqliteConnection db, SqliteTransaction transaction, long user, string path, byte[] content)
        {
            using var write = Command(db, @"INSERT INTO documents (user_id, path, content, hash, revision, deleted, updated)
                VALUES ($u, $p, $c, $h, 1, 0, $t)
                ON CONFLICT (user_id, path) DO UPDATE SET content = $c, hash = $h, revision = revision + 1, deleted = 0, updated = $t",
                ("$u", user), ("$p", path), ("$c", content), ("$h", CloudProtocol.Hash(content)), ("$t", Now));
            write.Transaction = transaction;
            write.ExecuteNonQuery();
        }

        /// <summary>Whether the player's cloud save has room: files (removed ones too) and bytes, after this write.</summary>
        public bool HasRoom(long user, string path, int bytes)
        {
            using var db = Open();
            using var read = Command(db, "SELECT COUNT(*), COALESCE(SUM(LENGTH(content)), 0) FROM documents WHERE user_id = $u AND path <> $p",
                ("$u", user), ("$p", path));
            using var row = read.ExecuteReader();
            row.Read();
            return row.GetInt64(0) < 1000 && row.GetInt64(1) + bytes <= 64L * 1024 * 1024;
        }

        /// <summary>
        /// Writes a file whatever its revision: for the server's own writes (a live table saving its session, a
        /// character brought to the table). The owner's next sync downloads it, or just records it if the bytes match.
        /// </summary>
        public void Overwrite(long user, string path, byte[] content)
        {
            using var db = Open();
            using var transaction = db.BeginTransaction(deferred: false);
            Put(db, transaction, user, path, content);
            transaction.Commit();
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

            // inside the transaction, so a character cannot be changed in the moment it sits down
            if (path.StartsWith("saves/", StringComparison.Ordinal))
            {
                using var seated = Command(db, "SELECT COUNT(*) FROM seats WHERE owner = $u AND 'saves/' || profile_id || '.json' = $p",
                    ("$u", user), ("$p", path));
                seated.Transaction = transaction;
                if ((long)seated.ExecuteScalar() > 0)
                {
                    throw new StorageException("That character is at a GM table and cannot be changed until it is settled.");
                }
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
