@echo off
setlocal EnableDelayedExpansion
title ParaAIChat installer

rem ---------------------------------------------------------------
rem  One-click install: copy ParaAIChat.dll and the data folder if new
rem  into the game BepInEx plugins folder, backing up any previous dll.
rem  All output is English on purpose: a UTF-8 bat with Chinese
rem  text breaks under code page 936.
rem ---------------------------------------------------------------

set "HERE=%~dp0"
if "%HERE:~-1%"=="\" set "HERE=%HERE:~0,-1%"
set "GAMEDIR="

if exist "%HERE%\game_dir.txt" set /p GAMEDIR=<"%HERE%\game_dir.txt"
if defined GAMEDIR if not exist "%GAMEDIR%\Paralives.exe" set "GAMEDIR="
rem ---- auto-detect: scan every drive letter for a common Steam library ----
rem  (nothing is hard-coded; any letter, any of the usual Steam layouts)
for %%D in (C D E F G H I J K L M N O P Q R S T U V W X Y Z) do (
  if not defined GAMEDIR if exist "%%D:\SteamLibrary\steamapps\common\Paralives\Paralives.exe" set "GAMEDIR=%%D:\SteamLibrary\steamapps\common\Paralives"
  if not defined GAMEDIR if exist "%%D:\Steam\steamapps\common\Paralives\Paralives.exe" set "GAMEDIR=%%D:\Steam\steamapps\common\Paralives"
  if not defined GAMEDIR if exist "%%D:\steamapps\common\Paralives\Paralives.exe" set "GAMEDIR=%%D:\steamapps\common\Paralives"
  if not defined GAMEDIR if exist "%%D:\Program Files (x86)\Steam\steamapps\common\Paralives\Paralives.exe" set "GAMEDIR=%%D:\Program Files (x86)\Steam\steamapps\common\Paralives"
  if not defined GAMEDIR if exist "%%D:\Games\Steam\steamapps\common\Paralives\Paralives.exe" set "GAMEDIR=%%D:\Games\Steam\steamapps\common\Paralives"
)

if not defined GAMEDIR if exist "C:\Program Files (x86)\Steam\steamapps\common\Paralives\Paralives.exe" set "GAMEDIR=C:\Program Files (x86)\Steam\steamapps\common\Paralives"

echo.
echo  ParaAIChat - one click install
echo  ------------------------------
if defined GAMEDIR echo  Game folder: !GAMEDIR!

if not defined GAMEDIR (
  echo.
  echo  [X] Paralives.exe not found.
  echo      Create a file named game_dir.txt next to this bat and put the
  echo      full game folder path inside it, e.g.
  echo      D:\SteamLibrary\steamapps\common\Paralives
  echo.
  pause
  exit /b 1
)

set "PLUG=!GAMEDIR!\BepInEx\plugins"
if not exist "!PLUG!" (
  echo.
  echo  [X] BepInEx\plugins not found.
  echo      Install BepInEx 5 x64 into the game folder first, run the game
  echo      once to the main menu, then run this installer again.
  echo.
  pause
  exit /b 1
)

if not exist "%HERE%\ParaAIChat.dll" (
  echo.
  echo  [X] ParaAIChat.dll missing next to this bat.
  echo.
  pause
  exit /b 1
)

echo  Plugin dir: !PLUG!
echo.

rem ---- close the game if it is running (the dll would be locked) ----
tasklist /fi "imagename eq Paralives.exe" | findstr /i /c:"Paralives.exe" >nul
if not errorlevel 1 (
  echo  ** Paralives is running - please quit it first, then run again.
  echo.
  pause
  exit /b 1
)

rem ---- backup timestamps ----
set "STAMP=%DATE:~0,4%%DATE:~5,2%%DATE:~8,2%-%TIME:~0,2%%TIME:~3,2%%TIME:~6,2%"
set "STAMP=%STAMP: =0%"

if exist "!PLUG!\ParaAIChat.dll" (
  echo  [1/4] Backing up old dll ...
  copy /y "!PLUG!\ParaAIChat.dll" "!PLUG!\ParaAIChat.dll.bak-%STAMP%" >nul
) else (
  echo  [1/4] No previous dll, fresh install.
)

echo  [2/4] Copying ParaAIChat.dll ...
copy /y "%HERE%\ParaAIChat.dll" "!PLUG!\ParaAIChat.dll" >nul
if errorlevel 1 (
  echo.
  echo  [X] Copy failed. Antivirus may be locking the file.
  echo.
  pause
  exit /b 1
)

if exist "%HERE%\CSCore.dll" (
  echo  [3/4] Copying CSCore.dll - FLAC decoder ...
  copy /y "%HERE%\CSCore.dll" "!PLUG!\CSCore.dll" >nul
)

echo  [4/4] Preparing data folder ...
if not exist "!PLUG!\ParaAIChat.data" mkdir "!PLUG!\ParaAIChat.data"
if exist "%HERE%\data-template\icons" (
  if not exist "!PLUG!\ParaAIChat.data\icons" mkdir "!PLUG!\ParaAIChat.data\icons"
  xcopy /e /i /y "%HERE%\data-template\icons" "!PLUG!\ParaAIChat.data\icons\" >nul
  echo        icons installed
)
if exist "%HERE%\data-template\FilePicker.exe" (
  if not exist "!PLUG!\ParaAIChat.data\FilePicker.exe" (
    copy /y "%HERE%\data-template\FilePicker.exe" "!PLUG!\ParaAIChat.data\FilePicker.exe" >nul
    echo        FilePicker.exe installed
  )
)

echo.
echo  Done. Start the game, open the phone UI (F7 by default).
echo  Your chats / personas / memories stay in:
echo    !PLUG!\ParaAIChat.data
echo.
pause
exit /b 0
