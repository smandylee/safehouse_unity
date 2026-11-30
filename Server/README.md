# Safehouse server

Accounts, cloud saves, and (next) live GM sessions, kept in one SQLite file.
It compiles the game's own rules (`Assets/_Project/Scripts/Core`) and save formats, so whatever it accepts
the game can open.

## Run it

Needs the .NET 9 SDK.

```
cd Server/Safehouse.Server
dotnet run
```

It listens on `http://localhost:5080` and creates `safehouse.db` next to the project (git-ignored: it holds
every player's account and saves). Change either in `appsettings.json`, or on the command line:

```
dotnet run -- --urls http://localhost:5081 --Database D:/safehouse/safehouse.db
```

The game only speaks plain HTTP to `localhost`; everyone else connects over HTTPS, through a proxy on the same
machine (see Deploy). Do not open 5080 to the internet.

Accounts need an invite code. `dotnet run -- invite 5` prints one good for five accounts, once.
If a GM disappears with a player's character seated, stop the server and run `dotnet run -- release NAME`.

## Deploy

`deploy/` holds the systemd unit, the Caddy config (HTTPS) and the daily backup (kept 14 days in
`/var/backups/safehouse`, on the same disk). Build here, not on a small server:

```
dotnet publish Safehouse.Server -c Release -r linux-x64 --self-contained -o publish
```

## In the game

SETTINGS → CLOUD SAVE: enter the server address, a name and a password, then CREATE ACCOUNT (first time) or
SIGN IN. The data folder then syncs on sign-in, every two minutes, and on SYNC NOW.

- Play keeps working without the server; changes upload on the next sync.
- A file changed on two PCs since the last sync is never overwritten: the game asks which copy to keep, and
  the other one is kept in the data folder's `recovery/`.
- `cloud.json` in the data folder remembers the server, the sign-in, and what was last synced.

## Live GM tables

SESSION → ONLINE (needs the cloud-save sign-in):

- **GM:** pick a session, OPEN THIS SESSION ONLINE. The game syncs first, puts the session on the server, and
  shows a six-letter code. The GM keeps every tool; each change goes to the server and on to the players.
- **Players:** type the code, JOIN, then BRING A CHARACTER (the save as it is on this PC). A player moves,
  checks, attacks, marks arts and talks with their own character only; the server rolls everything.
- Players never receive the GM's secret rolls (`S1D100<=50`) or notes. Stage lines (FLASH, SHAKE, BGM, sounds,
  cut-ins) play on every screen; music, sounds and pictures play where that PC has a file of the same name in
  its `media/` folder.
- The server saves the session into the GM's cloud save after every change, and a table stays open (in memory)
  while the server runs: a GM who drops just opens it again.
- **Sitting down locks the character** (status `at_table` in its owner's cloud save, picked up by their game
  at once): no expeditions, trades, stash, gear or sheet changes until the table is done with them.
- **SETTLE** (GM) writes every character's result - health, active or downed, XP, roubles, items - straight
  into each player's cloud save, all or none, and closes the table. Players' games sync it in right away.
  A character the GM removes unsettled goes back to the status it sat down with (after a server restart,
  when that is no longer known, to downed).

The messages are documented in `Assets/_Project/Scripts/Data/TableProtocol.cs`.

## Smoke test

`Safehouse.Smoke` plays a short table against a running server (it creates two throwaway accounts there):

```
cd Server/Safehouse.Smoke
dotnet run -- http://localhost:5080 path/to/saves/<id>.json      # checks, prints ALL GOOD
dotnet run -- host http://localhost:5080                         # a stand-in GM: prints a code
dotnet run -- join http://localhost:5080 CODE path/to/save.json  # a stand-in player
```

## API (protocol 1)

| Method | Path | |
|---|---|---|
| GET | `/api/health` | `{ protocol, server }` |
| POST | `/api/register` | `{ name, password, invite }` → 201, 409 if taken, 403 without a valid invite |
| POST | `/api/login` | `{ name, password }` → `{ token, name }` |
| POST | `/api/logout` | |
| GET | `/api/files` | `[{ path, revision, hash, deleted }]` |
| GET | `/api/files/{path}` | the file; header `X-Revision` |
| PUT | `/api/files/{path}?base=N` | the file → `{ revision }`; 409 if N is not the current revision |
| DELETE | `/api/files/{path}?base=N` | likewise |
| GET | `/api/table` | WebSocket: the live table (`TableProtocol`) |

`/api/files` needs `Authorization: Bearer {token}`. Files that sync: `account.json`, `saves/<id>.json`,
`expeditions/<id>.json`, `sessions/<id>.json`, up to 4 MB each.

Passwords are stored as PBKDF2-SHA256 hashes and sign-in tokens as SHA-256 hashes; five wrong passwords in a
row lock a name for a minute.
