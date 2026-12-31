# Paintball CS2 — 1.0.0-rc.2

Standalone Paintball game mode for Counter-Strike 2 and CounterStrikeSharp. Release candidate, not a certified stable release.

## Features

- MP7 marker, engine-driven projectile flight and native contact/damage handling.
- Team or random ball colours, paint marks with bounded entity usage and round cleanup.
- Native reload, knives, Zeus, grenades and bomb gameplay retained; normal firearm purchases restricted.
- Workshop-based custom shot and impact sounds enabled by default; impact emitter is the original projectile after contact, not the shooter. The model is reduced only after contact. No extra addon-manager plugin is required by this project.
- One bilingual (English/Polish) `paintball.cfg`.

## Requirements and installation

- Linux x64 CS2 dedicated server with Metamod and CounterStrikeSharp. The source targets .NET 10 and pins CounterStrikeSharp.API 1.0.381. Native ABI compatibility must be rechecked after game updates. See [ABI notes](docs/ABI.md).
- Build on Windows with .NET 10 SDK: run `BUILD.cmd`. Alternatively run `dotnet build src/Paintball.csproj -c Release`.
- Stop the server. Back up the previous plugin/config. Remove the old plugin directory from the active CounterStrikeSharp plugins directory (do not load both versions).
- Copy the generated `install-1.0-rc2/game/csgo/addons/counterstrikesharp/plugins/Paintball/` directory to your server's corresponding plugins directory. On hosts whose root already contains `csgo`, omit the leading `game/`.
- `paintball.cfg` belongs beside `Paintball.dll`. Do not execute it as a native server CFG. Restart to apply changes.

## Custom audio / Workshop

Custom marker shot and all four impact sounds are enabled by default. The supplied configuration points to the existing [Steam Workshop audio addon](https://steamcommunity.com/sharedfiles/filedetails/?id=3866819232). The plugin requests installation and mounts the addon with the engine; it does not require an extra addon-manager plugin. Keep the existing internal event prefix unchanged, even though the plugin itself is named Paintball.

Server operators do not need to create or publish their own audio addon. The Workshop item must remain accessible to their servers and clients. Fresh download and availability from an unrelated Steam account have not yet been verified for this release. Steam-managed installations may depend on hosting/library permissions. Restart for the initial mount; see `workshop/README.md` for Workshop delivery details. No VPK is bundled; Steam Workshop is the sole default source of audio assets.

The `workshop-template/` directory is optional source material for a future replacement addon. `pb_workshop_id 0` is an explicit opt-out (custom audio off). Before public distribution, confirm rights to the recordings and select the source-code license. No license has been selected on the owner's behalf. VPK files are excluded from Git; audio delivery uses Workshop.

## Configuration and limits

The accepted technical values (MP7, collision radius 1.5, max 256 in-flight balls, base model diameter 16, native effect suppression, native pitch 0, automatic Workshop checks) are internal. Other gameplay settings are configurable. The 48-splash-group limit is enforced in the config (192 visual entities). Audio retention uses at most 64 existing projectile sources, 2-tick settling and 2-second retention. The old full configuration is not compatible; use the new template and transfer custom gameplay values individually.

## Validation

Source cleanup is based on a server-tested version. This release has static package/config checks only; it has not been compiled or run on CS2 in the preparation environment. A live test must verify loading, flight, impacts, positional audio, disappearing balls, reloading, map objects, round cleanup and Workshop mounting. Performance changes are conservative, not benchmarked.

---

## Instrukcja po polsku

Wymagany serwer CS2 Linux x64 z Metamod i CounterStrikeSharp; do kompilacji .NET 10 SDK. Uruchom `BUILD.cmd`, zatrzymaj serwer, zachowaj kopię starej wersji i usuń poprzedni katalog pluginu z aktywnych pluginów CSS. Wgraj katalog `Paintball` z `install-1.0-rc2`. Nie uruchamiaj dwóch wersji jednocześnie. Plik `paintball.cfg` ma być obok DLL. Użyj nowego CFG, a własne wartości przenieś ręcznie. Restart serwera stosuje konfigurację.

Dźwięk markera oraz cztery warianty rozbicia są włączone domyślnie. CFG wskazuje istniejący [dodatek Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3866819232). Nie trzeba tworzyć własnego dodatku ani instalować dodatkowego menedżera. Zachowaj wewnętrzny prefiks zdarzeń dla zgodności z VPK. Plugin pozostaje pod neutralną nazwą Paintball. Paczka nie zawiera VPK; pobieranie i montowanie dźwięków obsługuje Steam Workshop. `pb_workshop_id 0` wyłącza własne audio na życzenie. Szablon `workshop-template/` jest opcjonalny dla twórców alternatywnego dodatku. Przed publicznym wydaniem potwierdź widoczność dodatku dla innych kont, prawa do nagrań i licencję kodu. Nie zweryfikowano jeszcze pobrania od zera przez niezależne konto Steam.

Wersja RC wymaga kompilacji i odbioru na serwerze; zgodność natywnych sygnatur zależy od wersji gry. Nie zmieniono algorytmu lotu, obrażeń, pozycjonowania źródła dźwięku ani ukrywania kulki po kontakcie.
