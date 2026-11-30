using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Safehouse.Core;
using Safehouse.Data;

namespace Safehouse.Server
{
    /// <summary>
    /// The Safehouse server. Run it with <c>dotnet run</c> from this folder; it listens on the "Urls" setting
    /// (appsettings.json, localhost:5080 by default) and keeps everything in the "Database" file.
    ///
    /// HTTP API (version <see cref="CloudProtocol.Version"/>), JSON unless noted:
    ///   GET    /api/health                      → { protocol, server }
    ///   POST   /api/register  { name, password, invite } → 201, or 409 if the name is taken
    ///   POST   /api/login     { name, password } → { token, name }
    ///   POST   /api/logout                      (Bearer token)
    ///   GET    /api/files                       → [{ path, revision, hash, deleted }]
    ///   GET    /api/files/{path}                → the bytes; header X-Revision
    ///   PUT    /api/files/{path}?base=N         bytes → { revision }, 409 { revision } if N is not current
    ///   DELETE /api/files/{path}?base=N         → { revision }, 409 likewise
    ///   GET    /api/table                       WebSocket: the live GM table (TableProtocol)
    /// Every /api/files call needs "Authorization: Bearer {token}".
    /// </summary>
    public static class Program
    {
        private static readonly Regex NamePattern = new Regex("^[A-Za-z0-9_-]{3,24}$", RegexOptions.Compiled);
        private static readonly ConcurrentDictionary<string, (int Count, DateTimeOffset Since)> Failures =
            new ConcurrentDictionary<string, (int, DateTimeOffset)>();

        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = CloudProtocol.MaxBytes + 1024);
            var database = builder.Configuration["Database"] ?? "safehouse.db";
            var store = new Store(Path.GetFullPath(database, builder.Environment.ContentRootPath));
            if (args.Length > 0 && args[0] == "invite")
            {
                var uses = args.Length > 1 && int.TryParse(args[1], out var count) ? Math.Clamp(count, 1, 100) : 1;
                Console.WriteLine($"Invite code for {uses} account(s), shown only now: {store.Invite(uses)}");
                return;
            }

            if (args.Length > 1 && args[0] == "release")
            {
                Console.WriteLine($"Released {TableHub.Release(store, args[1])} character(s). Run this with the server stopped.");
                return;
            }

