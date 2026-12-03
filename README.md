# Fluxer Song Requests for BeatSaberPlus

Let your friends request Beat Saber maps from your **[Fluxer](https://fluxer.app)** server, with no Twitch needed.

They type `!bsr 25f` in a Fluxer channel. The map lands in your BeatSaberPlus request queue in-game, and you click it to play.
The bot answers in the channel ("Song added to the queue!").

```
 Fluxer #song-requests                Beat Saber
 ┌──────────────────────┐            ┌───────────────────────────┐
 │ Alex: !bsr 25f       │  ───────►  │ BeatSaberPlus ChatRequest │
 │ Bot:  Song added! ✔  │  ◄───────  │ queue: 25f - Song name    │
 └──────────────────────┘            └───────────────────────────┘
```

This is an **extension for [BeatSaberPlus](https://github.com/hardcpp/BeatSaberPlus) (BS+)**, not a separate request mod.
BS+ has a public hook for adding chat platforms; this mod adds Fluxer through it. BS+ itself is not changed, so BS+
features such as the request queue, `!queue`, `!link` and moderation commands work for Fluxer exactly as they do for Twitch.

| | |
| --- | --- |
| Beat Saber | **1.40.8** (any 1.40.x should work) |
| BeatSaberPlus | **6.3.x or 6.4.x** for 1.40 |
| Fluxer | The official instance or a self-hosted one |
| Twitch | Not needed. It keeps working alongside if you also use it |

---

## Setup

### 1. Install BeatSaberPlus (only the parts you need)

BS+ is not in BSManager's mod list. Get it from its
[GitHub releases](https://github.com/hardcpp/BeatSaberPlus/releases) (**V6.4.2**: "Compatibility for 1.40.7 & 1.40.8")
or from the [BS+ Discord](https://discord.gg/63ebPMC). Don't take the newest release: that one is for a later Beat Saber version.

In BSManager, open your 1.40.8 install, go to **Mods → Import mods** (bottom right) and pick the zip.
Also make sure **BeatSaberMarkupLanguage** and **SongCore** are checked in BSManager's mod list.

The zip installs every BS+ module into `Beat Saber\Plugins`. You only need these:

| File in `Plugins` | |
| --- | --- |
| `ChatPlexSDK_BS.dll` | **Required.** The BS+ core every module runs on |
| `BeatSaberPlus_ChatRequest.dll` | **Required.** The song request queue |
| `BeatSaberPlus_Chat.dll` | Optional. In-game chat panel; shows the connection status and setup tips. Handy while setting up |
| `BeatSaberPlus_ChatEmoteRain.dll`, `_ChatIntegrations`, `_GameTweaker`, `_MenuMusic`, `_Multiplayer`, `_NoteTweaker`, `_SongChartVisualizer`, `_SongOverlay` | Not needed: delete them, or disable them in **BeatSaber+ → Settings** |

Start the game once and enable the **Chat Request** module in **BeatSaber+ → Settings**. BS+ modules start disabled.

Then open the Chat Request queue in-game and press **Disable safe mode** (left side). BS+ starts in safe mode, which hides
song names in its replies (`(bsr ff) ff / ff added to queue`) and turns off searching. With your friends in your own
server you don't need it: replies then read `(bsr ff) Song name / Mapper 83% requested by @friend added to queue`,
where 83% is the map's BeatSaver rating.

### 2. Create the Fluxer bot

1. In Fluxer: **User Settings → Applications → New application**. Call it **Song Requests**, because the bot's username comes
   from this name.
2. Copy the **bot token** (`1234567890123456789.abc…`). It's shown once. Never share it: anyone who has it can control the bot.
3. Optional, in the application's **Bot profile**:
   - Give it an avatar.
   - Add a bio like *"Type !bsr &lt;code&gt; in #song-requests to request a song"*.
   - Change the username here at any time (letters, numbers and underscores only).

### 3. Build and install this mod

1. Install the .NET SDK (once), then open a **new** command prompt:
   ```bat
   winget install Microsoft.DotNet.SDK.8
   ```
2. Download this repository (**Code → Download ZIP**, or `git clone`) and run **`build.bat`** in its folder.

`build.bat` looks for Beat Saber in BSManager, Steam and Oculus. It checks that BSIPA, BeatSaberPlus and the .NET SDK are
there, builds the mod, and copies `FluxerSongRequests.dll` into `Beat Saber\Plugins`. If your game is somewhere else:

```bat
build.bat "D:\SteamLibrary\steamapps\common\Beat Saber"
```

Run `build.bat` again whenever you update this mod.

### 4. Connect it

1. Start Beat Saber and go to **BeatSaber+ → Settings → Chat Request**. Press the web configuration button: your browser
   opens `http://localhost:8339`.
2. Fill in the **Fluxer Settings** card:
   - **Bot token**: paste the token from step 2.
   - **Request channels**: e.g. `song-requests`. Separate several channels with commas; names or IDs both work. Leave it
     empty to listen in every channel the bot can see.
   - **Self-hosted Fluxer only**: tick *Show advanced settings* and set **API URL** to your instance's API, normally
     `https://your-domain/api`. If unsure, open `https://your-domain/.well-known/fluxer` and use `endpoints.api_public`.
   - At the bottom, in **Chat Platforms**, tick **Fluxer**. Both Fluxer and Twitch start off: tick **Twitch** too
     only if you also stream to Twitch.
3. Press **Save**.
4. Press **Add the bot to your server**, pick your server and authorize it. You need *Manage Server* there.
   The bot asks for *View Channels* and *Send Messages*.
5. Test it: type `!bsr 25f` in your request channel. The map should appear in your queue in-game.

### Twitch and Fluxer on/off

BeatSaberPlus normally always starts its Twitch chat, so without a Twitch token your in-game chat says *"Your Twitch
token is invalid/expired"* every time. With this mod, Twitch stays off until you tick **Twitch** in the **Chat Platforms** card
at the bottom of the settings page: it never connects and never posts in your chat. **Fluxer** has the same switch.
Changes apply as soon as you press **Save**.

### What the in-game chat tells you

Each tip appears once, and again only if the problem comes back:

| In-game chat | What to do |
| --- | --- |
| `[Fluxer] No bot token set` | Paste the bot token in the Fluxer Settings card |
| `[Fluxer] Not in a server yet` | Press **Add the bot to your server** in the Fluxer Settings card |
| `[Fluxer] Request channel not found: …` | Fix the channel name under **Request channels** |
| `[Fluxer] Bot token refused` | The token is wrong or was reset in Fluxer: paste the current one |
| `[Fluxer] Can't reach Fluxer at …` | Self-hosted only: fix the **API URL** under *Show advanced settings* |
| `[Fluxer] Can't post in #…` | Give the bot *Send Messages* in that channel |
| `[Twitch] Not set up yet` / `No token set` / `No channel set` | Fill in the Twitch Settings card, or untick **Twitch** if you don't use it |

When something works, BeatSaberPlus says so itself: *Success connecting to Fluxer*, *Success joining #song-requests*,
and *Success leaving …* when you turn a platform off.

---

## For your friends

In the request channel:

| Command | Does |
| --- | --- |
| `!bsr 25f` | Request the map with [BeatSaver](https://beatsaver.com) key `25f` |
| `!bsr camellia ghost` | Search BeatSaver; the bot lists matches with their keys (only with safe mode off) |
| `!queue` | Show the queue |
| `!link` | Link the map being played |

Every other [BS+ ChatRequest command](https://github.com/hardcpp/BeatSaberPlus/wiki/%5BEN%5D-Chat-Request) works too.

Who counts as what:
- **Streamer**: the Fluxer server owner, plus any user IDs you add in the advanced settings.
- **Moderators**: members with *Administrator*, *Manage Server* or *Manage Messages*.
- **Viewers**: everyone else.

---

## Settings

Saved in `%LocalAppData%\.ChatPlex\FluxerSongRequests.json`, next to BS+'s own chat settings. Edit them from the settings page.

| Setting | Default | |
| --- | --- | --- |
| `FluxerEnabled` | `false` | Connect to Fluxer |
| `TwitchEnabled` | `false` | Let BeatSaberPlus' built-in Twitch chat connect. `false` stops it, including its token warnings |
| `BotToken` | | The bot's token |
| `Channels` | `[]` | Channel names or IDs. Empty = every text channel the bot can see |
| `CanSendMessages` | `true` | Let the bot reply |
| `StripReplyPrefix` | `true` | BS+ starts replies with `! ` (a Twitch habit); remove it on Fluxer |
| `BroadcasterUserIds` | `[]` | Extra accounts treated as the streamer |
| `ApiBaseUrl` | `https://api.fluxer.app` | Your instance's API URL if you self-host |

## Troubleshooting

Look in `Beat Saber\Logs\_latest.log` for lines starting with `[Fluxer]`.

| Problem | Fix |
| --- | --- |
| Nothing connects to Fluxer, and the chat says nothing | Tick **Fluxer** in the *Chat Platforms* card and press **Save** |
| No *Fluxer Settings* card on the settings page | The mod didn't load. Check `FluxerSongRequests.dll` and `ChatPlexSDK_BS.dll` are in `Plugins` and read the log |
| "Authorization failed: Unknown application" when adding the bot | The invite went to the wrong Fluxer instance. Set the **API URL** (self-hosted) and save first |
| 404 page when adding the bot | The API URL points at the web app. Use `https://your-domain/api` |
| Replies show the code instead of the song name (`ff / ff`), or search says it's disabled | BS+ safe mode is on: press **Disable safe mode** in the in-game Chat Request queue |
| Connected, but `!bsr` does nothing | Check the channel name, that the bot can see the channel, that the Chat Request module is enabled, and that the queue is open |
| `build.bat`: a file is "in use by another process" | Close Beat Saber, then run `build.bat` again |
| `build.bat`: "ChatPlexSDK_BS could not be resolved" | BeatSaberPlus isn't installed in the game folder `build.bat` found. Pass the right folder as an argument |

---

## Development

```
FluxerSongRequests/          the mod (C#, .NET Framework 4.8, BSIPA plugin)
  Plugin.cs                  registers the chat service with BS+ before BS+ starts its services
  FluxerService.cs           BS+ IChatService: server/channel/role cache, Fluxer message -> BS+ chat message, replies
  Gateway/FluxerGateway.cs   Fluxer gateway v1: hello, identify, heartbeats, resume, reconnect with backoff
  Gateway/FluxerRest.cs      GET /v1/gateway/bot, POST /v1/channels/{id}/messages (in order, retries 429)
  Web/FluxerWebPage.cs       the Fluxer Settings and Chat Platforms cards on BS+'s chat settings page
  TwitchControl.cs           on/off switch for BS+'s built-in Twitch chat, and its setup tips
  FluxerConfig.cs            settings file
  manifest.json              BSIPA manifest
tests/
  FluxerSongRequests.Tests/  end-to-end test: the real mod code against an in-process fake Fluxer server
  RefStubs/                  stand-ins for ChatPlexSDK, BSIPA and Unity so tests and CI run without the game
build.bat                    build + install for players
```

Build against your game, from any OS with the .NET SDK:

```bash
dotnet build FluxerSongRequests/FluxerSongRequests.csproj -c Release -p:BeatSaberDir="/path/to/Beat Saber"
```

Run the tests (no game needed):

```bash
cd tests/FluxerSongRequests.Tests && dotnet run -c Release
```

Check that the mod compiles for the game's .NET Framework 4.8 without the game installed:

```bash
dotnet build FluxerSongRequests/FluxerSongRequests.csproj -c Release -p:FluxerRefStubs=true
```

`tests/RefStubs/ChatPlexSDK_BS/real` holds unmodified copies of BS+'s MIT-licensed chat interfaces, so the test build
uses the real signatures. The stand-in assemblies are for building and testing only. Never ship them.

## Credits

- [BeatSaberPlus / ChatPlexSDK](https://github.com/hardcpp/BeatSaberPlus) by HardCPP (MIT), which does all the request handling
- [Fluxer](https://fluxer.app), the chat platform
- [BSIPA](https://github.com/nike4613/BeatSaber-IPA-Reloaded), the mod loader

## License

[MIT](LICENSE)
