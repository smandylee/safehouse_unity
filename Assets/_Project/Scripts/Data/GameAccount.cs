using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading.Tasks;

namespace Safehouse.Data
{
    /// <summary>
    /// Who is playing: an account on a Safehouse server and this PC's copy of its saves. Every account has a data
    /// folder of its own (accounts/SERVER/u-NAME), so nobody's characters mix with anyone else's, and a new account
    /// starts with nothing.
    /// </summary>
    public sealed class GameAccount
    {
        private GameAccount(string server, string player, string folder)
        {
            Server = server;
            Player = player;
            Folder = folder;
        }

        /// <summary>The account the game is being played on; null before anyone has signed in.</summary>
        public static GameAccount Current { get; set; }

        public string Server { get; }
        public string Player { get; }
        public string Folder { get; }

        /// <summary>The last sync's result; null if it has not been reached this time.</summary>
        public SyncReport Report { get; private set; }

        /// <summary>Whether this PC has saves of the account, so that it can be played without the server.</summary>
        public bool HasSaves => HasSavesIn(Folder);

        /// <summary>Whether the server said this is a GM's account when it was last reached.</summary>
        public bool IsGm => CloudLink.Load(Folder).Gm;

        public bool SignedIn => CloudLink.Load(Folder).SignedIn;

        private static bool HasSavesIn(string folder) =>
            Directory.Exists(Path.Combine(folder, "saves")) && Directory.GetFiles(Path.Combine(folder, "saves"), "*.json").Length > 0;

        public static string FolderFor(string baseFolder, string server, string player)
        {
            var host = new StringBuilder();
            foreach (var letter in new Uri(CloudClient.Normalize(server)).Authority.ToLowerInvariant())
            {
                host.Append(letter >= 'a' && letter <= 'z' || letter >= '0' && letter <= '9' || letter == '.' || letter == '-' ? letter : '_');
            }

            if (string.IsNullOrEmpty(player) || player.Any(letter => !(letter >= 'a' && letter <= 'z' || letter >= 'A' && letter <= 'Z'
                || letter >= '0' && letter <= '9' || letter == '-' || letter == '_')))
            {
                throw new CloudException("The server sent a name that cannot be used.");
            }

            return Path.Combine(baseFolder, "accounts", "s-" + host, "u-" + player.ToLowerInvariant());
        }

        /// <summary>The accounts this PC has been signed in to, the most recently synced first.</summary>
        public static IReadOnlyList<GameAccount> Known(string baseFolder)
        {
            var root = Path.Combine(baseFolder, "accounts");
            if (!Directory.Exists(root))
            {
                return new GameAccount[0];
            }

            return Directory.GetDirectories(root).SelectMany(Directory.GetDirectories)
                .Select(folder => (Folder: folder, Link: CloudLink.Load(folder)))
                .Where(entry => !string.IsNullOrEmpty(entry.Link.Server) && !string.IsNullOrEmpty(entry.Link.Player))
                .OrderByDescending(entry => entry.Link.LastSync).ThenBy(entry => entry.Folder, StringComparer.Ordinal)
                .Select(entry => new GameAccount(entry.Link.Server, entry.Link.Player, entry.Folder)).ToList();
        }

        /// <summary>Signs in (making the account first if asked) and brings this PC's copy of its saves up to date.</summary>
        public static async Task<GameAccount> SignIn(string baseFolder, string server, string name, string password,
            string invite = null, bool register = false)
        {
            using (var client = new CloudClient(server))
            {
                await client.Check();
                if (register)
                {
                    await client.Register(name, password, invite);
                }

                var player = await client.Login(name, password);
                var account = new GameAccount(client.Server, player, FolderFor(baseFolder, client.Server, player));
                using (DataDirectoryLock.Acquire(account.Folder))
                {
                    var link = CloudLink.Load(account.Folder);
                    link.Attach(client.Server, player, client.Token);
                    link.Save(account.Folder);
                }

                await account.Sync(ConflictChoice.Ask);
                return account;
            }
        }

        /// <summary>
        /// Syncs before the game opens the folder. Throws <see cref="CloudException"/>: with status Unauthorized the
        /// sign-in has run out (and is forgotten), with none the server cannot be reached.
        /// </summary>
        public async Task Sync(ConflictChoice choice)
        {
            using (DataDirectoryLock.Acquire(Folder))
            {
                var link = CloudLink.Load(Folder);
                using (var client = new CloudClient(link.Server, link.Token))
                {
                    try
                    {
                        link.Gm = await client.IsGm();
                        Report = await new CloudSync(Folder, client, link).Run(choice);
                    }
                    catch (CloudException error) when (error.Status == HttpStatusCode.Unauthorized)
                    {
                        link.Token = null;
                        link.Save(Folder);
                        throw;
                    }
                }
            }
        }

        /// <summary>Forgets the sign-in, on the server too if it can be reached. The saves stay.</summary>
        public async Task SignOut()
        {
            var link = CloudLink.Load(Folder);
            try
            {
                using (var client = new CloudClient(link.Server, link.Token))
                {
                    await client.Logout();
                }
            }
            catch (CloudException)
            {
                // signing out here still works when the server cannot be reached
            }

            link.Token = null;
            link.Save(Folder);
        }
    }
}
