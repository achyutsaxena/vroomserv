# API contract

The server, screens and Vroom Helper are built against this. Change it here first. JSON is camelCase, enums are camelCase strings, times are ISO 8601 UTC. User and event ids are integers, and optional fields are sent as null. Errors are `{ "message": "plain sentence for the user", "code"?: "..." }`.

All `/api` routes need a signed-in user except reading the branding, login, pairing and helper routes. Helper routes need the `X-Helper-Token` header, which also says whose helper it is, and `X-Helper-Protocol: 2`. While `mustChangePassword` is true, only `me`, `logout`, `change-password` and reading the branding work (403, code `mustChangePassword`). Changing requests from another origin are refused.

## Branding
A group's own name, pictures and colours, together called the look. What is not set keeps the look of the build. Reading is public, because the sign-in page needs it. Everything else is for the admin.

| Route | Body | Reply |
|---|---|---|
| GET `/api/branding` | | `Branding` = `{name?,logo?,background?,icon?,colours:{name:"#rrggbb"}}`. The pictures are addresses such as `/branding/logo?v=<version>`, where the version changes with the file. Only colours that were set are listed |
| GET `/branding/logo`, `/branding/background`, `/branding/icon` | | The picture; 404 when there is none. Sent with `no-cache` and an ETag, `nosniff`, and `Content-Security-Policy: default-src 'none'; style-src 'unsafe-inline'; img-src data:; sandbox` |
| PUT `/api/branding` (admin) | form data: `branding` = JSON `{name?,colours,reset:["logo"\|"background"\|"icon"]}`, and the new pictures as files `logo`, `background`, `icon` | `Branding`. The name and colours replace the earlier ones. A picture that is neither sent nor in `reset` stays |
| GET `/api/branding/brandfiles` (admin) | | the brandfiles, as `<group-name>-brandfiles.zip`, or `vroomserv-brandfiles.zip` without a name |
| POST `/api/branding/brandfiles?check=true` (admin) | the zip | `{name?,logo?}`, with the logo as a `data:` address. Checks everything and changes nothing |
| POST `/api/branding/brandfiles` (admin) | the zip | `Branding`. Replaces the whole look; what the zip does not have goes back to the default |

A bad request changes nothing: 400 with a sentence that says what is wrong, and as `code` the part it is about: `name`, `colours`, `logo`, `background`, `icon` or `brandfiles`. Saving and loading are written to the activity list.

**Files.** The look is `<data>/branding/`: `branding.json` and at most one each of `logo`, `background` and `icon`, with `.png`, `.jpg`, `.jpeg`, `.webp` or `.svg`. The brandfiles are a zip of the same files. In a zip the files may be inside a folder, other files are ignored, and the same name twice is refused.

```
{ "name": "Grassland Racing", "colours": { "accent": "#2f9460", "highlight": "#c8b380" } }
```

- **Name:** 1 to 40 characters.
- **Colours:** `background`, `topBar`, `panel`, `raised`, `line`, `accent`, `highlight`, `heading`, `mainButtonText`, `text`, `quietText`, `online`, `error`, `stopButton`, `stopButtonText`. Six-digit hex only.
- **Pictures:** logo PNG, JPEG, WebP or SVG up to 1 MB; background PNG, JPEG or WebP up to 5 MB; icon PNG or SVG up to 1 MB. The type is taken from the content, not the name.
- **SVG:** refused, never cleaned, when it is not UTF-8 or not well formed, declares entities, or has scripts, event handlers, embedded web pages, style sheets from elsewhere, or links to anything but its own parts and embedded PNG, JPEG, WebP or GIF pictures.
- **Changed by hand:** the files are read when asked for, so a refresh shows the change. A part that breaks a rule is left out and the rest is used.
- **Older servers:** `logo.png` directly in the data folder is the logo while there is no `<data>/branding/`. The first save copies it there, unless the logo is reset.

## Accounts
| Route | Body | Reply |
|---|---|---|
| POST `/api/auth/login` | `{username,password}` | `Me`; 401; 429 after repeated failures |
| POST `/api/auth/logout` | | 204 |
| GET `/api/auth/me` | | `Me` = `{id,username,role:"admin"\|"driver",mustChangePassword}`; 401 |
| POST `/api/auth/change-password` | `{currentPassword,newPassword}` | `Me`. Minimum 8 characters |
| GET `/api/users` (admin) | | `[{id,username,role,online,lastSeen?,temporaryPasswordPending,sharing?:{connected,carCount,trackCount}}]`. `sharing` is null when that user has no paired PC |
| POST `/api/users` (admin) | `{username}` | `{user,temporaryPassword}` shown once |
| POST `/api/users/{id}/reset-password` (admin) | | `{temporaryPassword}`; signs the user out everywhere |
| DELETE `/api/users/{id}` (admin) | | 204. The admin cannot be removed. Their events stay; their pairing and library go |

