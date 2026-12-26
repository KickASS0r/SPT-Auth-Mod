# Authenticator for SPT 5.0 and 4.1

Deutsche Fassung: [README.md](README.md)

Server mod that gives SPT a real password sign-in. Without the password there is no access to a profile, not even for traders, flea market, inventory or raids.

![Accounts in the web console](showcase/authenticator-01-accounts.jpg)

## What the mod does
- **Password sign-in.** Passwords are stored only as Argon2id hashes, in an SQLite database inside the mod folder.
- **Session token instead of profile ID.**
  - After signing in, the launcher receives a random token (96 bits). The game sends it as `PHPSESSID`.
  - A bare profile ID is always rejected. A token is only valid from the IP address used to sign in.
  - A token expires after 4 hours without activity, at the latest after 24 hours.
- **Hidden profile list.** Without a sign-in the server returns no profiles; signed in, only your own.
- **Throttling.**
  - Failed attempts are counted per IP (10) and per user (5) within 15 minutes, followed by a 15-minute lockout.
  - Requests without a valid token are counted per IP (30).
- **Existing profiles** get a one-time setup code when the server starts. The owner uses it to set the first password, so nobody can take over someone else's profile just by being first.
- **Forgot password.** "Forgot password?" in the launcher creates a one-time setup code that only the server operator sees (`setup-codes.txt` and the server log). The player gets the code from the operator and sets a new password with it; all old sessions end. The old password keeps working until then, so a request by someone else locks nobody out. The answer is the same for every name, and requests are throttled per IP (3 per 15 minutes).
- **Invitations** (from 1.11.0). New players create their profile with a one-time invitation from the operator, see "Invitations".
- **Security notices** (from 1.11.0). SPT AUTH Host reports lockouts, new accounts, reset passwords and sign-ins from new addresses.
- **SIC default account** (from 1.11.0). A starting password of the web console works on the server PC only, whatever the user is called.
- **Dangerous actions** (remove profile, wipe, change password) also require the current password.

## Requirements
- SPT server 5.0 (mod range `~5.0.0-0`, tested with `5.0.0`) or 4.1 from 4.1.7 (mod range `~4.1.7`, tested with `4.1.7-RELEASE` and Fika 2.4.2).
- Since 1.7.0 the mod is part of the **SPT AUTH Host** package (`SPT.Auth.Host-<version>.zip` or `-SPT4.1.zip`) and has its version. There is no package of its own any more.

  No separate .NET install needed; the mod runs inside the server process.
- Windows x64 (tested) or Linux x64 (native SQLite included, untested). Other platforms are not supported.
- For players, a launcher with password sign-in, e.g. **SPT AUTH** 1.0.0 or later. The official SPT launcher cannot sign in.
- For the admin page `/authenticator`, the server's web console (SIC), which is on by default.
- To build: .NET SDK 10 (tested with 10.0.405) and an SPT installation of the target line (5.0 or 4.1) for the server libraries.

