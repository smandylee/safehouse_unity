using System;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Safehouse.Core;

namespace Safehouse.Data
{
    /// <summary>
    /// The cloud save's shared ground, compiled into both the game and the server: which files of a data folder
    /// travel, how a file is fingerprinted, what makes one acceptable, and what a sync does with each file.
    /// </summary>
    public static class CloudProtocol
    {
        /// <summary>Bumped when the HTTP shape changes; the server refuses a game that speaks another one.</summary>
        public const int Version = 1;

        /// <summary>A save is a few hundred KB at most; this leaves room without letting a client fill the disk.</summary>
        public const int MaxBytes = 4 * 1024 * 1024;

        private static readonly Regex Syncable = new Regex(
            @"^(account\.json|(saves|expeditions|sessions)/[0-9a-f]{32}\.json)$", RegexOptions.Compiled);

        /// <summary>
        /// The account (hideout), the characters, their expeditions and the GM sessions. Never backups, the
        /// recovery folder, the folder lock or media: those belong to one machine.
        /// </summary>
        public static bool IsSyncable(string path) => path != null && Syncable.IsMatch(path);

        /// <summary>The hex SHA-256 of a file's bytes: what "has it changed since the last sync" compares.</summary>
        public static string Hash(byte[] bytes)
        {
            using (var sha = SHA256.Create())
            {
                return string.Concat(sha.ComputeHash(bytes).Select(part => part.ToString("x2")));
            }
        }

        /// <summary>
        /// Throws <see cref="ValidationException"/> unless the bytes are a file the game can open under that
        /// path: UTF-8 JSON that its own serializer reads, with the id inside matching the file name.
        /// (Item ids are checked against the catalog by the game when it loads, not here.)
        /// </summary>
        public static void Check(string path, byte[] bytes)
        {
            if (!IsSyncable(path))
            {
                throw new ValidationException($"'{path}' is not a file that syncs.");
            }

            if (bytes == null || bytes.Length == 0 || bytes.Length > MaxBytes)
            {
                throw new ValidationException($"'{path}' must be between 1 byte and {MaxBytes / (1024 * 1024)} MB.");
            }

            string text;
            try
            {
                text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes).TrimStart('﻿');
            }
            catch (DecoderFallbackException)
            {
                throw new ValidationException($"'{path}' is not UTF-8 text.");
            }

            var id = path.Contains("/") ? path.Substring(path.IndexOf('/') + 1, 32) : null;
            try
            {
                var document = ProfileSerializer.Parse(text);
                if (path == "account.json")
                {
                    AccountSerializer.FromJson(document);
                }
                else if (path.StartsWith("saves/", StringComparison.Ordinal))
                {
                    Same(id, ProfileSerializer.FromJson(ProfileMigrations.Upgrade(document)).ProfileId, path);
                }
                else if (path.StartsWith("expeditions/", StringComparison.Ordinal))
                {
                    Same(id, ExpeditionSerializer.FromJson((JObject)document).ExpeditionId, path);
                }
                else
                {
                    Same(id, GmSessionSerializer.FromJson((JObject)document).SessionId, path);
                }
            }
            catch (Exception error) when (error is JsonException || error is InvalidCastException || error is StorageException)
            {
                throw new ValidationException($"'{path}' cannot be read: {error.Message}");
            }
        }

        private static void Same(string expected, string actual, string path)
        {
            if (expected != actual)
            {
                throw new ValidationException($"The id inside '{path}' does not match its file name.");
            }
        }

        /// <summary>
        /// What a sync does with one file, from three facts: its hash on this machine now (null if absent), what
        /// it was at the last sync (null if it has never synced), and the server's copy (null if the server has
        /// no record of it). A side "changed" when it moved away from the last sync; if both did, nothing is
        /// overwritten. A server that has lost a file (a reset database) gets it back - it never deletes ours.
        /// </summary>
        public static SyncAction Decide(string localHash, SyncedFile last, RemoteFile remote)
        {
            var remoteHash = remote == null || remote.Deleted ? null : remote.Hash;
            if (localHash == remoteHash)
            {
                return remote == null || (last != null && last.Revision == remote.Revision && last.Hash == localHash)
                    ? SyncAction.None
                    : SyncAction.Record; // the same bytes on both sides: only the bookkeeping needs catching up
            }

            if (remote == null)
            {
                return SyncAction.Upload;
            }

            var localChanged = last == null ? localHash != null : localHash != last.Hash;
            var remoteChanged = last == null ? remoteHash != null : remote.Revision != last.Revision;
            if (localChanged && remoteChanged)
            {
                return SyncAction.Conflict;
            }

            if (remoteChanged)
            {
                return remoteHash == null ? SyncAction.DeleteHere : SyncAction.Download;
            }

            if (localChanged)
            {
                return localHash == null ? SyncAction.DeleteThere : SyncAction.Upload;
            }

            return SyncAction.Conflict; // the bytes differ yet neither side moved: the record is wrong, so ask
        }
    }

    public enum SyncAction
    {
        None,
        Record,
        Upload,
        Download,
        DeleteHere,
        DeleteThere,
        Conflict,
    }

    /// <summary>A file as it stood at the last sync: the server revision then, and the bytes' hash.</summary>
    public sealed class SyncedFile
    {
        public SyncedFile(long revision, string hash)
        {
            Revision = revision;
            Hash = hash;
        }

        public long Revision { get; }

        /// <summary>Null when the last sync recorded the file as deleted.</summary>
        public string Hash { get; }
    }

    /// <summary>The server's copy of a file: its revision (bumped on every write and delete) and hash.</summary>
    public sealed class RemoteFile
    {
        public RemoteFile(string path, long revision, string hash, bool deleted)
        {
            Path = path;
            Revision = revision;
            Hash = hash;
            Deleted = deleted;
        }

        public string Path { get; }
        public long Revision { get; }
        public string Hash { get; }
        public bool Deleted { get; }
    }
}