## Libraries and versions
A **library** is one user's cars and tracks. The **catalogue** is all libraries together.

The **version** of a car or track is a hash of its race files, from `ContentVersion.Of` in `shared/`. Two copies with the same id and version are one catalogue entry with several owners. The same id with another version is a separate entry. A player whose version differs from the event's is refused by the race server.

- Race files of a car: `data.acd`. Of a track: `models.ini` and every `models_<layout>.ini` whose layout is a safe folder name, and `surfaces.ini` and `drs_zones.ini` in `data/` and in each `<layout>/data/`. Paths are relative to the car or track folder.
- An entry takes its name, brand, size and pictures from the owner with the lowest user id. Its skins are those of all owners, each id once.
- An id counts as original content when any library says so.
- An empty version means the race files are not known yet: a library saved before versions existed, or a file that could not be read during the scan. A car without `data.acd` has the version of an empty list.

## Catalogue
| Route | Reply |
|---|---|
| GET `/api/catalogue` | `{updatedAt?,cars:[Car],tracks:[Track]}` |
| GET `/api/catalogue/cars/{id}/skins?version=` | `[{id,name,thumbUrl?}]` |
| GET `/api/thumbs/{hash}` | JPEG or PNG, cached for ever |

`Car` = `{id,version,owners:[userId],name,brand?,original,problem?,sizeBytes,thumbUrl?,skinCount}`.
`Track` = `{id,version,owners:[userId],name,original,sizeBytes,layouts:[{id,name,pitboxes?,length?,previewUrl?,outlineUrl?}]}`.

The browser works out the labels itself: "You have this" when `owners` holds the signed-in user, "You have a different version" when they own another entry with the same id, and "Sam's version" when an id has several entries. Names and who is online come from `/api/helper/people`.

## Events
| Route | Body | Reply |
|---|---|---|
| GET `/api/events` | | `[EventSummary]`, newest first |
| GET `/api/events/{id}` | | `EventDetail` |
| GET `/api/events/new` | | an `EventInput` filled with the usual values |
| POST `/api/events?prepare=true` | `EventInput` | `EventDetail`. With `prepare=true` it gets ready in the background straight away; without it the event is a draft |
| PUT `/api/events/{id}?prepare=true` | `EventInput` | `EventDetail`; 409 while running or preparing. `prepare` as above |
| DELETE `/api/events/{id}` | | 204; 409 while running or preparing |
| POST `/api/events/{id}/duplicate` | | `EventDetail`, owned by the caller |
| POST `/api/events/{id}/get-ready` | | 202; progress arrives as `eventsChanged`. Used to try again by hand |
| POST `/api/events/{id}/use-new-versions` | | `EventDetail`. Moves every item in `outdated` that has `hasNew` to its new version and gets the event ready. Owner or admin; 409 while running or preparing |
| GET `/api/events/{id}/downloads` | | `DownloadPlan`, for the signed-in user |

Starting can also return 409 codes `notReady` and `noRaceServer`. A download the helper cannot begin returns 502 with its reason.

| More event routes | Body | Reply |
|---|---|---|
| POST `/api/events/{id}/start` | `{confirm:boolean}` | `RaceStatus`; 409 code `driversConnected` with `drivers` (a list of `{name,car}`) when another race has drivers and `confirm` is false |
| GET `/api/settings/schema` | | `[SettingGroup]` |

`EventSummary` = `{id,name,state:"draft"|"preparing"|"ready",running,problem?,note?,trackId,layoutId,trackName,layoutName?,previewUrl?,carCount,slots,imported,ownerName?,canEdit,downloadBytes}`. `problem` is why the last get-ready failed. Also included:
- `waitingForFiles:boolean`: the race files are still being uploaded for the first time.
- `outdated:[{kind:"car"|"track",id,name,changedBy?,hasNew}]`: mods in the event's version that nobody has any more. `changedBy` is the id of the user whose library had that version and now has another. The new version is theirs, otherwise the default entry. `hasNew` is false when nobody shares that id.
- `different:[{kind,id,name,version}]`: mods the signed-in user has in another version than the event; `version` is the event's. Items in `outdated` and original content are left out.