            var open = builder.Configuration["OpenRegistration"] == "true";
            builder.Services.AddSingleton(store);
            // Behind the HTTPS proxy on this machine the caller is in X-Forwarded-For (trusted from loopback only).
            builder.Services.Configure<ForwardedHeadersOptions>(options => options.ForwardedHeaders = ForwardedHeaders.XForwardedFor);
            // Signing in hashes a password, which is slow on purpose: ten tries a minute per address, in or up.
            builder.Services.AddRateLimiter(options =>
            {
                options.RejectionStatusCode = 429;
                options.AddPolicy("accounts", context => RateLimitPartition.GetFixedWindowLimiter(
                    context.Connection.RemoteIpAddress?.ToString() ?? "?",
                    _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) }));
            });
            var catalog = CatalogLoader.Load();
            var tables = new TableHub(store, GearLoader.Load(catalog), CombatLoader.Load().Rulebook, catalog);
            var app = builder.Build();
            app.UseForwardedHeaders();
            app.UseRouting();
            app.UseRateLimiter();
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(30) });

            app.MapGet("/api/health", () => Results.Json(new { protocol = CloudProtocol.Version, server = "safehouse" }));

            app.MapPost("/api/register", async (HttpRequest request) =>
            {
                var (name, password, invite) = await Credentials(request);
                if (name == null || !NamePattern.IsMatch(name))
                {
                    return Problem(400, "A name is 3 to 24 letters, digits, '-' or '_'.");
                }

                if (password == null || password.Length < 8 || password.Length > 128)
                {
                    return Problem(400, "A password is 8 to 128 characters.");
                }

                var refused = store.Register(name, password, invite, open);
                return refused == null ? Results.Json(new { name }, statusCode: 201)
                    : Problem(refused.StartsWith("That name", StringComparison.Ordinal) ? 409 : 403, refused);
            }).RequireRateLimiting("accounts");

            app.MapPost("/api/login", async (HttpRequest request) =>
            {
                var (name, password, _) = await Credentials(request);
                if (name == null || name.Length > 24 || password == null || password.Length > 128)
                {
                    return Problem(400, "Send a name and a password.");
                }

                // per address, so nobody can lock a friend out by guessing at their name
                var key = request.HttpContext.Connection.RemoteIpAddress + "|" + name.ToLowerInvariant();
                if (Failures.Count > 10000)
                {
                    Failures.Clear();
                }

                if (Failures.TryGetValue(key, out var failed) && failed.Count >= 5
                    && DateTimeOffset.UtcNow - failed.Since < TimeSpan.FromMinutes(1))
                {
                    return Problem(429, "Too many wrong passwords. Wait a minute and try again.");
                }

                var token = store.SignIn(name, password);
                if (token == null)
                {
                    Failures.AddOrUpdate(key, _ => (1, DateTimeOffset.UtcNow), (_, old) =>
                        DateTimeOffset.UtcNow - old.Since > TimeSpan.FromMinutes(5) ? (1, DateTimeOffset.UtcNow) : (old.Count + 1, DateTimeOffset.UtcNow));
                    return Problem(401, "Wrong name or password.");
                }

                Failures.TryRemove(key, out _);
                return Results.Json(new { token, name = store.Who(token)?.Name ?? name });
            }).RequireRateLimiting("accounts");

            app.MapPost("/api/logout", (HttpRequest request) =>
            {
                var token = Bearer(request);
                if (token != null)
                {
                    store.SignOut(token);
                }

                return Results.NoContent();
            });

            app.MapGet("/api/files", (HttpRequest request) =>
            {
                var user = store.Who(Bearer(request));
                return user == null
                    ? Problem(401, "Sign in first.")
                    : Results.Json(store.Files(user.Value.Id).Select(file =>
                        new { path = file.Path, revision = file.Revision, hash = file.Hash, deleted = file.Deleted }));
            });

            app.MapGet("/api/files/{**path}", (HttpRequest request, HttpResponse response, string path) =>
            {
                var user = store.Who(Bearer(request));
                if (user == null)
                {
                    return Problem(401, "Sign in first.");
                }

                if (!CloudProtocol.IsSyncable(path))
                {
                    return Problem(400, "Not a file that syncs.");
                }

                var file = store.Read(user.Value.Id, path);
                if (file == null)
                {
                    return Problem(404, "No such file.");
                }

                response.Headers["X-Revision"] = file.Value.Revision.ToString();
                return Results.Bytes(file.Value.Content, "application/json");
            });

            app.MapPut("/api/files/{**path}", async (HttpRequest request, string path, long? @base) =>
            {
                var user = store.Who(Bearer(request));
                if (user == null)
                {
                    return Problem(401, "Sign in first.");
                }

                var bytes = await Body(request);
                if (bytes == null)
                {
                    return Problem(413, "The file is too large.");
                }

                try
                {
                    CloudProtocol.Check(path, bytes);
                    // only the server locks a character; an uploaded lock would be one nothing ever ends
                    if (path.StartsWith("saves/", StringComparison.Ordinal) && ProfileSerializer.FromJson(ProfileMigrations.Upgrade(
                        ProfileSerializer.Parse(System.Text.Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF')))).Status == CharacterSheet.AtTable)
                    {
                        return Problem(423, "That character is marked as at a GM table; use the server's copy.");
                    }

                    if (!store.HasRoom(user.Value.Id, path, bytes.Length))
                    {
                        return Problem(413, "Your cloud save is full.");
                    }
                }
                catch (ValidationException error)
                {
                    return Problem(400, error.Message);
                }

                return TryWrite(store, user.Value.Id, path, bytes, @base ?? 0);
            });

            app.MapDelete("/api/files/{**path}", (HttpRequest request, string path, long? @base) =>
            {
                var user = store.Who(Bearer(request));
                if (user == null)
                {
                    return Problem(401, "Sign in first.");
                }

                return CloudProtocol.IsSyncable(path)
                    ? TryWrite(store, user.Value.Id, path, null, @base ?? 0)
                    : Problem(400, "Not a file that syncs.");
            });

            // The live table: a WebSocket per game, signed in like the files API (see TableHub, TableProtocol).
            app.Map("/api/table", async (HttpContext context) =>
            {
                var user = store.Who(Bearer(context.Request));
                if (user == null)
                {
                    context.Response.StatusCode = 401;
                    return;
                }

                if (!context.WebSockets.IsWebSocketRequest)
                {
                    context.Response.StatusCode = 400;
                    return;
                }

                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                await tables.Serve(socket, user.Value.Id, user.Value.Name, context.RequestAborted);
            });

            app.Run();
        }

        private static IResult TryWrite(Store store, long user, string path, byte[] bytes, long expected)
        {
            try
            {
                return Written(store.Write(user, path, bytes, expected));
            }
            catch (StorageException error)
            {
                return Problem(423, error.Message);
            }
        }

        private static IResult Written((bool Written, long Revision) result) =>
            Results.Json(new { revision = result.Revision }, statusCode: result.Written ? 200 : 409);

        private static IResult Problem(int status, string message) => Results.Json(new { error = message }, statusCode: status);

        private static string Bearer(HttpRequest request)
        {
            var header = request.Headers.Authorization.ToString();
            return header.StartsWith("Bearer ", StringComparison.Ordinal) ? header.Substring(7).Trim() : null;
        }

        private static async Task<(string Name, string Password, string Invite)> Credentials(HttpRequest request)
        {
            try
            {
                using var document = await JsonDocument.ParseAsync(request.Body);
                var root = document.RootElement;
                string Text(string key) => root.ValueKind == JsonValueKind.Object && root.TryGetProperty(key, out var value)
                    && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                return (Text("name")?.Trim(), Text("password"), Text("invite"));
            }
            catch (JsonException)
            {
                return (null, null, null);
            }
        }

        /// <summary>The request body, or null if it is over the limit.</summary>
        private static async Task<byte[]> Body(HttpRequest request)
        {
            using var memory = new MemoryStream();
            var buffer = new byte[81920];
            int read;
            while ((read = await request.Body.ReadAsync(buffer, 0, buffer.Length)) > 0)
            {
                memory.Write(buffer, 0, read);
                if (memory.Length > CloudProtocol.MaxBytes)
                {
                    return null;
                }
            }

            return memory.ToArray();
        }
    }
}
