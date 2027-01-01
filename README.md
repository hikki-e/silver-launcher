# silver-launcher

Starts a local [Lunaria](https://github.com/hikki-e/Lunaria/tree/silver-launcher) server and the 1.0 client together with one command, and
stops the server when you close the client. Your own client files are moved aside while it runs and put back afterwards.

The server only accepts connections from your PC.

> [!NOTE]
> The launcher uses our own fork of Lunaria, not the [original project](https://github.com/Yoshk4e/Lunaria). The
> `silver-launcher` branch of the fork adds what the control page needs, free checkout and extra promo codes.

## Setup

You need Windows, the installed and fully updated client, [Git](https://git-scm.com/downloads) and the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Run all commands in PowerShell.

### 1. Get both projects

Put them next to each other in one folder:

```powershell
git clone -b silver-launcher https://github.com/hikki-e/Lunaria
git clone https://github.com/hikki-e/silver-launcher
```

### 2. Build Lunaria

```powershell
cd Lunaria
foreach ($p in 'QueryGateway', 'SdkServer', 'GameServer') { dotnet build "Source\Lunaria.$p" -c Release }
cd ..
```

### 3. Build the launcher and create `.env`

```powershell
cd silver-launcher
dotnet publish src -c Release -r win-x64 --self-contained true -o dist
Copy-Item .env.example .env
notepad .env
```

Fill in the values with the help of the next section, then save. Stay in this folder for the remaining steps.

### 4. List the installed content

```powershell
dist\silver-launcher.exe manifest
```

The first run reads about 45 GB, so it takes a while. Later runs only read files that changed.

### 5. Check and start

```powershell
dist\silver-launcher.exe check
dist\silver-launcher.exe start
```

`check` changes nothing. If a value is wrong, it says which one.

### 6. Or use the control page

Double-click `dist\silver-launcher.exe`. It opens `http://127.0.0.1:10030/` in your browser. There you can start and stop
the game, give yourself items by name, collect chests and collectables, follow every mission, read the server logs and
back up or restore your save. Only your PC can open the page.

**Go there** moves you to a chest, collectable or mission. After you press it, open the main menu in the game and choose
**Unstuck** within two minutes. The server then puts you at that place instead.

Keep the console window open while you play. `Ctrl+C` in it asks the game to close and then puts your own files back.
If you close the window instead, the game keeps running and your files come back when you close it.

After you update or change Lunaria, stop the game and press **Rebuild server** under **Advanced**. It does the same as step 2
and does not download updates.

Backups are in `data\backups`. Restoring one first makes a backup of the current save. The names are read from the
installed client, for which `REPAK` and `PAK_KEYS` must be set.

## Values in `.env`

Write one `NAME=value` per line. Paths may contain spaces and need no quotes. A relative path starts from the folder
that `.env` is in.

| Name | Required | Example |
|---|---|---|
| `CLIENT_DIR` | yes | `D:\Apps\Client` |
| `PROFILES_DIR` | yes | `D:\Apps\Profiles` |
| `LUNARIA_DIR` | yes | `..\Lunaria` |
| `DOTNET` | yes | `dotnet` |
| `REPAK` | yes | `D:\Tools\repak\repak.exe` |
| `MANIFEST` | yes | `data\manifest.json` |
| `PAK_KEYS` | for `manifest` and `ui` | `data\global-keys.json` |
| `DEVICE_UDID` | no | empty |

### `CLIENT_DIR`

The folder where the official launcher is installed. It contains `Launcher.exe`.

1. Right-click the official launcher's shortcut and choose **Open file location**.
2. If another shortcut is shown, do the same with that one.
3. Click the address bar of the window and copy the path of the folder that contains `Launcher.exe`.

### `PROFILES_DIR`

A new, empty folder of your choice. The launcher creates it. It must be on the **same drive** as `CLIENT_DIR`, because
files are renamed instead of copied. Do not delete it: your own files are in it while the client runs.

### `LUNARIA_DIR`

The Lunaria folder from step 1. Keep `..\Lunaria` if both projects are next to each other.

### `DOTNET`

Keep `dotnet` if `dotnet --version` prints `10.` or higher. Otherwise use the full path to a .NET 10 `dotnet.exe`,
usually `C:\Program Files\dotnet\dotnet.exe`. `where.exe dotnet` lists the installed ones.

### `REPAK`

1. Open the [latest repak release](https://github.com/trumank/repak/releases/latest).
2. Download `repak_cli-x86_64-pc-windows-msvc.zip` and extract it.
3. Use the full path to the extracted `repak.exe`.

### `MANIFEST`

Where the `manifest` command saves the list of installed content. Keep `data\manifest.json`.

### `PAK_KEYS`

A file with the published pak keys:

1. On GitHub, open the keys repository of the user `formagGinoo`.
2. Open `global/keys.json` and click **Download raw file**.
3. Create a `data` folder next to `.env` and save the file there as `global-keys.json`.

### `DEVICE_UDID`

Leave it empty. The launcher then makes an id from your PC's name. To use a fixed one, enter 36 characters from `0-9`
and `a-f`.

## Commands

| Command | What it does |
|---|---|
| none, or `ui` | Opens the control page in the browser. |
| `start` | Starts the server and the client. Close the client to stop. |
| `start --log` | The same, and writes the client's log to `logs\client.log`. |
| `check` | Checks the settings and the client version. |
| `restore` | Puts your own files back after a crash or a closed window. `start` does this too. |
| `restore --wait` | The same, but first waits until the client is closed. |
| `manifest [log]` | Lists the installed content. |

## Problems

| Message | Fix |
|---|---|
| `No .env found` | Do step 3 of the setup. |
| `Expected one *Client-Win64-Shipping.exe` | `CLIENT_DIR` is not the right folder. |
| `No installed content version` | Let the official launcher finish its update, then try again. |
| `The manifest is for version ...` | The client was updated. Download the `PAK_KEYS` file again, then run `manifest`. |
| `... has no key for ...` | Update and rebuild Lunaria, then run `manifest` again. |
| `... is not in this client version` | The client changed too much. `client.json` needs new values. |
| `Lunaria....dll not found` | Do step 2 of the setup, and check `LUNARIA_DIR`. |
| `Ports already in use` | Close the program that uses port 10010, 10020, 30000, 30002 or 30010. |
| `Port 10030 can not be used` | Another program uses this port. Close it. |
| Items have no names | Check `REPAK`, download the `PAK_KEYS` file again and reload the page. |
| `... could not be built` | The message shows the first error, `logs\build.log` shows all of them. |
| `... did not start` | Look at the files in `logs`. |
| `... queryversionres.json is for version ...` | Update Lunaria, then run `manifest` again. |
| The client downloads content again | Run `start --log` once, then `manifest logs\client.log`. |
| The window was closed or the PC crashed | Close the client and run `restore`. |

## Tests

```powershell
dotnet test tests
```

## License

[GNU Affero General Public License v3.0](LICENSE)