**Getting ready never needs a second click, or anyone's PC.** The server copies the race files it already has. Only when a file of a first upload has not arrived yet does the event stay a draft with `waitingForFiles` true; it is prepared by itself when the last one arrives. The wait is stored, so it survives a restart. Saving without `prepare`, or deleting, ends it.

`EventInput`:
```
{ name, trackId, trackVersion?, layoutId,
  cars: [{ carId, version?, count, skins: string[] }],        // skins[i] is for the i-th car; missing means automatic
  sessions: {
    booking:  { enabled, minutes },
    practice: { enabled, minutes, open },
    qualify:  { enabled, minutes, open },
    race:     { enabled, mode:"laps"|"time", laps, minutes, waitSeconds, open } },
  timeOfDay: "14:00",
  weathers: [{ graphics, cspType: number|null, ambient, road, ambientVariation, roadVariation,
               windMin, windMax, windDirection, windDirectionVariation }],
  csp: { required, minVersion },
  settings: { "SERVER.ABS_ALLOWED": "1", ... } }    // keys from the schema only
```
A missing version is filled in from the default entry when the event is saved: the event owner's own, then the admin's, then the owner with the lowest user id. Events made before versions existed, and imported ones, keep null until they are made ready again, which records the versions that were used; null matches every version, so nothing is reported as outdated or different. An event holds one version of each id.

`EventDetail` = `EventSummary` fields plus `input: EventInput` and `carNames: {id:name}`. Secret settings are left out unless `canEdit`.

`SettingGroup` = `{title,fields:[{key,label,help?,type:"number"|"toggle"|"select"|"text"|"secret",min?,max?,step?,unit?,options?:[{value,label}],default}]}`.

