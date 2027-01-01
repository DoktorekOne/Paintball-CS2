# Native interoperability / Interoperacyjność natywna

Linux x64, CounterStrikeSharp 1.0.381, .NET 10. CTakeDamageInfo/Result (280/96) i TakeDamageOld zachowane. Klasy i sygnatury sa sprawdzane przed wlaczeniem. NativeFlightLaunch oraz indeksy StartTouch/Touch/CollisionRulesChanged (149/150/187) bez zmian. Nie jest to gwarancja ABI po aktualizacji gry. Wlasne rekordy obrazen sa konstruowane i niszczone parami, bez recznego HP. Nie dodano zaleznosci runtime od innych pluginow. W razie niezgodnosci lub awarii wylacz plugin i wróć do ostatniej odebranej wersji.

## Zrodla interoperacyjnosci
- https://github.com/Source2Mod/source2mod-sdk/blob/main/src/sdk/game/shared/takedamageinfo.cpp
- https://github.com/Source2Mod/source2mod-sdk/blob/main/src/sdk/game/shared/takedamageresult.cpp
- https://github.com/alliedmodders/s2sdk/blob/cs2/public/schemalib/schemaclassinfo_data.h
- https://github.com/alliedmodders/s2sdk/blob/cs2/public/schemasystem/ischemasystem.h
- https://github.com/alliedmodders/s2sdk/blob/cs2/public/schemasystem/minschema.h
- https://github.com/ianlucas/cs2-signatures/blob/main/.github/docs/SwiftlyS2.md
- https://github.com/roflmuffin/CounterStrikeSharp/blob/v1.0.381/managed/CounterStrikeSharp.API/Modules/Memory/VirtualFunctions.cs
- https://github.com/roflmuffin/CounterStrikeSharp/blob/v1.0.381/managed/CounterStrikeSharp.API/Generated/Schema/Classes/CTakeDamageResult.g.cs
