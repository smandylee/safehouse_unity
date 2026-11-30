using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Smoke
{
    /// <summary>
    /// Plays one short live table against a running server and checks what each side sees:
    /// a GM opens a session, a player joins with the code and sits a character (any save file), the GM rolls a
    /// secret roll the player must not see, the player checks, talks and moves, and is refused someone else's
    /// token; a GM change from an out-of-date version is refused too. Exits 1 if anything is wrong.
    /// Note: it creates two throwaway accounts on that server.
    /// </summary>
    public static class Program
    {
        private static int _failures;

        /// <summary>How long to wait for the server: short for the checks, long while standing in for someone.</summary>
        private static TimeSpan _wait = TimeSpan.FromSeconds(5);

        public static async Task<int> Main(string[] args)
        {
            if (args.Length > 0 && (args[0] == "host" || args[0] == "join"))
            {
                return await Stand(args);
            }

            var server = args.Length > 0 ? args[0] : "http://localhost:5080";
            var save = args.Length > 1 ? args[1] : throw new ArgumentException("Pass a save file (saves/<id>.json) as the second argument.");
            // read-only: the copy is made Active so a character out on an expedition can still be used for the test
            var profile = ProfileSerializer.FromJson(ProfileMigrations.Upgrade(ProfileSerializer.Parse(File.ReadAllText(save, Encoding.UTF8))))
                .With(status: CharacterSheet.Active);
            var rules = CombatLoader.Load().Rulebook;
            var tag = Guid.NewGuid().ToString("N").Substring(0, 6);

            var gmToken = await Account(server, "gm_" + tag);
            var playerToken = await Account(server, "pl_" + tag);
            var gmInbox = new BlockingCollection<JObject>();
            var playerInbox = new BlockingCollection<JObject>();
            using var gm = await TableClient.Connect(server, gmToken);
            gm.Received += gmInbox.Add;
            using var player = await TableClient.Connect(server, playerToken);
            player.Received += playerInbox.Add;

            await gm.Send(TableProtocol.Open(GmSession.Create(Guid.NewGuid().ToString("N"), "Smoke", 24, 16, 2)));
            var gmView = State(gmInbox);
            Check(gmView.IsGm && gmView.Code.Length == 6, $"the GM opens a table (code {gmView.Code})");

            await player.Send(TableProtocol.Join(gmView.Code));
            var playerView = State(playerInbox);
            State(gmInbox);
            Check(!playerView.IsGm, "the player joins as a player");

            await player.Send(TableProtocol.Sit(profile));
            playerView = State(playerInbox);
            gmView = State(gmInbox);
            var mine = playerView.Own.SingleOrDefault();
            Check(mine != null && gmView.Session.Tokens.Any(token => token.TokenId == mine), $"the player's character sits: {playerView.Session.Log.Last()}");
            Check(gmView.Seats.TryGetValue(mine ?? "", out var seat) && seat == "pl_" + tag, "the GM sees whose character it is");

            var secret = GmChat.Say(gmView.Session, null, "S1D100<=50", token => null, rules, PythonRandom.Seed(1));
            await gm.Send(TableProtocol.Set(gmView.Version, secret));
            playerView = State(playerInbox);
            gmView = State(gmInbox);
            Check(gmView.Session.Log.Any(line => line.StartsWith(GmChat.SecretMark)), "the GM sees the secret roll");
            Check(!playerView.Session.Log.Any(line => line.StartsWith(GmChat.SecretMark)), "the player does not");

            var sheet = playerView.Profiles[profile.ProfileId].Gundog;
            var entry = GmRules.Palette(playerView.Session.Token(mine), sheet, rules).First();
            await player.Send(TableProtocol.Act(new TableCommand(TableCommand.Check, mine, label: entry.Label, modifier: 10)));
            playerView = State(playerInbox);
            gmView = State(gmInbox);
            Check(gmView.Session.Log.Last() == playerView.Session.Log.Last(), $"the server rolls the player's check: {playerView.Session.Log.Last()}");

            await player.Send(TableProtocol.Act(new TableCommand(TableCommand.Say, mine, text: "Moving up.")));
            playerView = State(playerInbox);
            State(gmInbox);
            Check(playerView.Session.Log.Last().EndsWith(": Moving up.", StringComparison.Ordinal), $"the player talks: {playerView.Session.Log.Last()}");

            var token = playerView.Session.Token(mine);
            await player.Send(TableProtocol.Act(new TableCommand(TableCommand.Move, mine, x: token.X + 1, y: token.Y)));
            playerView = State(playerInbox);
            gmView = State(gmInbox);
            Check(gmView.Session.Token(mine).X == token.X + 1, "the player moves their own token");

            var npc = GmRules.Npc(Guid.NewGuid().ToString("N"), "Scav", 2, "assault-rifle", "Caliber545x39", 0, 10, 0, 0, SessionToken.Enemy);
            await gm.Send(TableProtocol.Set(gmView.Version, gmView.Session.With(tokens: gmView.Session.Tokens.Concat(new[] { npc }))));
            State(playerInbox);
            gmView = State(gmInbox);
            await player.Send(TableProtocol.Act(new TableCommand(TableCommand.Move, npc.TokenId, x: 3, y: 3)));
            var refused = Take(playerInbox);
            Check(refused.Value<string>("type") == "error", $"the player cannot move the GM's NPC: {refused.Value<string>("message")}");

            await gm.Send(TableProtocol.Set(gmView.Version - 1, gmView.Session.With(title: "Stale")));
            var stale = Take(gmInbox);
            Check(stale.Value<string>("type") == "error", $"a GM change from an old version is refused: {stale.Value<string>("message")}");
            Check(State(gmInbox).Session.Title == "Smoke", "and the GM gets the table as it is");

            Console.WriteLine(_failures == 0 ? "ALL GOOD" : $"{_failures} FAILED");
            return _failures == 0 ? 0 : 1;
        }

        /// <summary>
        /// A stand-in at a table for trying the game by hand, for two minutes:
        ///   host SERVER          opens a table, prints its code, and once a player sits adds an NPC and talks
        ///   join SERVER CODE SAVE joins a table and sits the character from SAVE
        /// </summary>
        private static async Task<int> Stand(string[] args)
        {
            var server = args[1];
            _wait = TimeSpan.FromMinutes(5);
            var rules = CombatLoader.Load().Rulebook;
            var inbox = new BlockingCollection<JObject>();
            using var client = await TableClient.Connect(server, await Account(server, args[0] + "_" + Guid.NewGuid().ToString("N").Substring(0, 6)));
            client.Received += inbox.Add;
            if (args[0] == "join")
            {
                await client.Send(TableProtocol.Join(args[2]));
                State(inbox);
                var profile = ProfileSerializer.FromJson(ProfileMigrations.Upgrade(ProfileSerializer.Parse(File.ReadAllText(args[3], Encoding.UTF8))))
                    .With(status: CharacterSheet.Active);
                await client.Send(TableProtocol.Sit(profile));
                var seated = State(inbox);
                await client.Send(TableProtocol.Act(new TableCommand(TableCommand.Say, seated.Own.First(), text: "Ready when you are.")));
                Console.WriteLine("seated");
            }
            else
            {
                await client.Send(TableProtocol.Open(GmSession.Create(Guid.NewGuid().ToString("N"), "Factory night", 24, 16, 2)));
                var view = State(inbox);
                Console.WriteLine("CODE " + view.Code);
                while (!view.Session.Tokens.Any(token => token.IsPc))
                {
                    view = State(inbox);
                }

                var npc = GmRules.Npc(Guid.NewGuid().ToString("N"), "Scav", 2, "assault-rifle", "Caliber545x39", 0, 10, 0, 0, SessionToken.Enemy)
                    .With(x: 14, y: 5);
                var next = view.Session.With(tokens: view.Session.Tokens.Concat(new[] { npc }), round: 1);
                next = GmChat.Say(next, null, "A door bangs somewhere in the dark.", token => null, rules, PythonRandom.Seed(3));
                next = GmChat.Say(next, null, "S1D100<=40", token => null, rules, PythonRandom.Seed(3));
                await client.Send(TableProtocol.Set(view.Version, next));
                Console.WriteLine("set the scene");
            }

            await Task.Delay(TimeSpan.FromMinutes(2));
            return 0;
        }

        private static async Task<string> Account(string server, string name)
        {
            using var client = new CloudClient(server);
            await client.Check();
            await client.Register(name, "smoke-password");
            await client.Login(name, "smoke-password");
            return client.Token;
        }

        private static JObject Take(BlockingCollection<JObject> inbox) =>
            inbox.TryTake(out var message, _wait) ? message : throw new TimeoutException("No answer from the server.");

        private static TableProtocol.TableView State(BlockingCollection<JObject> inbox)
        {
            while (true)
            {
                var message = Take(inbox);
                if (message.Value<string>("type") == "state")
                {
                    return TableProtocol.ReadState(message);
                }

                Console.WriteLine("  (server says: " + message.Value<string>("message") + ")");
            }
        }

        private static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
            if (!ok)
            {
                _failures++;
            }
        }
    }
}