## Installation
1. Stop the server.
2. Extract the SPT AUTH Host ZIP into the SPT folder, i.e. the folder that contains `SPT_Runtime`. The mod then lives in `SPT_Runtime\user\mods\Authenticator\`. An update keeps `config.json` and `data\`.
3. Start `SPT.Auth.Host.exe`. On a new installation the host asks whether password protection should be on; later you can switch it in the host's settings. Then start the server. The server window shows `[Authenticator] Active: …` or `Disabled`. Without the host and without an answer the protection is on.
4. Setup codes for existing profiles are in `user\mods\Authenticator\data\setup-codes.txt`. Hand the codes to the players, then delete the file. A code is valid for 72 hours; expired codes are regenerated at the next server start.

**Important:** With the mod active, the official SPT launcher can no longer sign in because it has no password field. You need a launcher with password support, for example SPT AUTH (a fork of SPT Echo).

## Settings (`config.json`)
The file is created on first start. SPT AUTH Host switches `Enabled` too (settings, "Password protection"). Changes apply after a server restart.

| Key | Default | Meaning |
|---|---|---|
| `Enabled` | `true` | `false` turns the mod off completely; the server behaves as without the mod. |
| `AllowRegistration` | `true` | Allow creating new profiles from the launcher |
| `RequireInvitation` | `true` | Since 1.11.0: new profiles only with an invitation. The server PC itself needs none. If an older `config.json` lacks the entry, registration stays open until you switch it (host, SIC or `requireinvite on`). |
| `InvitationHours` | `72` | Since 1.11.0: validity of new invitations (1 to 720), can be changed when creating one |
| `ProtectSicDefaultUser` | `true` | Since 1.11.0: no SIC user can sign in from another computer with a starting password (the shipped one and the one in `http.json`) until it is changed. So do not write your own password into `http.json` as well. `http.json` is not modified. Also applies with `Enabled: false`. |
| `SecurityNotices.Enabled` | `true` | Since 1.11.0: security notices to SPT AUTH Host, on Linux to the service log. The audit log in the SIC keeps running either way. |
| `SecurityNotices.NewAddress` | `true` | Since 1.11.0: also report when a player signs in from a new address. Changing IP addresses make this more frequent. |
| `AllowPasswordReset` | `true` | Allow "forgot password" (the code goes to the operator) |
| `BindSessionToIp` | `true` | Token only valid from the sign-in IP |
| `SessionIdleMinutes` | `240` | Expiry without activity. An open launcher keeps the session alive up to `SessionMaxHours` |
| `SessionMaxHours` | `24` | Maximum session length |
| `SetupCodeHours` | `72` | Validity of setup codes |
| `MinPasswordLength` | `8` | Minimum password length |
| `MaxFailedLoginsPerIp` / `MaxFailedLoginsPerUser` | `10` / `5` | Failed attempts before lockout |
| `MaxInvalidTokensPerIp` | `30` | Requests without a valid token before lockout |
| `MaxRegistrationsPerIp` | `3` | New profiles per IP within the time window |
| `MaxPasswordResetsPerIp` | `3` | "Forgot password" requests per IP within the time window |
| `FailureWindowMinutes` / `LockoutMinutes` | `15` / `15` | Time window and lockout duration |
| `AnonymousWebSockets` | `["/sain/websocket/"]` | Server WebSockets of other mods that connect without any sign-in and may stay open (exact path). Default: SAIN preset sync, which only sends "preset changed" notices. Empty list = every server WebSocket needs a valid token. If an older `config.json` lacks the entry, the default applies. |
| `AnonymousRoutes` | `["/fika/presence/get", "/fika/location/raids", "/fika/client/check/version"]` | Since 1.10.1: HTTP routes that a tool on an address from `AnonymousRouteAddresses` may call without signing in (exact path). They are always passed on without a profile. Empty list = off. If an older `config.json` lacks the entry, the default applies. |
| `AnonymousRouteAddresses` | `["127.0.0.1", "::1"]` | Since 1.10.1: fixed addresses that may use `AnonymousRoutes`. Default: this machine only. |
| `BlockSecretFileDownloads` | `true` | Since 0.8.0: requests whose path or parameters point at secret server files (`user/mods/Authenticator/data`, `user/credentials`, `user/certs`, `fika.jsonc`, `fika-server/assets/scripts`, `HeadlessConfig.json`) get 403 and a warning in the log. Also applies with `Enabled: false`. |
| `ProfileHistory.Enabled` | `true` | Profile history (from 0.5.0): copies of every profile in `data/profile-history.db`. Also runs with `Enabled: false`. |
| `ProfileHistory.KeepLast` | `50` | Newest copies kept per profile (5 to 1000) |
| `ProfileHistory.KeepDailyDays` | `30` | Plus the last copy of each day for this many days (0 = none) |
| `ProfileHistory.ScanSeconds` | `10` | How often the mod looks for changed profile files |
| `ProfileHistory.ActiveBlockMinutes` | `3` | Rollback is blocked while the player was active within this many minutes. After the game was closed normally it is free after 5 seconds |
| `ProfileUpload.Enabled` | `true` | Taking profiles along (from 1.10.0). `false` switches the whole function off: no download, no upload, nothing is put in place |
| `ProfileUpload.RequireApproval` | `true` | Every upload waits for the server owner's approval. `false`: it is put in place by itself once the player is offline |
| `ProfileUpload.MaxMegabytes` | `25` | Largest accepted profile file (1 to 28) |
| `AllowModInstall` | `true` | From 1.13.0: missing mods can be installed from the Forge in the SIC, see "Installing missing mods". `false`: links only |

A broken `config.json` does **not** turn protection off. The mod logs an error and keeps working with the defaults.

## Administration in the SIC (`/authenticator`)
The mod adds its own page to the server's SIC web console (link on the SIC start page under "Mods"). Only SIC users with administrator rights can open it.
- **Overview:** mod on/off, number of accounts (with password, waiting, blocked), active sessions, whether registration and "Forgot password" are on.
- **Accounts:** state, password set since, open setup code, last sign-in, number of sessions. Actions:
  - *Setup code*: creates a new one-time code (e.g. for a forgotten password). It is shown on the page only this once and is never stored or logged in plain text. The current password keeps working until the code is used.
  - *End sessions*: signs the profile out everywhere; a running game loses its connection.
  - *Force offline* (only shown while the player counts as online or in a raid): last resort when a player is certainly gone but stays online. After a warning all sessions end, and rollbacks and approved uploads are possible at once. A running raid and everything not saved yet is lost. Service tokens stay valid: a headless client that still runs counts as online again with its next request. Console: `forceoffline <profile>`.
  - *Block / Unblock*: a blocked account cannot sign in, redeem a code or request a password reset; its sessions end at once.
- **Sessions:** profile, address, sign-in time, last request. Tokens are never shown.
- **Invitations** (from 1.11.0): create, list and revoke them, and decide whether new players need one.
- **Service tokens** (from 0.3.0): fixed tokens for clients without a player, e.g. a Fika headless client. Choose account, name and allowed IP addresses (1 to 8, required). The token is shown once and stored only as a hash. It has no time limit but is valid only from the listed addresses and only for game requests and WebSockets, never for the account API (sign-in, password, wipe, remove). Use it where the client expects its session id (`-token=`, cookie `PHPSESSID`). *Revoke* ends it at once; blocking the account revokes all its service tokens.
- **Profile history** (from 0.5.0): the mod stores a copy whenever a profile file changes (only when the content is new, Brotli-compressed, about 8 KB instead of 60 KB). Pick the tab and a profile: list with time, reason (saved by the server, stored by hand, before a rollback), level, items and roubles. *Store a copy now* stores a copy at once. *Roll back* puts a copy back after confirmation: the mod first stores the current state (reason "before a rollback", so every rollback can be undone), writes the file and reloads the profile in the server. Blocked while the player is online or in a raid. Retention: the newest `KeepLast` copies plus the last copy of each day for `KeepDailyDays` days.
- **Profile uploads** (from 1.10.0): see "Taking a profile along".
- **Audit log:** the newest 150 events (sign-ins, failures, lockouts, admin actions with the SIC user). Passwords, codes and tokens never appear in it.

The page is protected exactly as well as the SIC itself. By default the SIC lets visitors from the server machine in without a password (`http.json`: `webAuthenticationConfig.requireCredentialsOnLocalhost: false`); other machines need an SIC sign-in with administrator rights. Change the SIC default account before any access from outside. From 1.11.0 the mod accepts this account with its starting password on the server PC only; open the SIC there and change the password, then the setting in `http.json` applies again without a restart.

With SPT AUTH Host or the server mod `SptAuth.Server` 1.3.0 or later, the profile history is also available as console commands: `history <profile> [all]`, `snapshot <profile|all>`, `rollback <profile> <copy>`.

From 0.6.0 the account actions of the SIC page are console commands too: `accounts` (accounts with password, block, sessions), `setupcode <profile>` (new setup code; the reply line starts with `@secret`, SPT AUTH Host shows it only in its window and keeps it out of its log, the server log only notes that a code was issued), `logout <profile>`, `block <profile>`, `unblock <profile>`. Audit entries say "Console: server console". `accounts --json` and `history <profile> --json` give one machine-readable line for the players view of SPT AUTH Host.

From 0.7.0 service tokens on the console: `servicetoken <profile> <ip[,ip]> [name] [--json]` (new token, reply line starts with `@secret`, never in the server log; an older token of the same profile with the same name is revoked), `servicetokens [--json]` (list without the token value), `revoketokens <profile>`. SPT AUTH Host 1.3.0 uses them to set up Fika headless clients with one click (token for 127.0.0.1 only, name "SPT AUTH Host", written straight into `HeadlessConfig.json`).

From 1.11.0 invitations and notices: `invite <address> [--profile <profile>] [--hours N] [--nopin] [note]` (reply line starts with `@secret`, never in the log), `invites`, `revokeinvite <#number>`, `requireinvite <on|off>`, `security [--since <number>]` (security notices from the audit log), `authstatus` (protection, registration, state of the SIC account). `invite`, `invites`, `security` and `authstatus` accept `--json`.