Slots are the sum of `count` (1 to the layout's pit boxes when known, never above 64).

## Race
| Route | Body | Reply |
|---|---|---|
| GET `/api/race` | | `RaceStatus` |
| POST `/api/race/stop` | `{confirm:boolean}` | `RaceStatus`; 409 code `driversConnected` with `drivers` |

`RaceStatus` = `{state:"stopped"|"starting"|"running"|"crashed",event?:EventSummary,cars?:[{id,name,thumbUrl?,sizeBytes?,original}],track?:{id,name,previewUrl?,sizeBytes?,original},drivers:[{name,car}],driverCount,slots,session?:"booking"|"practice"|"qualify"|"race",secondsLeft?,raceLength?:"15 laps",joinUrl?,joinAddress?,hasPassword,message?,updatedAt}`.

`joinUrl` = `acmanager://race/online/join?ip=<host>&httpPort=<port>`. The host is `JoinHost` from the configuration, otherwise the host the browser used.

## Downloads
| Route | Reply |
|---|---|
| GET `/api/downloads/cars/{id}?version=`, `/api/downloads/tracks/{id}?version=` | a zip with that mod, from any online owner of that version. Without `version`, the default entry |
| GET `/api/downloads/events/{id}?from={userId}` | a zip with the items of that user's part of the plan. 409 code `planChanged` when `from` is missing or the plan no longer has that part |

403 code `original`, 404 when nobody shares that version, 503 code `helperOff` when every owner is offline. Nothing is written to the server's disk. A download never needs a helper on the downloader's side.

`DownloadPlan` = `{parts:[{userId,username,online,items:[Item],sizeBytes}],have:[Item],missing:[Item],original:[Item]}`, `Item` = `{kind,id,version,name,sizeBytes}`.
- `have`: in the signed-in user's own library in the right version. Empty for someone without a library.
- `parts`: the rest. One part when a single online user has everything. Otherwise repeatedly the online user with the most remaining items, then the same with offline users.
- `missing`: shared by nobody in that version. `original`: must be owned.

## Admin
| Route | Reply |
|---|---|
| GET `/api/activity?limit=50` | `[{at,text}]` newest first |
| POST `/api/helper/disconnect/{userId}` | 204; disconnects that user's PC, as below |

## My Vroom Helper
For every signed-in user, about their own PC. One PC per user.

| Route | Reply |
|---|---|
| GET `/api/helper/status` | `{paired,connected,updateNeeded,carCount,trackCount,filesLeft,catalogueUpdatedAt?}`. `filesLeft` counts versions whose race files have not arrived. `updateNeeded` is true after an old Vroom Helper tried to connect |
| GET `/api/helper/people` | `[{userId,username,connected,carCount,trackCount}]`, everyone with a library |
| POST `/api/helper/pairing-code` | `{code,expiresAt}`; 8 characters, one use, 10 minutes; replaces the user's earlier code |
| POST `/api/helper/disconnect` | 204; revokes the token, drops the connection and removes the library. Ready events keep their files |
| GET `/api/race-server` | `{ready}`, whether the server has the race server program |

## Live updates
SignalR hub `/hubs/app` (signed in). Server to browser: `raceChanged(RaceStatus)`, `eventsChanged()`, `helperChanged()` (anyone's helper: ask again for status and people; at most about once a second while files arrive), `catalogueChanged()`.

## Vroom Helper
Names and message types: `shared/Vroomserv.Shared/HelperProtocol.cs`.

1. **Pair:** POST `/api/helper/pair` `{code}` returns `{token}`. The server stores only a hash. Limited attempts. Spaces in the code are ignored. The code belongs to the user who made it on their Vroom Helper page, and pairing replaces that user's earlier PC. `Vroomserv:PairingCode`, read once when the server starts, belongs to the admin and has the same rules (10 minutes, one use); one under 8 characters is ignored. Vroom Helper uses it for the server it starts itself.
2. **Connect:** SignalR hub `/hubs/helper` with both headers. One connection per user; a new one replaces the old one. 401 for a bad token. 426 on every helper route, pairing included, when `X-Helper-Protocol` is missing or lower than 2: "This Vroom Helper is too old. Download the new one."
3. **Library:** after connecting and after a rescan, PUT `/api/helper/catalogue` with `CatalogueUpload` (gzip allowed). It replaces the user's library. The reply is `{missingThumbs,raceServerNeeded?,missingFiles}`, handled in this order: race server program, race files, pictures.
4. **Race files:** `missingFiles` lists versions the server does not have. Send each with PUT `/api/helper/race-files/{version}`, a zip holding only that item's race files at their relative paths. `gameVersion` is the version of the game's own `system/data/surfaces.ini`, sent the same way as one entry named `surfaces.ini`. The server works out the version from what it receives: 204; 400 when it does not match or holds another path; 404 when it is not in this user's library; 413 above 50 MB, or when the library's race files pass 500 MB together.
5. **Pictures:** send each hash in `missingThumbs` with PUT `/api/helper/thumbs/{hash}` (JPEG or PNG, 1 MB limit). A hash is 40 lowercase hex characters.
6. **Mods:** the server calls `SendMods(ModsRequest)` on one owner's helper. It replies with POST `/api/helper/transfers/{transferId}` and a zip, uncompressed entries, holding the whole folders under `content/cars/<id>/` and `content/tracks/<id>/`. It is streamed, never built on disk first. The helper refuses an item whose version is no longer the requested one. A transfer accepts only the helper it was sent to; for any other it does not exist (404).
   **Failure:** POST `/api/helper/transfers/{transferId}/error` with `TransferError`. **Cancel:** the server calls `CancelTransfer(transferId)`.
7. **Race server program:** PUT `/api/helper/race-server` with the file as the body. 204; 400 when it is not the official file for the server's system (checked by SHA-256, because the server runs it); 413 above 32 MB; 409 when one is already in place.

## Race files on the server
`/data/race-files/<version>/` holds the race files of every library, once per version, at their relative paths. A version no library uses is deleted. `/data/libraries/<userId>.json` is each library. Getting an event ready copies the files it needs into its own folder, with `system/data/surfaces.ini` from the library of the track's owner, so it does not depend on them afterwards.

An event folder is `/data/events/<id>/` with `cfg/`, `content/` and `system/`. `acServer` is shared and runs with the event folder as its working directory. The server uses the file at `AcServerPath` when it exists, otherwise the one Vroom Helper sent, kept in `/data/race-server/`.

When CSP is required, as in every existing event:
- `TRACK=csp/<minVersion>/../D/../<track>`
- `surfaces.ini` moves to `content/tracks/csp/<track>/[<layout>/]data/surfaces.ini`, with its first `[SURFACE_0]` changed to `[CSPFACE_0]`. All other files stay where they are, byte for byte.

Without CSP, `TRACK=<track>` and nothing moves.

`SUN_ANGLE` = (hour - 13) x 16, limited to -80..80 (08:00 to 18:00). With a CSP weather type, `GRAPHICS` becomes `<graphics>_type=<n>_time=<seconds since midnight>_mult=<TIME_OF_DAY_MULT>`, which allows any time.
