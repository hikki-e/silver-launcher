# silver-launcher

Starts a local [Lunaria](https://github.com/Yoshk4e/Lunaria) server and the 1.0 client together with one command, and
stops the server when you close the client. Your own client files are moved aside while it runs and put back afterwards.

The server only accepts connections from your PC.

## Setup

You need Windows, the installed and fully updated client, [Git](https://git-scm.com/downloads) and the
[.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Run all commands in PowerShell.

### 1. Get both projects

Put them next to each other in one folder:

```powershell
git clone https://github.com/Yoshk4e/Lunaria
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
| `PAK_KEYS` | for `manifest` | `data\global-keys.json` |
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
| `start` | Starts the server and the client. Close the client to stop. |
| `start --log` | The same, and writes the client's log to `logs\client.log`. |
| `check` | Checks the settings and the client version. |
| `restore` | Puts your own files back after a crash or a closed window. `start` does this too. |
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
| `Ports already in use` | Close the program that uses port 10010, 10020, 30000 or 30002. |
| `... did not start` | Look at the files in `logs`. |
| The client downloads content again | Run `start --log` once, then `manifest logs\client.log`. |
| The window was closed or the PC crashed | Close the client and run `restore`. |

## Tests

```powershell
dotnet test tests
```

## License

[GNU Affero General Public License v3.0](LICENSE)