Texts: English, German when the server runs in German.

## Invitations (from 1.11.0)
An invitation is one line of text that starts with `SPTAUTH1:`. It holds the server name, the address, the fingerprint of the server certificate, a one-time code and the expiry date. The player pastes it into "Add server" in the SPT AUTH launcher (1.11.0 or later) and then has to neither type the address nor compare the certificate.

- **Create one:** in SPT AUTH Host under "Players", "Invite…", in the SIC on the tab "Invitations", or with `invite`. Enter the address the player uses to reach your server, for example the one in the VPN.
- **Existing profile:** `invite <address> --profile <profile>` wraps a new setup code in an invitation. The player sets the password with it; an older setup code stops working. Such an invitation is not in the list and cannot be revoked with `revokeinvite`; a new setup code replaces it.
- **Who needs one:** new installations require an invitation for every new profile. After an update from an older version registration stays open until you switch it. Existing players sign in as before.
- **Send it directly:** whoever has the text can redeem the invitation. Send it only to the player, not to a public channel. It is shown once and not stored.
- **Your own reverse proxy with its own certificate:** create the invitation without the fingerprint (untick the box in the host or use `--nopin`), otherwise the launcher aborts.
- **Proxy or TCP tunnel** (for example playit or ngrok): if such a program on the server PC passes connections on without a header like `X-Forwarded-For`, every visitor looks like the server PC itself. The invitation rule then has no effect, and neither has any other rule for the server PC. The SIC is then open without a password as well: first set your own password there, then set `requireCredentialsOnLocalhost` to `true` in `http.json`. Both are needed, because the starting password keeps working for such visitors. Use a VPN such as WireGuard instead, or set `AllowRegistration` to `false` and bring new players in with `importprofile`.
- **Older launchers** can sign in to a server that requires invitations but cannot create a new profile.
- **Going back to 1.10.3 or older:** those versions do not know the invitation rule, so registration is open again.

