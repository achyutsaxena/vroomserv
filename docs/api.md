# API contract

The server, screens and Vroom Helper are built against this. Change it here first. JSON is camelCase, enums are camelCase strings, times are ISO 8601 UTC. User and event ids are integers, and optional fields are sent as null. Errors are `{ "message": "plain sentence for the user", "code"?: "..." }`.

All `/api` routes need a signed-in user except branding, login, pairing and helper routes. Helper routes need the `X-Helper-Token` header. While `mustChangePassword` is true, only `me`, `logout`, `change-password` and branding work (403, code `mustChangePassword`). Changing requests from another origin are refused.

## Branding
Both routes are public, because the sign-in page needs them.

| Route | Reply |
|---|---|
| GET `/api/branding` | `{logo:boolean}`, whether there is a logo to show |
| GET `/branding/logo` | `logo.png` from the data folder, sent with `no-cache` and `nosniff`. 404 when there is none, it is not a PNG (checked by its signature) or it is over 1 MB |

## Accounts
| Route | Body | Reply |
|---|---|---|
| POST `/api/auth/login` | `{username,password}` | `Me`; 401; 429 after repeated failures |
| POST `/api/auth/logout` | | 204 |
| GET `/api/auth/me` | | `Me` = `{id,username,role:"admin"\|"driver",mustChangePassword}`; 401 |
| POST `/api/auth/change-password` | `{currentPassword,newPassword}` | `Me`. Minimum 8 characters |
| GET `/api/users` (admin) | | `[{id,username,role,online,lastSeen?,temporaryPasswordPending}]` |
| POST `/api/users` (admin) | `{username}` | `{user,temporaryPassword}` shown once |
| POST `/api/users/{id}/reset-password` (admin) | | `{temporaryPassword}`; signs the user out everywhere |
| DELETE `/api/users/{id}` (admin) | | 204. The admin cannot be removed. Their events stay |

## Catalogue
| Route | Reply |
|---|---|
| GET `/api/catalogue` | `{updatedAt?,cars:[Car],tracks:[Track]}` |
| GET `/api/catalogue/cars/{id}/skins` | `[{id,name,thumbUrl?}]` |
| GET `/api/thumbs/{hash}` | JPEG or PNG, cached for ever |

`Car` = `{id,name,brand?,original,problem?,sizeBytes,thumbUrl?,skinCount}`.
`Track` = `{id,name,original,sizeBytes,layouts:[{id,name,pitboxes?,length?,previewUrl?,outlineUrl?}]}`.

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

Starting can also return 409 codes `notReady` and `noRaceServer`. A download the helper cannot begin returns 502 with its reason.

| More event routes | Body | Reply |
|---|---|---|
| POST `/api/events/{id}/start` | `{confirm:boolean}` | `RaceStatus`; 409 code `driversConnected` with `drivers` (a list of `{name,car}`) when another race has drivers and `confirm` is false |
| GET `/api/settings/schema` | | `[SettingGroup]` |

`EventSummary` = `{id,name,state:"draft"|"preparing"|"ready",running,problem?,note?,trackId,layoutId,trackName,layoutName?,previewUrl?,carCount,slots,imported,ownerName?,canEdit,downloadBytes}`. `problem` is why the last get-ready failed. `waitingForHelper:boolean` is also included.

**Getting ready never needs a second click.** If the helper is off, a prepare request succeeds and the event stays a draft with `waitingForHelper` true. When the helper connects, every waiting event is prepared, one at a time. The wait is stored, so it survives a restart. Saving without `prepare`, or deleting, ends it.

