# EoUser-BR Verified Badge — client mod

This is the client-side renderer for the EoUser-BR verified badge. It is separate from the Empostor server plugin in /plugin. The badge texture generator now uses the same 96×96 drawing algorithm as CriCri Mods' public `SpriteDoSelo` implementation, adapted for EoUser-BR.

## What it does

- Builds the circular badge as a real Unity Sprite from a 96×96 texture.
- Draws the check mark as vector strokes inside that texture.
- Supports white or dark check marks.
- Detects an invisible marker in active TextMeshPro labels, removes it locally and draws the Sprite.
- Handles world-space TextMeshPro with SpriteRenderer and UI TextMeshPro with Image.

No visible Unicode check mark, combining character, emoji, or font glyph is used.

## Integrated server/client flow

1. The Empostor plugin checks `/profiles/{FriendCode}` when a player becomes ready.
2. If `verified` is true, the server prefixes the replicated name with U+2063 or U+2064. White player color receives the dark-check variant; all other colors receive the white-check variant.
3. The client scans active TextMeshPro labels in the OnlineGame scene, removes the invisible marker locally, and draws the CriCri-style Sprite. This makes the same mechanism eligible for lobby nameplates, meeting/voting labels and chat bubbles when those UI elements render the replicated player name.

The marker and the client renderer are now wired together in source. The actual lobby, meeting and chat surfaces still require in-game validation with the target Among Us build.

## Marker contract

The server plugin must prefix a verified player's replicated name with one of these invisible markers:

- U+2063: white check
- U+2064: dark check (for a player whose color is White)

The client removes the marker and draws the actual graphic. The Empostor server listener now uses these markers. The client renderer source is integrated, but the client DLL must be built and tested before relying on the graphic in-game.

Clients without this client mod will not draw the graphic. They receive the invisible marker but no Sprite renderer. All players who need to see the graphic must have the client mod installed.

## Build requirements

This project targets the Android IL2CPP BepInEx/Fusion Core environment. It must be compiled against the interop assemblies generated for the exact Among Us version being tested.

Build command:

dotnet build client/EoUserBRBadge/EoUserBRBadge.csproj -c Release -p:InteropDir=/path/to/among-us-interop -p:BepInExCore=/path/to/BepInEx/core

Expected output: EoUserBRBadge.dll.

The current repository build does not include the phone-generated interop assemblies for Among Us 2026.12.1, so the client source has not yet been compiled or runtime-tested. The first in-game test must verify the lobby name, meeting vote card, and chat separately. A screen only receives the badge if its player name is rendered in a TMP label that contains the invisible marker.

## Research

The implementation approach was informed by the public CriCri-Mods repository:
https://github.com/Cricri124/CriCri-Mods

Its public code creates a 96×96 Texture2D, draws the circle and check into pixels, creates a Unity Sprite and positions a SpriteRenderer next to a TMP name. It does not use a Unicode check glyph. That source also shows that Android needs a BepInEx/Fusion Core client mod, while the region/server plugin alone cannot render the graphic.

This EoUser-BR client module is an independent implementation and does not include CriCri's assets or private signing keys.