## Taking a profile along (from 1.10.0)
Players download their profile in the SPT AUTH launcher, play on their own server and upload it again. This only works for their own, signed-in profile.

- **Approval:** an upload waits in the SIC under "Profile uploads" (and in SPT AUTH Host under "Players"), with level, items and roubles before and after. Once approved, it replaces the profile as soon as the player has closed the game (after a crash only after `ActiveBlockMinutes`).
- **Switches:** in the SIC or on the console you can switch off the approval (`uploads approval off`) or the whole function (`uploads off`). While it is off nobody can download or upload, and the launcher does not offer it. Waiting uploads stay where they are.
- **No merging:** an upload replaces the state on the server. If the player goes on playing on the server between approval (or upload, while the approval is off) and replacement, the upload waits for a new decision.
- **Undo:** the state before is in the profile history. No uploads are taken while the profile history is off.
- **Checks:** profile ID, account and user name, same SPT line, duplicate names, whether the server can load the file. Items the server does not know are reported in the SIC and the server log, but do not hold back an upload while the approval is off.
- **Not detectable:** whether a player edited the profile on their own PC.
- **Console:** `uploads [on|off] [approval on|off]`, `approveupload <profile> <#number>`, `rejectupload <profile> <#number>` (`uploads` shows the number, so the decision hits exactly the upload you looked at), `importprofile <file>`. `importprofile` takes a profile file from the server PC, also one of a new player; then issue a setup code with `setupcode <profile>`.
- **Several servers:** every server needs the profile with the same ID. The first time, the owner of the second server brings it in with `importprofile`; after that the player can upload there. Nothing is synchronised by itself; the state uploaded last counts.

## Installing missing mods (from 1.13.0)
When a player uploads a profile, the launcher (1.13.0 or later) also sends a list of the mods they have at home. If the server lacks some of them, the SIC shows the button "Missing mods (3)…" under "Profile uploads", with links to the mod pages on the Forge (sp-mod.com).

