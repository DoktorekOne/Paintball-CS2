<div align="center">

<img src="assets/paintball.png" alt="Paintball CS2 — promotional banner" width="100%">

# 🎨 Paintball CS2

**Classic Paintball. Modern Engine. New Experience.**

[![Release](https://img.shields.io/badge/release-1.0.1-blue)](https://github.com/DoktorekOne/Paintball-CS2/releases) [![License](https://img.shields.io/badge/license-GPL--3.0-green)](LICENSE) ![Engine](https://img.shields.io/badge/engine-Source%202-orange) ![C%23](https://img.shields.io/badge/language-C%23-purple) ![Config](https://img.shields.io/badge/config-EN%20%2F%20PL-lightgrey)

**[📥 Download / Pobierz](https://github.com/DoktorekOne/Paintball-CS2/releases) · [🔊 Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3866819232) · [🐛 Issues / Zgłoś błąd](https://github.com/DoktorekOne/Paintball-CS2/issues)**

[🇬🇧 English](#english) · [🇵🇱 Polski](#polski)

</div>

---

## English

### 🎮 The classic is back!

**Paintball CS2** is a standalone server plugin inspired by the legendary Paintball mode from Counter-Strike 1.6. Experience colorful paintball battles in Counter-Strike 2, using native Source 2 engine mechanics wherever possible.

| Feature | Description |
| --- | --- |
| 🎯 Native physics | Engine-driven projectile movement, gravity and collisions |
| 🔫 Paintball marker | MP7 with configurable projectile speed, damage, size and lifetime |
| 🎨 Colorful gameplay | Team-based or random colors, paint splashes and automatic cleanup |
| 🔊 Spatial audio | Dedicated firing sound and four randomized impact sounds, emitted from the projectile after contact |
| 💣 Paint grenade | Six-color liquid 3D burst, cascading paintball audio and 100 HP player damage within 80% of the native HE radius |
| 💥 Map interactions | Native damage, kill registration and support for destructible map objects |
| ⚙️ Easy configuration | One bilingual `paintball.cfg`, English and Polish |
| 📦 Standalone | No database, website or additional addon-manager plugin required |

Native manual and automatic reload, knives, Zeus, grenades and C4 gameplay are retained; regular firearm purchases are restricted.

### 🚀 Getting started

**Requirements:** a Linux x64 CS2 dedicated server, MetaMod:Source and CounterStrikeSharp (build API pinned to 1.0.381). Building from source requires the .NET 10 SDK on Windows.

1. Download a package from [Releases](https://github.com/DoktorekOne/Paintball-CS2/releases) and extract it.
2. If using the source package, run `BUILD.cmd` on Windows to compile the plugin.
3. Stop the server and upload the contents of `install-1.0.1/game/` to the server `game/` directory, preserving the directory structure.
4. For a new installation, configure `paintball.cfg` in `csgo/addons/counterstrikesharp/plugins/Paintball/` (relative to `game/`). For an existing installation, back up and retain the working configuration and replace only the plugin DLL and its generated `.deps.json` if present. Restart the server. The plugin reads the CFG directly; do not execute it with `exec`.

Custom sounds and grenade visual effects are distributed through the shared [Steam Workshop addon](https://steamcommunity.com/sharedfiles/filedetails/?id=3866819232). The plugin retains automatic download, validation and map mounting of the official addon. The supplied CFG sets `pb_workshop_id 3866819232` and `pb_workshop_auto_update 1`. Steam/CS2 delivers the mounted addon to connecting players. `0` disables the plugin’s download requests but does not prevent Steam or engine updates. Retain the resource names and event prefix. No VPK, asset sources or publication tools are bundled here.

### ⚡ Development status

The project prioritizes native engine mechanics and minimal custom simulation. The gameplay baseline was tested on the official `de_mirage` map. **Version 1.0.1** includes the LIQUID WIDE paint grenade effects distributed separately through Steam Workshop. Full regression testing of this release is not yet documented. Native ABI compatibility can change after CS2 updates; see [ABI notes](docs/ABI.md). Feedback and compatibility reports are welcome.

---

## Polski

### 🎮 Powrót klasyki!

**Paintball CS2** to samodzielny plugin serwerowy inspirowany legendarnym trybem Paintball z Counter-Strike 1.6. Kolorowe bitwy paintballowe powracają w Counter-Strike 2, z maksymalnym wykorzystaniem natywnych mechanizmów silnika Source 2.

| Funkcjonalność | Opis |
| --- | --- |
| 🎯 Natywna fizyka | Lot kulek, grawitacja i kolizje obsługiwane przez silnik gry |
| 🔫 Marker paintballowy | MP7 z regulacją prędkości, obrażeń, rozmiaru i czasu życia kulek |
| 🎨 Kolorowa rozgrywka | Kolory drużynowe lub losowe, rozpryski farby i automatyczne czyszczenie |
| 🔊 Dźwięk przestrzenny | Dźwięk strzału oraz cztery losowe dźwięki rozbicia emitowane z kulki po kontakcie |
| 💣 Granat paintballowy | Sześciokolorowa eksplozja płynnej farby 3D, kaskadowy dźwięk i 100 HP obrażeń gracza w 80% natywnego promienia HE |
| 💥 Interakcje z mapą | Natywne obrażenia, naliczanie zabójstw i obsługa niszczalnych obiektów |
| ⚙️ Prosta konfiguracja | Jeden dwujęzyczny plik `paintball.cfg` (PL/EN) |
| 📦 Niezależność | Bez bazy danych, strony WWW i dodatkowego pluginu do obsługi dodatków |

Zachowano ręczne i automatyczne przeładowywanie, noże, Zeusa, granaty i rozgrywkę z C4; zakup zwykłej broni palnej jest ograniczony.

### 🚀 Instalacja

**Wymagania:** dedykowany serwer CS2 Linux x64, MetaMod:Source i CounterStrikeSharp (API kompilacji 1.0.381). Kompilacja źródeł wymaga .NET 10 SDK w Windows.

1. Pobierz paczkę z zakładki [Releases](https://github.com/DoktorekOne/Paintball-CS2/releases) i rozpakuj ją.
2. Jeżeli korzystasz ze źródeł, uruchom `BUILD.cmd` w systemie Windows.
3. Zatrzymaj serwer i wgraj zawartość `install-1.0.1/game/` do katalogu `game/` serwera, zachowując strukturę folderów.
4. Przy nowej instalacji dostosuj `paintball.cfg` w `csgo/addons/counterstrikesharp/plugins/Paintball/` (względem `game/`). Przy aktualizacji zachowaj kopię działającego CFG i podmień tylko DLL oraz wygenerowany `.deps.json`, jeśli występuje. Uruchom serwer ponownie. CFG jest czytany bezpośrednio przez plugin; nie używaj `exec`.

Dedykowane dźwięki i efekty graficzne granatu są udostępniane przez wspólny [dodatek Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3866819232). Plugin zachowuje automatyczne pobieranie, walidację i montowanie oficjalnego dodatku na mapie. Dołączony CFG ustawia `pb_workshop_id 3866819232` oraz `pb_workshop_auto_update 1`. Steam/CS2 dostarcza zamontowany dodatek graczom przy połączeniu. Wartość `0` wyłącza żądania pobierania przez plugin, ale nie blokuje aktualizacji Steam ani silnika. Zachowaj nazwy zasobów i prefiks zdarzeń. Repozytorium nie zawiera VPK, źródeł zasobów ani narzędzi publikacji.

### ⚡ Status projektu

Priorytetem jest wykorzystanie natywnego silnika i ograniczenie zbędnych symulacji w kodzie pluginu. Bazową mechanikę testowano na oficjalnej mapie `de_mirage`. **Wersja 1.0.1** obejmuje efekty granatu LIQUID WIDE dostarczane osobno przez Steam Workshop. Pełny odbiór regresji tego wydania nie jest jeszcze udokumentowany. Natywne ABI może się zmienić po aktualizacji CS2; zobacz [uwagi o ABI](docs/ABI.md). Zachęcam do testowania i zgłaszania uwag.

---

## Project layout / Struktura projektu

| Path / Ścieżka | Contents / Zawartość |
| --- | --- |
| `src/` | C# plugin source / Kod pluginu |
| `config/` | Bilingual configuration / Konfiguracja PL/EN |
| `BUILD.cmd` | Windows DLL build / Kompilacja DLL |
| `docs/` | Native compatibility notes / Uwagi o kompatybilności |


---

## 📄 License / Licencja

Plugin source code / Kod źródłowy pluginu: [GNU General Public License v3.0](LICENSE). Workshop audio assets are separate from the code license. / Zasoby dźwiękowe Workshop nie są objęte automatycznie licencją kodu.

<div align="center">

### ❤️ Created for the Counter-Strike community

If you enjoy the project, leave a ⭐! / Jeżeli podoba Ci się projekt, zostaw ⭐!

**[Report a bug / Zgłoś błąd](https://github.com/DoktorekOne/Paintball-CS2/issues)**

</div>
