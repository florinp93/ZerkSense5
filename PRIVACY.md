# Privacy

Zerk Sense 5 runs on your PC. The only data it sends about you is the game performance you choose to share with the community. Sharing is off until you accept it.

## Asking

When the app opens, it asks whether you want to share your game performance. It explains what is sent and why, and gives three choices:

- **Accept and share** turns sharing on.
- **Decline, don't ask again** keeps sharing off and stops asking.
- **Remind me next time** keeps sharing off and asks again the next time the app starts.

Until you accept, nothing is queued, no token is created and nothing is sent. You can change your answer at any time in Settings, Community, or in Couch Mode under My PC.

## Why

Frame rate predictions and recommended graphics settings come from what players with similar PCs measured. They only work if players share their results.

## What is sent

For each shared game session of 5 minutes or more:

| Part | Fields |
| --- | --- |
| Game | Steam app id, GOG id or PCGamingWiki page, the title, the game's version number; for a recompiled or fan PC port only the name of the game it ports |
| Hardware | CPU model, cores, threads, GPU model, GPU PCI device id (for example `10de:2705`), video memory, laptop or desktop, memory size and speed, Windows version and build, graphics driver version |
| Display | the resolution the game ran at, the screen's refresh rate |
| Graphics | the graphics API; unless you turn it off, the graphics settings read from the game's config file (preset, upscaler, frame generation, ray tracing, textures, shadows and similar), each marked verified or inferred |
| Performance | measured play time, frame count, average, median, 1% low and 0.1% low frame rates, average CPU and GPU load, peak video memory |
| Session | a random id made for that session, so a resend is not counted twice |

You can see the exact JSON before it is sent: **See an example of the exact data** in the prompt and in Settings, and **View data** on every session waiting for review, and **What you shared** lists everything that was sent.

## What is never sent

Your name, your Windows, Steam or other accounts, your PC's name, serial numbers, file paths, the games you own, controller settings, sessions shorter than 5 minutes, emulated games, and anything played while sharing is off.

## How it is sent

- After you accept, each session is sent when the game closes. **Send sessions without asking** is on by default; turn it off and sessions wait on your PC until you send or discard them. A session that could not be sent is tried again the next time the app starts.
- The first time you send, the server gives your PC a random token. It is stored in `%LOCALAPPDATA%\ZerkSense5\community.bin`, encrypted for your Windows account. The server keeps only a hash of it. It links your sessions so you can list and delete them, and it is not tied to you.
- Your IP address is not stored. To limit abuse the server keeps a hash of it, with a key that changes every day, and deletes it the next day.
- The server is a Cloudflare Worker with a D1 database. The backend source is in `backend/`.

## Reading predictions

Predictions are read separately from sharing and work whether or not you share. **Show community predictions** is on by default and can be turned off in Settings, Community, or in My PC in Couch Mode.

To read them the app sends your GPU model, CPU model, whether the PC is a laptop and the resolution you set under **How you like to play**. No token, no game names and no list of your games are sent. The server answers with every game that has enough shared sessions for a PC like yours, and the app matches them to your library on your PC. The answer is cached for an hour.

## Store in Couch Mode

The Store (recommendations, similar games and prices, in Couch Mode and in the window) is a preview and off unless the app is started with it turned on. When it is on:

- Recommendations are worked out on your PC from the games you play and own. To get tags, reviews and art the app asks the public Steam store about the Steam app ids of the games you play most and of the games it may suggest, with your country code for availability. No Steam account, token or play time is sent.
- Prices come from GG.deals through our server. The app sends the Steam app ids of the games on screen and a price region; our server passes only those ids and the region to GG.deals.

## GOG account

Signing in to GOG is optional and separate from community sharing. Nothing about it goes to our server.

- Sign-in happens on GOG's own page (auth.gog.com) inside the app. Zerk Sense 5 never sees your password; it receives only the one-time code GOG gives back and exchanges it with GOG for a sign-in token, the same way GOG Galaxy and other open-source GOG clients do.
- With that token the app reads, from GOG only: your GOG user name, the list of games you own (id, title and which systems they run on), and, when you press Install, the game's build list, file lists and download links from GOG's content system (or, when that can't serve the game, the installer list and download links for the game, its DLCs and language packs), and the ids of everything you own (to find which DLCs are yours). The size shown before an install comes from the public build list, without the token.
- Stored on your PC: the token in `%LOCALAPPDATA%\ZerkSense5\gog-account.bin`, encrypted for your Windows user, and the id and title of each owned Windows game in the library database. The token is never written to the logs.
- The window's sign-in page keeps GOG's own cookies in `%LOCALAPPDATA%\ZerkSense5\webview-gog`; Couch Mode uses its browser data in `%LOCALAPPDATA%\ZerkSense5\webview`.
- Game files are downloaded from GOG's servers straight into the game's folder in GOG Games on the drive you pick; redistributables, setup files, download progress and fallback installers go to a `.downloads` folder next to it. Unfinished downloads stay there, listed in `%LOCALAPPDATA%\ZerkSense5\gog-installs.json` (game id, name, drive folder, install method and file names), so they can continue later; both are removed once the game is installed or the download is cancelled.
- Games installed this way are listed in `%LOCALAPPDATA%\ZerkSense5\gog-content.json` (game id, name, folder, exe, build and version), so the library finds them and Uninstall knows which folder to delete.
- **Sign out** deletes the token and the saved list of GOG games. Installed games stay installed.

## Seeing and deleting what you shared

In Settings, Community, or My PC in Couch Mode:

- **What you shared** lists your sessions on the server, each with **Delete**.
- **Delete everything I shared** deletes all your sessions, revokes the token and turns sharing off.
- Turning sharing off clears the sessions waiting for review. Sessions already sent stay until you delete them, and the app offers to do that.

Community results are built from many players' sessions grouped by hardware and settings. A deleted session is removed from the next recalculation.
