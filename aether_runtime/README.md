# Aether host

This project builds a shared .NET 10 NativeAOT library for the Aether LiveMaker provider. The header in [include/aether_livemaker.h](include/aether_livemaker.h) describes its private entry point and function table. The Aether build supplies the CJK fallback font, FFmpeg entry points, audio device and platform packaging. The host shares scene traversal, input, text layout and glyph painting with LiveMaker Player. It renders at the game project's native resolution without creating a window or loading Raylib.

The caller serializes open, tick, input, frame read and close. A separate device thread may call mix with interleaved 48 kHz stereo float samples until the device is stopped. With no device, the VM advances the audio clock during ticks so media waits can complete. An explicit script termination returns 1 from tick. A completed page can still have active event handlers.

Place loose resources next to the VF archive. A local font named by a StringReloads wildcard override can supply remapped glyphs. Only the font selection is read. The host never loads DLLs from the game directory. The VM imports legacy saves read-only and writes its own archive under the writable root provided by Aether.

The software compositor supports straight-alpha sprites, additive blending, clipping, transforms, text and embedded images, tiles, particles, waves, scene captures and timed transitions. Specialized wipes without a matching software implementation use a crossfade. MIDI has no bundled sound bank. The embedded host leaves OS dialogs, clipboard access, URL launches, wallpaper changes and arbitrary file extraction disabled.