- **Order:** mods whose files mention items of the profile that the server does not know come first. Nothing is preselected. This is a hint, not proof, and not every unknown item can be traced to a mod.
- **Installing:** choose mods, "Check selection…", then "Install and restart the server". Nothing is loaded before you agree; it is the newest checked version for your SPT, together with the mods it needs. If a mod asks for another one in a certain version, that one is taken. A needed mod that is already there in another version stays, and the page names it.
- **SIC password:** before installing, the page asks for user and password of a SIC administrator, also on the server PC. The starting password does not count. If you changed accounts since the server started, restart the server first. Whoever gets into the SIC on the server PC without signing in can set a password there, though; only `requireCredentialsOnLocalhost: true` in `http.json` closes that completely.
- **Restart:** the server saves and restarts by itself. Players in the game are warned one minute before. Under SPT 5.0 it also waits for a running raid, 30 minutes at most; SPT 4.1 does not tell whether a raid is running. Until then the installation can be taken back.
- **If it goes wrong,** SPT AUTH takes all mods of this installation out again and starts the server without them: when it does not start, when SPT switches all mods off, when the password protection does not answer, or when the server fails within 30 seconds after that. The SIC names the reason.
- **What is there stays:** nothing is replaced or updated. If a folder with that name exists, if the package has files outside the mod folders, or if it differs from the file list of the Forge, it is refused. Please install it by hand then.
- **Mods with a part for the game:** if the game lies next to the server, this part goes into the folder `BepInEx` and the mod sync hands it out. Otherwise players need it from the mod page.
- **Needed:** the server was started by SPT AUTH Host or SPT AUTH for Linux 1.13.0 or later, and the SIC is not open to everybody. Otherwise there are only the links. Linux needs `libarchive-tools` for .7z packages.
- **Trust:** a mod is a program and runs with all rights of the server. The list comes from the player and is only a suggestion. Only install what you trust yourself. The Forge names no checksum; SPT AUTH only compares size and file list.
- **What the Forge learns:** when you open the list, the server asks it for the identifiers of the missing mods and your SPT version, without any player or profile data.
- **Switching it off:** `"AllowModInstall": false` in `config.json`, then restart the server. The list with the links stays.

## Fika (SPT 4.1)
Tested with Fika server 2.4.1 and 2.4.2, Fika.Headless 1.5.3 and the Fika Headless Manager on SPT 4.1.6. Nothing to set up for normal players:
- All `/fika/*` routes go through the token check like every game route. In raid requests the Fika client sends the real profile ID from the game profile, never the token, so no translation is needed.
- Fika WebSockets (notifications, headless) sign in with `Authorization: Basic base64(<token>:)`. The mod checks the token and rewrites the header to the profile ID. A bare profile ID or a missing header is refused.
- The Fika web API (`/fika/api/*`) has its own API key (`apiKey` in `fika.jsonc`); the mod stays out of it.
- All players start through SPT AUTH (session token). Raid traffic between clients (UDP) is not affected.

**Status tools such as Fika Hub (since 1.10.1):** they ask for players, raids and the Fika version without signing in. On the same machine this works out of the box, because the three read-only routes are listed in `AnonymousRoutes`. If the tool runs on another machine, add its fixed IP to `AnonymousRouteAddresses` and restart the server.
- Only list read-only routes that do not depend on a profile. The answers contain player names, raids and profile IDs.
- Requests through a reverse proxy (header `X-Forwarded-For`, `X-Real-IP` or `Forwarded`) never count as local. If your proxy sets none of these headers, every visitor looks local: empty `AnonymousRoutes` in that case.
- The lockout after `MaxInvalidTokensPerIp` now only covers requests without a valid sign-in. Players signed in on the same machine keep playing, and new sign-ins work too.

**Setting up a headless client:**
1. Fika creates headless profiles itself (`headless.profiles.amount` in `fika.jsonc`). The mod recognises them and issues **no** setup codes for them; a headless profile never signs in with a password.
2. In the SIC at `/authenticator`, tab "Service tokens", create a token for the headless profile. As address enter the IP of the machine that runs the headless client (same machine: `127.0.0.1`).
3. In `user\mods\fika-server\assets\scripts\<profile ID>\HeadlessConfig.json` (or the copy next to the headless client) put the service token into `ProfileId` instead of the profile ID. The headless manager then starts the game with `-token=<service token>`.
4. The headless manager checks the server without a cookie first (`/fika/presence/get`, `/singleplayer/bundles`, `/files/bundle/*`). The mod lets these three paths through anonymously, but **only** from addresses listed on a service token. None of them names a profile.

Tested with a real headless client: it starts with a service token, reports ready to Fika and, when a player requests it, creates and hosts a raid. A player joined such a raid through SPT AUTH and played it to the end. The headless shows up in the dialog behind "HOST RAID"; tick "Use Headless Host" there, otherwise your own client hosts. Not tested: several players at once.

