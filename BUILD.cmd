@echo off
chcp 65001 >nul
setlocal DisableDelayedExpansion
set "DOTNET_CLI_UI_LANGUAGE=en-US"
cd /d "%~dp0"
where dotnet >nul 2>nul || (echo Zainstaluj .NET 10 SDK.& pause & exit /b 1)
if exist "install-1.0-rc2" (echo Przenies istniejacy install-1.0-rc2 przed ponownym buildem.& pause & exit /b 1)
set "LOG=%CD%\build-1.0-rc2-%RANDOM%-%RANDOM%.log"
dotnet --list-sdks > "%LOG%" 2>&1
findstr /b /c:"10." "%LOG%" >nul || (echo Brak .NET 10 SDK. Zainstaluj .NET 10 SDK, nie sam Runtime.& type "%LOG%" & pause & exit /b 1)
set "STAGE=%CD%\.build-1.0-rc2-%RANDOM%-%RANDOM%"
if exist "%STAGE%" (echo Katalog tymczasowy istnieje.& pause & exit /b 1)
mkdir "%STAGE%" || goto failed
set "BIN=%STAGE%\bin"
set "PACKAGE=%STAGE%\package"
set "OUT=%PACKAGE%\game\csgo\addons\counterstrikesharp\plugins\Paintball"
echo.>> "%LOG%"
echo Dotnet info:>> "%LOG%"
dotnet --info >> "%LOG%" 2>&1
echo Target: net10.0; CSS API restored automatically from NuGet.>> "%LOG%"
echo Pobieranie API CounterStrikeSharp z NuGet i kompilacja...
dotnet restore src\Paintball.csproj --source https://api.nuget.org/v3/index.json >> "%LOG%" 2>&1
if errorlevel 1 goto failed
echo Kompilacja Release. Szczegoly w pliku build-1.0-rc2-*.log.
dotnet build src\Paintball.csproj -c Release --no-incremental --no-restore -o "%BIN%" >> "%LOG%" 2>&1
if errorlevel 1 goto failed
if not exist "%BIN%\Paintball.dll" goto failed
mkdir "%OUT%" || goto failed
copy /y "%BIN%\Paintball.dll" "%OUT%\" >nul || goto failed
copy /y config\paintball.cfg "%OUT%\" >nul || goto failed
if not exist "%BIN%\Paintball.deps.json" goto nodeps
copy /y "%BIN%\Paintball.deps.json" "%OUT%\" >nul || goto failed
:nodeps
if exist "install-1.0-rc2" goto failed
move "%PACKAGE%" "install-1.0-rc2" >nul || goto failed
rmdir /s /q "%STAGE%"
type "%LOG%"
echo BUILD OK - install-1.0-rc2 gotowy do testow CS2.
echo Log: "%LOG%"
pause
exit /b 0
:failed
if exist "%STAGE%" rmdir /s /q "%STAGE%"
type "%LOG%"
echo BUILD FAILED - nie wgrywaj niezweryfikowanych plikow.
echo W razie bledu wyslij plik build-1.0-rc2-*.log (sprawdz prywatne sciezki przed wyslaniem).
pause
exit /b 1
