# vroomserv

Run Assetto Corsa race servers from a web page. Pick a track, drag in some cars, press **Create event**, then **Start**. The server folder, settings and files are handled for you.

## What it does

- **Create events by drag and drop**, with cars, skins, sessions, weather and the other server settings.
- **Start and stop races from any device**, including a phone. One race runs at a time.
- **Join with one click** through Content Manager.
- **Share mods.** Friends download the cars and tracks they are missing, straight from your PC. Content sold with the game or its DLC is never shared.
- **Accounts** for your group, so you can see who started or stopped what.

## How it works

There are two parts:

- **The server** has the web page and runs the races. It can be a Linux or Windows machine.
- **Vroom Helper** is a small Windows app for the PC that has Assetto Corsa installed. It finds your game folder, or you choose it, and shows your cars and tracks to the server. It never changes your game files.

Vroom Helper only needs to be open when someone creates an event or downloads mods. Events that are ready can be started and joined without it.

## Ways to run it

| | Best for |
|---|---|
| **1. Docker Compose** | A home server or NAS, with any container manager or the command line |
| **2. Windows** | Your gaming PC or another Windows PC, without Docker |
| **3. Linux program** | A Linux server without Docker |

Downloads are on the [releases page](https://github.com/achyutsaxena/vroomserv/releases). With 1 and 3 you also need Vroom Helper on the PC that has Assetto Corsa: it is in the Windows download.

### 1. Docker Compose

```yaml
services:
  vroomserv:
    image: ghcr.io/achyutsaxena/vroomserv:latest
    container_name: vroomserv
    restart: unless-stopped
    init: true
    environment:
      Vroomserv__AdminName: admin
      Vroomserv__SetupPassword: change-me
    ports:
      - "8100:8100"      # web page
      - "9600:9600/tcp"  # race
      - "9600:9600/udp"  # race
      - "8081:8081"      # race details for Content Manager
    volumes:
      - data:/data
volumes:
  data:
```

Change the admin name and the first password, then paste it into your container manager, or save it as `compose.yaml` and run `docker compose up -d`.

### 2. Windows

1. Download `vroomserv-windows-x64.zip` from the releases page and unzip all of it into a folder. There is nothing else to install.
2. Open `VroomHelper.exe`. Keep the `server` folder next to it. The program is not signed, so Windows may say it protected your PC: choose **More info**, then **Run anyway**.
3. Under **Run the server on this PC**, enter a username and a first password of 8 or more characters, then press **Start the server**.
4. Windows Firewall may ask to allow access, for the server now and for the race server at your first race. Allow both, so friends can join.

The window then shows the addresses of the web page. On the PC with Assetto Corsa, Vroom Helper connects to your cars and tracks by itself. If the game is on a different PC, open Vroom Helper there too and pair it with a code.

The server runs only while Vroom Helper does. Closing the window leaves it running in the tray, next to the clock. **Quit** from the tray icon stops the server, and any race with it. The next time you open Vroom Helper the server starts again by itself; a race only starts when you press **Start**.

### 3. Linux program

Download the server for Linux from the releases page. It is one file, for a 64-bit PC processor. Set the admin name, a first password and a folder for its data, and run it:

```sh
chmod +x vroomserv-linux-x64
Vroomserv__AdminName=admin Vroomserv__SetupPassword=change-me Vroomserv__DataPath="$HOME/vroomserv" ./vroomserv-linux-x64
```

Without `Vroomserv__DataPath` it uses `/data`.

## First-time setup

If you use **Run the server on this PC** on the PC that has Assetto Corsa, Vroom Helper does steps 2 to 4 for you.

1. Open `http://<your server>:8100` and sign in with the admin name and first password. You are asked to choose a new one.
2. On the PC with Assetto Corsa, download and unzip `vroomserv-windows-x64.zip` and open **Vroom Helper**. It finds the game folder, or you choose it.
3. In the web page, open **Admin** and get a pairing code. Type the server address and the code into Vroom Helper.
4. Vroom Helper sends your cars, tracks and the race server program from your own copy of the game.
5. Create an event and start it.

## Your own logo

Name your logo `logo.png` (a PNG, up to 1 MB) and put it in the server's data folder. Then refresh the web page, and it replaces the name. To go back, delete the file.

| | Where to put `logo.png` |
|---|---|
| **Docker Compose** | Run `docker cp logo.png vroomserv:/data/`. If you changed the compose file to keep the data in a folder of your own, put it in that folder. |
| **Windows** | `%LOCALAPPDATA%\VroomHelper\server`, on the PC that runs the server. Paste that into the File Explorer address bar to open it. |
| **Linux program** | The folder you set as `Vroomserv__DataPath`, for example `~/vroomserv` |

## Letting friends join

Friends need to reach ports 8100, 9600 (TCP and UDP) and 8081 on the server. A private network such as Tailscale is the safer choice. The web page uses plain HTTP, so do not open port 8100 to the internet without putting HTTPS in front of it.

## Updating

Your events and accounts are kept. A running race stops during an update.

- **Docker Compose:** run `docker compose pull` and then `docker compose up -d`, or pull the image again and redeploy in your container manager.
- **Windows:** quit Vroom Helper, then replace its folder with the new download.
- **Linux program:** stop it, replace the file and start it again with the same data folder.

## About the race server program

Races use `acServer`, which comes with Assetto Corsa and belongs to Kunos Simulazioni. It is not included here. You need your own copy of the game.

This project is not connected to Kunos Simulazioni or Content Manager.

## Development

These branches are locked: changes reach `develop` and `release` only through a pull request whose checks have passed.

- `develop` collects finished work. Make a branch from it, for example `feature/new-page`, and send a pull request back to `develop`.
- `release` is what releases are built from. `develop` is merged into it for a new version, and a version tag such as `v1.0.0` on it publishes the Docker image and the downloads.
- `main` is the latest release. `release` is merged into it after every release.

A bug in a released version is fixed on a branch taken from `release`, for example `fix/join-link`. It goes back into `release` with a pull request for a new release such as `v1.0.1`, and into `develop` so the next version has the fix too.

To build the Docker image yourself, run `docker build -t vroomserv .` in this folder.

## Licence

[MIT](LICENSE)
