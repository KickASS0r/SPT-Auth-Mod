# SPT AUTH for Linux

Runs the SPT server on a Linux machine without a screen: as a service that starts with the system, with the command `sptauth` for everything else. Password protection, accounts, profile history and mod sync are the same as in SPT AUTH Host for Windows. Your players keep playing on Windows with the SPT AUTH launcher.

## Requirements

- Linux x86_64 with systemd, e.g. Ubuntu, Debian, Fedora, openSUSE or Arch.
- The folder `SPT_Runtime` of an SPT installation. It already contains SPT's Linux server (`SPT.Server.Linux`).
- ASP.NET Core Runtime 10 (10.0.16 or later) and ICU. If they are missing, the install script offers to get them.
- The matching package: `SPT.Auth.Linux-<version>.zip` for SPT 5.0, ending in `-SPT4.1` for SPT 4.1 from 4.1.7.

## Installation

Put the SPT folder in `/opt/spt`, as in the examples. The server then runs as its own user `sptauth`, and a hole in a mod normally affects only that user. `/home/<name>` works too, but the server then runs as `<name>` and shares its rights with everything that user owns, including the install script you later run as root.

1. Stop the server on Windows and copy `SPT_Runtime` to `/opt/spt/SPT_Runtime`. For a new installation unpack the archive from the [release page of SPT](https://github.com/SP-Tushonka/build/releases) into `/opt/spt` instead. If players should get your client mods through the mod sync, also copy `BepInEx` to `/opt/spt/BepInEx`. The game itself is not needed.
2. Unpack the package into `/opt/spt`: `sudo unzip -o SPT.Auth.Linux-<version>.zip -d /opt/spt`
3. Install: `sudo bash /opt/spt/install-linux.sh`

If your system has no `sudo` or your user may not use it, sign in as root with `su -` and leave out `sudo` in all commands.

Below `/home/<name>` the server runs as the user `<name>`, anywhere else the script creates the user `sptauth` for it. `SPT_Runtime` and `BepInEx` then belong to this user. The server normally sees nothing else of `/home`. It asks whether other computers may connect.

With `--yes --open` it runs without questions, `--port 6970` sets the port, `--uninstall` removes service and command. SPT, profiles and backups stay.

## Commands

| Command | Effect |
|---|---|
| `sudo sptauth start`, `stop`, `restart` | Start, save and stop, restart |
| `sudo sptauth status` | State, memory, protection, next restart |
| `sudo sptauth console` | Live output with input; Ctrl+C leaves, the server keeps running |
| `sudo sptauth logs` | Follow the log |
| `sudo sptauth backup`, `backups` | Back up now, list the backups |
| `sudo sptauth restore <file> [parts]` | Put a backup back; parts: `profiles,mods,settings`. SPT AUTH itself keeps its version |
| `sudo sptauth import <file>` | Take over profiles and accounts from a backup of the Windows host |
| `sudo sptauth schedule restart 05:00` | Daily restart, `off` switches it off |
| `sudo sptauth schedule backup 04:30` | Daily backup, the newest 7 are kept |
| `sudo sptauth network open 6969` | Open for other computers, `local` closes it again |
| `sudo sptauth protect on` | Password protection on or off |
| `sudo sptauth diagnose` | Which mods loaded, and why others did not |
| `sudo sptauth update` | Install a new version of SPT AUTH, `update check` only looks for one |

Everything else goes to the server console, e.g. `sudo sptauth players`, `sudo sptauth msg all Hello`, `sudo sptauth setupcode Alice` or `sudo sptauth accounts`. `sudo sptauth help` lists everything.

Players can take their profile along and upload it again: `sudo sptauth uploads` shows waiting uploads, `approveupload <profile> <number>` and `rejectupload <profile> <number>` decide, `uploads off` switches the function off completely.

If the server lacks mods a player has at home (from 1.13.0), the SIC lists them under "Profile uploads" with a link to the Forge. You can also install them there: the service warns players one minute before, restarts the server (under SPT 5.0 after a running raid) and takes the mods out again if it does not start properly with them. For mods packed as .7z run `sudo apt install libarchive-tools` first. The guide of the Authenticator has the details.

You can put a profile file in place yourself with `sudo sptauth importprofile /opt/spt/<file>.json`, also one of a new player (then `sudo sptauth setupcode <name>`). Put it in the SPT folder for this: the server does not see `/tmp` or the rest of `/home`. The user the server runs as must be allowed to read it. Delete it afterwards.

## Moving from a Windows PC

1. In SPT AUTH Host open "Backups" and click "Back up now" (host 1.8.0 or later).
2. Copy the ZIP to the Linux machine, e.g. to `/home/server`.
3. `sudo sptauth import /home/server/<backup>.zip`

Profiles, accounts, passwords and profile history are taken over. They replace those on the Linux server; the previous state is backed up first. Mods and settings stay as they are. If server mods from the backup are missing, the command names them. Play on only one of the two servers afterwards, they do not sync.

## Connecting players

1. `sudo sptauth network open`, then `sudo sptauth restart`.
2. Open the port (default TCP 6969) in the firewall of the machine, e.g. `sudo ufw allow 6969/tcp`, for a home connection also in the router, for a rented server in its control panel.
3. Invite every new player: `sudo sptauth invite <address>:6969 <note>` prints one line of text that the player pastes into "Add server" in the SPT AUTH launcher (1.11.0 or later). Send it only to that player; it works once and for 72 hours. For an existing profile: `sudo sptauth invite <address>:6969 --profile <name>`.

`sudo sptauth invites` lists the invitations, `revokeinvite <#number>` revokes one (put the number in quotes, e.g. `'#3'`). New installations require an invitation for every new profile. After an update registration stays open until you enter `sudo sptauth requireinvite on`.

Keep the password protection on when the server can be reached from the internet.

`network open` allows the well-known default account of the web console (SIC) only from the server itself. From your PC you reach it through a tunnel: `ssh -L 7969:127.0.0.1:6969 <user>@<server>`, then open `https://127.0.0.1:7969`. This leaves port 6969 free for an SPT server on your own PC.

## Good to know

- **Security notices:** Lockouts after failed attempts, new accounts, reset passwords and sign-ins from new addresses appear as "Security notice" in `sudo sptauth logs`. `sudo sptauth security` lists the latest ones, `sudo sptauth authstatus` shows protection and registration.
- **Protection not effective:** A single server mod that does not fit can make SPT switch off all mods, including the password protection. The service checks this at every start. If the protection is switched on but not active, it stops the server again. `sudo sptauth diagnose` names the reason.
- **Crashes:** The server restarts after 5 seconds, at most three times in 10 minutes.
- **Daily restart:** Players get a message 10 minutes and 1 minute before. On SPT 5.0 it waits up to 30 minutes for running raids.
- **Backups** are in `/var/backups/sptauth` and contain account data. Sign-ins of the web console and certificates are not included.
- **Adding mods:** copy them to `/opt/spt/SPT_Runtime/user/mods`, then `sudo sptauth restart`. Outside `/home` or after copying as root set the owner first, e.g. `sudo chown -R sptauth: /opt/spt/SPT_Runtime`.
- **Updating:** `sudo sptauth update` (1.12.1 or later) shows the new version and downloads it from GitHub after you confirm. Only packages with a valid SPT AUTH signature are accepted. The server saves and stops, gets the new files and starts again. If something fails, the previous state comes back. The update also finishes when your connection breaks; its output is in `/usr/local/lib/sptauth/update.log`. Accounts and settings stay. SPT itself is not updated.
- **Notes about new versions:** Once a day the service asks GitHub and names new versions in the log and in `sudo sptauth status`. It never downloads or installs anything on its own. Switch it off with `"CheckUpdates": false` in `/etc/sptauth/config.json`.
- **Updating by hand** (needed for 1.12.0 and older): first `sudo sptauth stop`, then unpack the new package over the SPT folder and run `install-linux.sh` again. The script starts the server again.
- **Keeping .NET up to date:** If the script downloaded .NET itself, it is in `/usr/local/lib/sptauth/dotnet` and not updated by the system. For a newer version delete that folder and run the script again.
- **More settings:** `/etc/sptauth/config.json` (`RestartWarnMinutes`, `BackupKeep`, `BackupFolder`, `CheckUpdates`).
- **Fika:** The server mod runs on the Linux server. Headless clients are the Windows game and do not run through this package.
