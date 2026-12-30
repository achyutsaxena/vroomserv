# vroomserv

Run Assetto Corsa race servers from a web page. Pick a track, drag in some cars, press **Create event**, then **Start**. The server folder, settings and files are handled for you.

## What it does

- **Create events by drag and drop**, with cars, skins, sessions, weather and the other server settings.
- **Start and stop races from any device**, including a phone. One race runs at a time.
- **Join with one click** through Content Manager.
- **Share mods.** Anyone in the group can share the cars and tracks on their own PC. An event can mix everyone's, and users download the mods they are missing.
- **Accounts** for users, so you can see who started or stopped what.

## How it works

There are two parts:

- **The server** has the web page and runs the races. It can be a Linux or Windows machine.
- **Vroom Helper** is a small Windows app for a PC that has Assetto Corsa installed. It finds the game folder, or you choose it, and shares the cars and tracks in it with the group. It never changes your game files.

At least one person needs Vroom Helper, so there are cars and tracks to choose from. For everyone else it is optional: without it they can still create events, download mods and join races.

## Ways to run it

|                       | Best for                                                             |
| --------------------- | -------------------------------------------------------------------- |
| **1. Docker Compose** | A home server or NAS, with any container manager or the command line |
| **2. Windows**        | Your gaming PC or another Windows PC, without Docker                 |
| **3. Linux program**  | A Linux server without Docker                                        |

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
      - '8100:8100' # web page
      - '9600:9600/tcp' # race
      - '9600:9600/udp' # race
      - '8081:8081' # race details for Content Manager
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
3. In the web page, press **Share your cars** at the top right to get a pairing code. Type the server address and the code into Vroom Helper.
4. Vroom Helper sends your cars, tracks and the race server program from your own copy of the game.
5. Create an event and start it.
6. To let friends in, open **Admin** and make an account for each of them.

## Sharing mods with Vroom Helper

Everyone with an account can share the cars and tracks on their own PC. Together they make one list, and an event can use anything in it.

### Share your cars and tracks

1. On the Windows PC that has Assetto Corsa, sign in to the web page and press **Share your cars** at the top right.
2. Press **Get Vroom Helper**, unzip the download and open `VroomHelper.exe`.
3. Type the server address and the code from the page into Vroom Helper. A code works once, for 10 minutes.

Your cars and tracks then appear in the list for everyone, and **Share your cars** becomes **My Vroom Helper**. Each account can connect one PC; connecting another replaces it.

### What is shared

- **Mods:** every car and track mod in your game folder. Others can use them in events and download them from your PC.
- **Content sold with the game or its DLC:** it can be used in events, but never downloaded. Players need to own it.

### When Vroom Helper needs to be open

|                                | Does someone's Vroom Helper need to be open?      |
| ------------------------------ | ------------------------------------------------- |
| Create, start or join an event | No. The server keeps the small files a race needs |
| Download a mod                 | Yes, on the PC of someone who shares that mod     |

The first time you connect, keep it open until **My Vroom Helper** no longer says that files are still to arrive.

To stop sharing, press **Disconnect** on the **My Vroom Helper** page. Your cars and tracks leave the list, and events that are ready keep working.

### Download the mods you are missing

While a race is running, the **Race** and **Downloads** pages show which mods it needs and who has them. Download the zip, drag it into Content Manager and install it. If the mods are on several PCs, there is one zip per person. **Downloads** also lists every car and track, so you can get single mods at any time.

If two people have different versions of the same mod, the list shows both. Everyone in a race needs the version the event uses, so download it from here if yours is different.

## Your own look

Give the server your group's name, logo and colours. Sign in as the admin, open **Admin** and choose **Branding**.

|                        | What you can use                    |
| ---------------------- | ----------------------------------- |
| **Group name**         | Up to 40 characters                 |
| **Logo**               | PNG, JPEG, WebP or SVG, up to 1 MB  |
| **Sign-in background** | PNG, JPEG or WebP, up to 5 MB       |
| **Tab icon**           | PNG or SVG, up to 1 MB              |
| **Colours**            | 15 colours, each with its own reset |

A preview shows your changes. Everyone else sees them after you press **Save changes** and they refresh the page. An SVG with scripts or links to other files is refused.

### Brandfiles

**Save brandfiles** downloads the whole look as one zip. **Load brandfiles** puts it on another server, and replaces the look that server has.

You can also make or change the zip yourself. It holds `branding.json` and the pictures, named `logo`, `background` and `icon`, for example `logo.png`. Everything is optional, and what you leave out goes back to the default.

```json
{
  "name": "My Racing Group",
  "colours": {
    "accent": "#3f6ff0",
    "highlight": "#ff9f45"
  }
}
```

The colour names are `background`, `topBar`, `panel`, `raised`, `line`, `accent`, `highlight`, `heading`, `mainButtonText`, `text`, `quietText`, `online`, `error`, `stopButton` and `stopButtonText`.

The server keeps these files in the `branding` folder of its data folder. If your colours make the page unreadable, delete `branding.json` there and refresh the page.

If you already use a `logo.png` in the data folder, it keeps working until you save a look in **Branding**. The logo is then copied there for you.

## Updating

Your events and accounts are kept. A running race stops during an update.

**Updating from 1.0.0:** everyone who uses Vroom Helper needs the new one too, because the server refuses the old one.

- **Docker Compose:** run `docker compose pull` and then `docker compose up -d`, or pull the image again and redeploy in your container manager.
- **Windows:** quit Vroom Helper, then replace its folder with the new download.
- **Linux program:** stop it, replace the file and start it again with the same data folder.

## About vroomserv program

vroomserv use `acServer`, which comes with Assetto Corsa and belongs to Kunos Simulazioni. It is not included here. You need your own copy of the game.

This project is not connected to Kunos Simulazioni or Content Manager.

To build the Docker image yourself, run `docker build -t vroomserv .` in this folder.

## Licence

[MIT](LICENSE)
