# EoUser-BR Verified Badge — client mod

This is the client-side renderer for the EoUser-BR verified badge. It is separate from the Empostor server plugin in /plugin. The badge texture generator now uses the same 96×96 drawing algorithm as CriCri Mods' public `SpriteDoSelo` implementation, adapted for EoUser-BR.

## What it does

- Builds the circular badge as a real Unity Sprite from a 96×96 texture.
- Draws the check mark as vector strokes inside that texture.
- Supports white or dark check marks.
- Detects an invisible marker in active TextMeshPro labels, removes it locally and draws the Sprite.
- Handles world-space TextMeshPro with SpriteRenderer and UI TextMeshPro with Image.

No visible Unicode check mark, combining character, emoji, or font glyph is used.

## Marker contract

The server plugin must prefix a verified player's replicated name with one of these invisible markers:

- U+2063: white check
- U+2064: dark check (for a player whose color is White)

The client removes the marker and draws the actual graphic. The current server listener still uses the old visible Unicode combination. Do not change the server listener to these markers until this client DLL has been built and tested.

Clients without this client mod will not draw the graphic. They receive the invisible marker but no Sprite renderer. All players who need to see the graphic must have the client mod installed.

## Build requirements

This project targets the Android IL2CPP BepInEx/Fusion Core environment. It must be compiled against the interop assemblies generated for the exact Among Us version being tested.

Build command:

dotnet build client/EoUserBRBadge/EoUserBRBadge.csproj -c Release -p:InteropDir=/path/to/among-us-interop -p:BepInExCore=/path/to/BepInEx/core

Expected output: EoUserBRBadge.dll.

The current environment does not contain the phone-generated interop assemblies for Among Us 2026.12.1, so this source has not been compiled or runtime-tested. The first in-game test must verify the lobby name, meeting vote card, and chat separately. A screen only receives the badge if its player name is rendered in a TMP label that contains the invisible marker.

## Research

The implementation approach was informed by the public CriCri-Mods repository:
https://github.com/Cricri124/CriCri-Mods

Its public code creates a 96×96 Texture2D, draws the circle and check into pixels, creates a Unity Sprite and positions a SpriteRenderer next to a TMP name. It does not use a Unicode check glyph. That source also shows that Android needs a BepInEx/Fusion Core client mod, while the region/server plugin alone cannot render the graphic.

This EoUser-BR client module is an independent implementation and does not include CriCri's assets or private signing keys.
