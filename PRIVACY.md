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

## Seeing and deleting what you shared

In Settings, Community, or My PC in Couch Mode:

- **What you shared** lists your sessions on the server, each with **Delete**.
- **Delete everything I shared** deletes all your sessions, revokes the token and turns sharing off.
- Turning sharing off clears the sessions waiting for review. Sessions already sent stay until you delete them, and the app offers to do that.

Community results are built from many players' sessions grouped by hardware and settings. A deleted session is removed from the next recalculation.
