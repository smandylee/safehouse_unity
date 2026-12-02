using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Server
{
    /// <summary>
    /// What a GM account may do to the server, and the commands only whoever runs the server has.
    ///
    ///   GET  /api/me                                → { name, gm }
    ///   POST /api/password       { old, new }       → signs every other PC out
    /// GM accounts only, asked of the database on every call:
    ///   GET  /api/gm/state                          → { players, invites, audit }
    ///   POST /api/gm/invite      { uses }           → { code }   (a player's invite, shown once)
    ///   POST /api/gm/uninvite    { id }
    ///   POST /api/gm/reset       { name }           → { password } (a temporary one, shown once)
    ///   POST /api/gm/block       { name, blocked }
    ///   POST /api/gm/free        { name }           → { freed }  (their characters, from every table)
    /// A GM cannot reset or block a GM: only the server's own command line makes, unmakes and resets those.
    /// </summary>
    public static class Admin
    {
        /// <summary>
        /// invite N [gm] | gm NAME on|off | reset NAME | release NAME. True if it was one of them, done or refused.
        /// </summary>
        public static bool Command(string[] args, Store store)
        {
            var name = args.Length > 1 ? args[1] : "";
            switch (args.Length > 0 ? args[0] : "")
            {
                case "invite":
                {
                    var uses = int.TryParse(name, out var count) ? Math.Clamp(count, 1, 100) : 1;
                    var gm = args.Length > 2 && args[2] == "gm";
                    Console.WriteLine($"Invite code for {uses} {(gm ? "GM " : "")}account(s), shown only now: {store.Invite(uses, gm)}");
                    store.Audit("server", $"made {(gm ? "a GM" : "an")} invite for {uses}");
                    return true;
                }

                case "gm":
                {
                    var on = args.Length > 2 && args[2] == "on";
                    if (args.Length < 3 || !on && args[2] != "off")
                    {
                        Console.WriteLine("gm NAME on|off");
                    }
                    else if (!store.SetGm(name, on))
                    {
                        Console.WriteLine("No such player.");
                    }
                    else
                    {
                        store.Audit("server", $"made {name} {(on ? "a GM" : "a player")}");
                        Console.WriteLine($"{name} is {(on ? "a GM" : "a player")} now.");
                    }

                    return true;
                }

                case "reset":
                {
                    var player = store.Find(name);
                    if (player == null)
                    {
                        Console.WriteLine("No such player.");
                        return true;
                    }

                    Console.WriteLine($"Temporary password for {player.Name}, shown only now: {store.ResetPassword(player.Id)}");
                    store.Audit("server", "reset the password of " + player.Name);
                    return true;
                }

                case "release":
                    Console.WriteLine($"Released {TableHub.Release(store, name)} character(s). Run this with the server stopped.");
                    return true;
                default:
                    return false;
            }
        }

        public static void Map(WebApplication app, Store store, TableHub tables)
        {
            app.MapGet("/api/me", (HttpRequest request) =>
            {
                var user = store.Who(Program.Bearer(request));
                return user == null ? Program.Problem(401, "Sign in first.")
                    : Results.Json(new { name = user.Value.Name, gm = store.IsGm(user.Value.Id) });
            });

            app.MapPost("/api/password", async (HttpRequest request) =>
            {
                var token = Program.Bearer(request);
                var user = store.Who(token);
                var body = await Fields(request);
                if (user == null)
                {
                    return Program.Problem(401, "Sign in first.");
                }

                var next = Text(body, "new");
                if (next == null || next.Length < 8 || next.Length > 128)
                {
                    return Program.Problem(400, "A password is 8 to 128 characters.");
                }

                var old = Text(body, "old");
                if (old == null || old.Length > 128 || !store.ChangePassword(user.Value.Id, old, next, token))
                {
                    return Program.Problem(403, "The current password is wrong.");
                }

                return Results.Json(new { });
            }).RequireRateLimiting("accounts");

            app.MapGet("/api/gm/state", (HttpRequest request) => Gm(request, store, gm => Results.Json(new
            {
                players = store.Players().Select(player => new
                {
                    name = player.Name, gm = player.Gm, blocked = player.Blocked, created = player.Created, seen = player.Seen,
                    characters = player.Characters, seated = player.Seated,
                }),
                invites = store.Invites().Select(invite => new { id = invite.Id, uses = invite.Uses, gm = invite.Gm }),
                audit = store.Log(40).Select(line => new { at = line.At, who = line.Who, what = line.What }),
            })));

            app.MapPost("/api/gm/invite", (HttpRequest request) => Post(request, store, (gm, body) =>
            {
                var uses = body.TryGetProperty("uses", out var value) && value.ValueKind == JsonValueKind.Number
                    && value.TryGetInt32(out var count) ? Math.Clamp(count, 1, 20) : 1;
                if (store.Invites().Count >= 50)
                {
                    return Program.Problem(400, "Too many invites are open. Cancel some first.");
                }

                var code = store.Invite(uses, gm: false);
                store.Audit(gm, "made an invite for " + uses);
                return Results.Json(new { code, uses });
            }));

            app.MapPost("/api/gm/uninvite", (HttpRequest request) => Post(request, store, (gm, body) =>
            {
                if (!body.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var number)
                    || !store.Uninvite(number))
                {
                    return Program.Problem(404, "That invite is gone already, or is a GM's.");
                }

                store.Audit(gm, "cancelled an invite");
                return Results.Json(new { });
            }));

            app.MapPost("/api/gm/reset", (HttpRequest request) => Post(request, store, (gm, body) => OnPlayer(store, body, player =>
            {
                var password = store.ResetPassword(player.Id);
                tables.Drop(player.Id);
                store.Audit(gm, "reset the password of " + player.Name);
                return Results.Json(new { password });
            })));

            app.MapPost("/api/gm/block", (HttpRequest request) => Post(request, store, (gm, body) => OnPlayer(store, body, player =>
            {
                var blocked = body.TryGetProperty("blocked", out var value) && value.ValueKind == JsonValueKind.True;
                store.SetBlocked(player.Id, blocked);
                if (blocked)
                {
                    tables.Drop(player.Id);
                }

                store.Audit(gm, (blocked ? "blocked " : "unblocked ") + player.Name);
                return Results.Json(new { });
            })));

            app.MapPost("/api/gm/free", async (HttpRequest request) =>
            {
                var user = store.Who(Program.Bearer(request));
                var body = await Fields(request);
                if (user == null || !store.IsGm(user.Value.Id))
                {
                    return Refused(user == null);
                }

                var player = store.Find(Text(body, "name") ?? "");
                if (player == null)
                {
                    return Program.Problem(404, "No such player.");
                }

                var freed = await tables.Free(player.Id, player.Name);
                store.Audit(user.Value.Name, $"freed {freed} character(s) of {player.Name}");
                return Results.Json(new { freed });
            });
        }

        private static IResult Refused(bool anonymous) =>
            anonymous ? Program.Problem(401, "Sign in first.") : Program.Problem(403, "Only a GM may do that.");

        private static IResult Gm(HttpRequest request, Store store, Func<string, IResult> work)
        {
            var user = store.Who(Program.Bearer(request));
            return user == null || !store.IsGm(user.Value.Id) ? Refused(user == null) : work(user.Value.Name);
        }

        private static async Task<IResult> Post(HttpRequest request, Store store, Func<string, JsonElement, IResult> work)
        {
            var body = await Fields(request);
            return Gm(request, store, gm => work(gm, body));
        }

        private static IResult OnPlayer(Store store, JsonElement body, Func<Store.Player, IResult> work)
        {
            var player = store.Find(Text(body, "name") ?? "");
            return player == null ? Program.Problem(404, "No such player.")
                : player.Gm ? Program.Problem(403, "That is a GM. Only whoever runs the server can do that to a GM.")
                : work(player);
        }

        private static string Text(JsonElement body, string key) =>
            body.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

        /// <summary>The request's JSON object, or an empty one for anything else.</summary>
        private static async Task<JsonElement> Fields(HttpRequest request)
        {
            try
            {
                if (request.ContentLength is null or > 16 * 1024)
                {
                    throw new JsonException();
                }

                using var document = await JsonDocument.ParseAsync(request.Body);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    return document.RootElement.Clone();
                }
            }
            catch (JsonException)
            {
            }

            using var empty = JsonDocument.Parse("{}");
            return empty.RootElement.Clone();
        }
    }
}
