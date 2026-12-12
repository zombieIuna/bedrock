<p align="center"><img src="ios/icon.png" width="120" alt="Bedrock"></p>

# Bedrock

Encrypt anything with a chain you design, keep it on as many clouds and drives as you like, find it again by its
hash, and keep your notes in the same encrypted vault, on your PC and on your iPhone.

- **Chains**: build your own encryption recipe from published, tested standards. Russian GOST by default
  (Kuznyechik, Magma, Streebog), plus AES, Serpent, Twofish, Camellia and ChaCha20, with Argon2id, scrypt or PBKDF2
  key stretching. Each chain gets an honest rating: guessing time for 1,000 GPUs, speed and unlock time on your PC.
- **`.rock` files**: chunked and authenticated (any change, cut or swap is caught before a byte is written),
  optional size padding, optional detached recipe or a chain secret as a second factor.
- **Clouds**: Google Drive, MEGA, OneDrive, Dropbox, Proton Drive, B2, S3/R2, WebDAV, SFTP, USB drives (via rclone).
  One encryption pass streams to all of them with no local copy. You choose whether to update old copies or keep
  timestamped versions. Share links are rated for what they leak (a Drive link shows your Gmail).
- **Recording (Medal-style)**: GPU capture (Desktop Duplication + NVENC/AMF/Quick Sync, CPU fallback) with game
  and PC sound. A replay buffer keeps the last 1–10 minutes and **F8** saves it as a clip; **Ctrl+F8** starts and
  stops a fast recording that needs no input. Roblox is detected from the client's own log (place id, universe,
  account), with the game's name and icon from Roblox's public API. Every video gets a SHA-256, an info file with
  its own hash, the place id hashed, and the username shown, hidden or hashed with a private salt.
- **Knows the game**: start recording before you join and it becomes that game's recording the moment you
  join (the verified panel switches too); at the end the game you played longest wins. Files go to
  `Games\<game>\`; drag a video onto another game to file it there (its recorded game and proof don't change).
- **Keeps the disk free**: under 10 GB free (adjustable), the oldest recordings are encrypted into the cloud
  with the most room, the copy there is checked, and only then deleted here. They stay listed; opening one
  brings it back and checks its SHA-256.
- **Plays from the cloud**: big moved recordings (1 GB+ or 15 min+) stream straight from the cloud - each
  1 MiB piece of the .rock is fetched by byte range, checked and decrypted in memory (about 20 s is loaded
  first), served to the player through WebView2's request hook (no local server, no port). Smaller ones are
  downloaded back after a warning; a download that wouldn't fit isn't offered.
- **Long recordings**: parts go to the cloud while recording - the first while there's still room, then at most
  2 GB each - encrypted, checked and deleted here; parts play one after another. Nothing Bedrock does while
  saving or syncing takes the disk below 3 GB (short of room, pieces are joined in place instead of copied).
  Stopping saves at once; uploads finish in the background (waiting for unlock if Bedrock is locked) and are
  retried if Bedrock was closed. No cloud and almost full: the recording is stopped and saved first.
- **Parts and games**: right-click a part to delete just that part; deleting a recording says exactly which parts
  and sizes go. Right-click a game or recording to edit its name / title and description.
- **Share links**: a copy in your cloud behind a link for a day, week, month or year (optionally with the proof
  file). Where the cloud supports it the link itself expires; Bedrock also deletes the copy when time is up.
- **Instant hotkeys**: start/stop answer immediately; recording begins without waiting for the first piece,
  and saving happens in the background.
- **Pause** (**Ctrl+F9**): breaks are cut out of the video (joined with continuous timestamps, a chapter at
  each break, with the reason you type). While paused Bedrock notes only whether there was keyboard/mouse input
  with the game in front (never which keys) and whether you left the Roblox server, so the proof can show no
  progress was made during the break.
- **Recordings library**: a folder per game, then per account (told apart by the Roblox user id, kept only as a
  keyed hash, so a renamed account stays one account), oldest first or newest first, with big thumbnails, titles
  and descriptions. Right-click a video to play it, show it in Explorer, save a copy, back it up or copy its proof;
  videos on a linked PC can be downloaded over the pinned link.
- **Automatic backups** (Settings → Recording): each new video is locked into a `.rock` with your chain and a random
  backup password kept in the vault, then sent wherever has the most room: your clouds and/or a paired iPhone.
  The phone fetches its copy, checks the SHA-256, and only then does the PC drop its waiting copy. Bedrock fills in
  the password when you open one of its backups.
- **Verified pre-record** (**Ctrl+Shift+F8**): start before opening the game. The first frame of the video already
  shows a Bedrock panel with a live clock, the session code, the account and every running program (name and
  publisher only, no paths, PIDs or memory), plus everything that starts or stops while you play. It shrinks to a
  corner badge once the game is up, so any cut shows as a clock jump.
- **Game recording checks**: cut/edit detection (picture and sound jumping together), game and version detection
  (Minecraft/Prism, Roblox), your own timestamps and notes, and an optional RFC 3161 trusted timestamp.
- **Notes**: Obsidian-style live preview (Markdown renders as you type, marks show only on the line you're on),
  `/` commands, `#tag` and `[[note]]` suggestions, right-click menus, folders, tags, backlinks, tasks and instant
  search. Built-in plugins (Outline, Daily notes, Templates, Callouts, Focus mode), switchable in Settings; Bedrock
  never runs downloaded plugin code. Import from Notesnook, Notion, Obsidian, or text and HTML files. Encrypted on disk.
