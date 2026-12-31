<div align="center">

<img src="assets/paintball.png" alt="Paintball CS2 — promotional banner" width="100%">

# 🎨 Paintball CS2

**Classic Paintball. Modern Engine. New Experience.**

[![Release](https://img.shields.io/badge/release-1.0.0--RC2-blue)](https://github.com/DoktorekOne/Paintball-CS2/releases) [![License](https://img.shields.io/badge/license-GPL--3.0-green)](LICENSE) ![Engine](https://img.shields.io/badge/engine-Source%202-orange) ![C%23](https://img.shields.io/badge/language-C%23-purple) ![Config](https://img.shields.io/badge/config-EN%20%2F%20PL-lightgrey)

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
| 💥 Map interactions | Native damage, kill registration and support for destructible map objects |
| ⚙️ Easy configuration | One bilingual `paintball.cfg`, English and Polish |
| 📦 Standalone | No database, website or additional addon-manager plugin required |

Native manual and automatic reload, knives, Zeus, grenades and C4 gameplay are retained; regular firearm purchases are restricted.

### 🚀 Getting started

**Requirements:** a CS2 dedicated server, MetaMod:Source and CounterStrikeSharp. Building from source requires the .NET 10 SDK.

1. Download a package from [Releases](https://github.com/DoktorekOne/Paintball-CS2/releases) and extract it.
2. If using the source package, run `BUILD.cmd` on Windows to compile the plugin.
3. Stop the server and upload the generated plugin and configuration files to the appropriate server directories, following the included documentation.
4. Adjust `paintball.cfg` and restart the server.

Custom sounds are distributed through the shared [Steam Workshop addon](https://steamcommunity.com/sharedfiles/filedetails/?id=3866819232). The plugin handles Workshop integration; no separate VPK copy is bundled.

### ⚡ Development status

The project prioritizes native engine mechanics and minimal custom simulation. The gameplay baseline was tested on the official `de_mirage` map. **1.0.0 RC2 is a release candidate**, not a fully validated stable release. Feedback and compatibility reports are welcome.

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
| 💥 Interakcje z mapą | Natywne obrażenia, naliczanie zabójstw i obsługa niszczalnych obiektów |
| ⚙️ Prosta konfiguracja | Jeden dwujęzyczny plik `paintball.cfg` (PL/EN) |
| 📦 Niezależność | Bez bazy danych, strony WWW i dodatkowego pluginu do obsługi dodatków |

Zachowano ręczne i automatyczne przeładowywanie, noże, Zeusa, granaty i rozgrywkę z C4; zakup zwykłej broni palnej jest ograniczony.

### 🚀 Instalacja

**Wymagania:** dedykowany serwer CS2, MetaMod:Source i CounterStrikeSharp. Kompilacja źródeł wymaga .NET 10 SDK.

1. Pobierz paczkę z zakładki [Releases](https://github.com/DoktorekOne/Paintball-CS2/releases) i rozpakuj ją.
2. Jeżeli korzystasz ze źródeł, uruchom `BUILD.cmd` w systemie Windows.
3. Zatrzymaj serwer i wgraj wygenerowane pliki pluginu oraz konfigurację do odpowiednich katalogów zgodnie z dołączoną instrukcją.
4. Dostosuj `paintball.cfg` i uruchom ponownie serwer.

Dedykowane dźwięki są udostępniane przez wspólny [dodatek Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3866819232). Plugin obsługuje integrację Workshop; kopia VPK nie jest dołączana do paczki.

### ⚡ Status projektu

Priorytetem jest wykorzystanie natywnego silnika i ograniczenie zbędnych symulacji w kodzie pluginu. Bazową mechanikę testowano na oficjalnej mapie `de_mirage`. **1.0.0 RC2 jest wydaniem przedpremierowym**, a nie w pełni zweryfikowaną wersją stabilną. Zachęcam do testowania i zgłaszania uwag.

---

## 📄 License / Licencja

Plugin source code / Kod źródłowy pluginu: [GNU General Public License v3.0](LICENSE). Workshop audio assets are separate from the code license. / Zasoby dźwiękowe Workshop nie są objęte automatycznie licencją kodu.

<div align="center">

### ❤️ Created for the Counter-Strike community

If you enjoy the project, leave a ⭐! / Jeżeli podoba Ci się projekt, zostaw ⭐!

**[Report a bug / Zgłoś błąd](https://github.com/DoktorekOne/Paintball-CS2/issues)**

</div>