`EventInput`:
```
{ name, trackId, layoutId,
  cars: [{ carId, count, skins: string[] }],        // skins[i] is for the i-th car; missing means automatic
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
GET `/api/downloads/cars/{id}`, `/api/downloads/tracks/{id}`, `/api/downloads/events/{id}` stream a zip. 403 code `original`, 503 code `helperOff`. An event download leaves out original content. Nothing is written to the server's disk.

## Admin
| Route | Reply |
|---|---|
| GET `/api/activity?limit=50` | `[{at,text}]` newest first |
| GET `/api/helper/status` (any user) | `{connected,paired,carCount,trackCount,catalogueUpdatedAt?,raceServerReady}` |
| POST `/api/helper/pairing-code` | `{code,expiresAt}`; 8 characters, one use, 10 minutes; replaces any earlier code |
| POST `/api/helper/disconnect` | 204; revokes the token and drops the connection |

## Live updates
SignalR hub `/hubs/app` (signed in). Server to browser: `raceChanged(RaceStatus)`, `eventsChanged()`, `helperChanged(HelperStatus)`, `catalogueChanged()`.

## Vroom Helper
Names and message types: `shared/Vroomserv.Shared/HelperProtocol.cs`.

1. **Pair:** POST `/api/helper/pair` `{code}` returns `{token}`. The server stores only a hash. Limited attempts. The code comes from the Admin page, or from `Vroomserv:PairingCode`, read once when the server starts, with the same rules (10 minutes, one use); one under 8 characters is ignored. Vroom Helper uses it for the server it starts itself.
2. **Connect:** SignalR hub `/hubs/helper` with the token header. One helper at a time; a new connection replaces the old one. The server refuses a bad token with 401.
3. **Catalogue:** after connecting and after a rescan, PUT `/api/helper/catalogue` with `CatalogueUpload` (gzip allowed). The reply is `{missingThumbs,raceServerNeeded?}`. It lists missing thumbnails; send each with PUT `/api/helper/thumbs/{hash}` (JPEG or PNG, 1 MB limit). A hash is 40 lowercase hex characters. `raceServerNeeded` is `"acServer"` or `"acServer.exe"` while the server has no race server program, otherwise null. The helper then sends that file from the game's `server` folder, before the pictures.
4. **Race files:** the server calls `BuildRaceFiles(RaceFilesRequest)`. The helper replies with POST `/api/helper/transfers/{transferId}` and a zip holding files at their original AC paths:
   - `content/cars/<car>/data.acd` for each car
   - `content/tracks/<track>/models.ini`, or `models_<layout>.ini` for a named layout
   - `content/tracks/<track>/[<layout>/]data/surfaces.ini`, and `drs_zones.ini` when it exists
   - `system/data/surfaces.ini`
5. **Mods:** the server calls `SendMods(ModsRequest)`. The helper POSTs to the same route with a zip, uncompressed entries, holding the whole folders under `content/cars/<id>/` and `content/tracks/<id>/`. It is streamed, never built on disk first.
6. **Failure:** POST `/api/helper/transfers/{transferId}/error` with `TransferError`. **Cancel:** the server calls `CancelTransfer(transferId)`.
7. **Race server program:** PUT `/api/helper/race-server` with the file as the body. 204; 400 when it is not the official file for the server's system (checked by SHA-256, because the server runs it); 413 above 32 MB; 409 when one is already in place.

## Race files on the server
An event folder is `/data/events/<id>/` with `cfg/`, `content/` and `system/`. `acServer` is shared and runs with the event folder as its working directory. The server uses the file at `AcServerPath` when it exists, otherwise the one Vroom Helper sent, kept in `/data/race-server/`.

When CSP is required, as in every existing event:
- `TRACK=csp/<minVersion>/../D/../<track>`
- `surfaces.ini` moves to `content/tracks/csp/<track>/[<layout>/]data/surfaces.ini`, with its first `[SURFACE_0]` changed to `[CSPFACE_0]`. All other files stay where they are, byte for byte.

Without CSP, `TRACK=<track>` and nothing moves.

`SUN_ANGLE` = (hour - 13) x 16, limited to -80..80 (08:00 to 18:00). With a CSP weather type, `GRAPHICS` becomes `<graphics>_type=<n>_time=<seconds since midnight>_mult=<TIME_OF_DAY_MULT>`, which allows any time.