- **More devices**: pair as many iPhones as you like, link PCs to each other with the same pairing link, and let
  one iPhone follow several PCs. Notes stay in step everywhere (newest edit wins, deletions travel), and every device
  sees every recording's info, hashes and thumbnail; videos stay on the PC that recorded them.
- **iPhone app**: notes (synced both ways), game recordings with their hashes and verified-session app lists, every
  rock with its hashes and share links, and on-device SHA-256 checks. Pairs with one QR scan.

## Security model (honest version)

| Where | What protects it |
|---|---|
| Files you lock | Your chain: every layer has its own HKDF-Streebog key, and every chunk is MAC'd. Safety rests on the key, never on keeping the recipe secret. |
| Everything Bedrock stores on the PC | One random 256-bit vault key, AES-256-GCM. The key is wrapped by Windows (DPAPI) or by your app password (Argon2id). Cloud logins use rclone's own config encryption with a vault-derived password. |
| Bedrock while running (Windows) | Process DACLs, so other programs, even ones running as you, can't read or write its memory or its WebView2 helpers. DLL loading is limited to system and app folders, AppInit/global-hook injection is off, the window shows as a black box in screenshots, streams and recordings, and the data folder is readable by you only. **An administrator or kernel-level code can still get in**; nothing in user mode can stop that. |
| Phone link | TLS with the PC's certificate pinned from the QR code (no CA involved), a one-time pairing code, and a random per-phone token (only its hash is stored). The phone races every path (home Wi-Fi, mesh VPN such as Tailscale, an internet route such as a playit.gg tunnel or forwarded port) and keeps the first that answers, so it works with a VPN on either side, both or neither; a VPN or relay in between sees only ciphertext. Anonymous visitors get no answer, pairing exists only while a QR is on screen, and failed requests are slowed and banned. Unpairing on the phone also revokes it on the PC. |
| Recordings | The info file next to a video has no local paths (they'd show your Windows account name) and no username salt. The pre-record panel lists program names and publishers only. Toasts and the REC timer are excluded from capture (they're plain windows with whole-window opacity, since Windows can't exclude per-pixel-alpha windows); the verified panel is deliberately in the video. Ping is measured to the Roblox game server you're on (TCP handshake, every 2 s) and follows leaves and rejoins; the server address isn't stored. FFmpeg runs in a job object, so if Bedrock ends for any reason the capture ends too. |
| Other PCs | The same pinned TLS, one-time code and per-device token as phones. Either PC can unlink and both forget each other. |
| WebView2 debug back doors | On start (before anything is decrypted) Bedrock checks for policies or environment variables that add `--remote-debugging-port` to WebView2 apps, which would let any local program read the page. It clears the environment ones and offers a one-click, Bedrock-only fix for the policy. Release builds have no debug switch. |
| iPhone | The iOS sandbox, plus an AES-GCM sealed store whose key is in the Keychain (this device only, never backed up). Data Protection *Complete* keeps it unreadable while the phone is locked. Optional Face ID lock, and a privacy cover in the app switcher. |

Kuznyechik and Magma are implemented from RFC 7801 and RFC 8891 and checked against their test vectors on every
build. They are table-driven, not constant-time: fine for files at rest, but don't reuse them in a network server.

## Windows

Needs the .NET 10 SDK and WebView2 (built into Windows 11, and on most Windows 10 PCs).

```
dotnet build            # -> bin\Bedrock.exe (the UI is read from .\ui, so UI edits need only a restart)
bin\Bedrock.exe --selftest result.txt --bench
```

Or download `Bedrock-windows.zip` from the **windows-latest** release. Bedrock registers `.rock` and `.chain` for
your account the first time it runs. For clouds, Bedrock offers to install rclone (winget) and, for recording
checks, FFmpeg.

## iPhone (SideStore)

The app is built unsigned by GitHub Actions on a Mac (`.github/workflows/build.yml`); SideStore signs it with
your Apple ID.

1. In SideStore: **Sources → +** and add
   `https://github.com/zombieIuna/bedrock/releases/download/ios-latest/apps.json`
   (or download `Bedrock.ipa` from the **ios-latest** release and open it with SideStore).
2. On the PC: **Devices → Pair your iPhone**. On the iPhone: open Bedrock → **Scan** (the Camera app works too).

Free Apple IDs allow 3 sideloaded apps (SideStore counts as one), and SideStore refreshes them every 7 days.

To build yourself on a Mac: `brew install xcodegen && cd ios && xcodegen generate`, then open `Bedrock.xcodeproj`.

## Layout

```
src/        C# app (WinForms + WebView2): Gost.cs, Rock.cs (format), Vault.cs, Harden.cs, Sync.cs, Peers.cs (PC-to-PC),
            Recorder.cs (capture, replay buffer, sessions), Roblox.cs, Overlay.cs (verified panel, toasts, hotkeys) ...
ui/         the PC interface (plain HTML/CSS/JS); ui/vendor = marked, DOMPurify, turndown (licenses inside)
ios/        SwiftUI iPhone app (XcodeGen project.yml)
tests/      crypto self-test harness (dotnet run -c Release -- bench)
```

## .rock format v1

```
"ROCK" | version | flags (1 = detached) | salt
public JSON (KDF steps and what's needed to unlock; "{}" when detached)
header IV | sealed header (Kuznyechik-CTR: layers + IVs, MAC, chunk size, sizes, metadata) | header tag (HMAC-Streebog-512)
chunks: ciphertext | tag = HMAC(macKey, headerTag | index | final | ciphertext)
```

The Rock ID is the plain SHA-256 of the whole `.rock` file, so any device can check it.