SPT 4.1: the BepInEx preloader `spt-prepatch` fetches `/singleplayer/customEnumEntries` when any client starts, before there is a session. The route holds no profile data and is therefore open anonymously, like `ping` and `version`.

## File sync mods (NarcoNet and similar)

Mods that push files from the server to clients (e.g. NarcoNet) must never serve `SPT_Runtime/user/mods`: it holds the Authenticator database, setup codes and the Fika `apiKey`. Since 0.8.0 the Authenticator blocks such downloads (`BlockSecretFileDownloads`) and warns at startup when `NarcoNet-Server/config.yaml` serves `SPT_Runtime/user/mods` without these exclusions:

```yaml
exclusions:
  - SPT_Runtime/user/mods/Authenticator/data
  - SPT_Runtime/user/mods/fika-server/assets/configs/fika.jsonc
  - SPT_Runtime/user/mods/fika-server/assets/scripts
```

If the files were already handed out, issue new setup codes and set a new Fika `apiKey`.

## Removal
Stop the server, delete the folder `user\mods\Authenticator` and start the server again. The mod changes no profiles, no server settings and no game files. Afterwards the server and the official SPT launcher work as before. The passwords disappear with the folder, and so do the SIC page and its link.

## Network access
The mod opens no connections to the outside, collects no data and has no telemetry. It only answers requests to your SPT server.

## License
MIT, see `LICENSE-SPT-AUTH.txt` in the SPT folder. Bundled libraries (Microsoft.Data.Sqlite, SQLitePCLRaw, SQLite): `LICENSE-SPT-AUTH-ThirdParty.txt`.

## Limits
- The connection to the server uses HTTPS, but the game does not verify the certificate. Someone who can read traffic on the same network could capture a token. For access over the internet, put a VPN such as WireGuard in front and do not expose the port directly.
- Several players behind the same IP share the per-IP throttling.
- The server's SIC web console has its own sign-in. The mod only restricts starting passwords to the server PC (`ProtectSicDefaultUser`). If sign-in is switched off altogether in `http.json`, it only warns. It cannot detect a weak password you chose yourself.

## Launcher API (`/authenticator/v1`, JSON)
| Method and path | Body | Response |
|---|---|---|
| `POST /login` | `{username, password}` | `{ok, token, username, profileId, idleMinutes, maxHours}` |
| `POST /setup` | `{username, setupCode, newPassword}` | same as login; for an existing password (reset) all other sessions end |
| `POST /forgot` | `{username}` | always `{ok}`; code only for the operator |
| `POST /register` | `{username, password, edition, invitation}` | same as login; `invitation` is the code from the invitation. Errors `invitation_required` (code missing) and `invitation_invalid` (wrong, expired, used or revoked) |
| `GET /session` | – | session data or 401 |
| `POST /presence` | `{open}` | launcher is open (every 30 s, shown as "online") or closes (the game of this session then counts as closed too) |
| `GET /profile` | – | your own profile file; 403 `transfer_disabled` when the function is off |
| `GET /upload` | – | `{ok, transferEnabled, uploadEnabled, approval, maxBytes, uploadState, uploadTimeUtc, uploadNote}` |
| `POST /upload` | profile file | same as `GET /upload`; states `pending`, `approved`, `applied`, `rejected`, `failed` |
| `POST /uploadmods` | `{mods:[{guid, name, version, items}]}` | `{ok}`; mods of the player for their last upload, once and at most 10 minutes after it |
| `POST /logout` | `{}` | `{ok}` |
| `POST /password` | `{currentPassword, newPassword}` | `{ok}`, ends all other sessions |
| `POST /remove` | `{password}` | `{ok}` |
| `POST /wipe` | `{password, edition}` | `{ok}` |

The token is sent as the cookie `PHPSESSID`. The game is started with `-token=<token>`. Errors come back as `{ok:false, error}`, lockouts additionally with `retryAfterSeconds` and the `Retry-After` header. The launcher routes `/launcher/v2/login`, `register`, `remove` and `wipe` are blocked (403) while the mod is active. `/launcher/v2/profiles` and `profile` return only your own profile.

## Building
`build.ps1 -SptRuntime <SPT folder>\SPT_Runtime` (with `-Spt 4.1` for SPT 4.1) builds the mod from the same source against an SPT installation and puts it into `dist\stage` or `dist\stage-SPT4.1`. The package is built by `Auth Host\build.ps1`, which calls this script. The version is in `Auth Server\Version.props`. Differences between the lines sit under `#if SPT41` in the code.
