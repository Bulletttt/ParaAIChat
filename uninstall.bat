@echo off
setlocal EnableDelayedExpansion
title ParaAIChat uninstaller

rem ---------------------------------------------------------------
rem  One-click uninstall: move the data folder into a backup folder
rem  next to this bat, then delete the dll and its .bak copies.
rem  Nothing is permanently deleted unless the move fails.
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
echo  ParaAIChat - uninstall
echo  ---------------------
if defined GAMEDIR echo  Game folder: !GAMEDIR!

if not defined GAMEDIR (
  echo.
  echo  [X] Paralives.exe not found. Create game_dir.txt next to this bat
  echo      with the game folder path inside.
  echo.
  pause
  exit /b 1
)

set "PLUG=!GAMEDIR!\BepInEx\plugins"

tasklist /fi "imagename eq Paralives.exe" | findstr /i /c:"Paralives.exe" >nul
if not errorlevel 1 (
  echo  ** Paralives is running - please quit it first, then run again.
  echo.
  pause
  exit /b 1
)

set "STAMP=%DATE:~0,4%%DATE:~5,2%%DATE:~8,2%-%TIME:~0,2%%TIME:~3,2%%TIME:~6,2%"
set "STAMP=%STAMP: =0%"
set "BACKUP=%HERE%\uninstall-backup-%STAMP%"

echo.
echo  [1/3] Moving your data (chats, personas, memories) to backup ...
if exist "!PLUG!\ParaAIChat.data" (
  mkdir "!BACKUP!" 2>nul
  robocopy "!PLUG!\ParaAIChat.data" "!BACKUP!\ParaAIChat.data" /E /MOVE /NFL /NDL /NJH /NJS >nul
  if errorlevel 8 (
    echo  [X] Could not move the data folder. Close the game and try again.
    echo      Nothing was deleted.
    echo.
    pause
    exit /b 1
  )
  echo        data  ^-^> !BACKUP!\ParaAIChat.data
) else (
  echo        no data folder, nothing to move
)

echo  [2/3] Moving config ...
if exist "!GAMEDIR!\BepInEx\config\paralives.aichat.cfg" (
  mkdir "!BACKUP!" 2>nul
  move /y "!GAMEDIR!\BepInEx\config\paralives.aichat.cfg" "!BACKUP!\paralives.aichat.cfg" >nul
  echo        config ^-^> !BACKUP!
) else (
  echo        no config file
)

echo  [3/3] Removing plugin files ...
if exist "!PLUG!\ParaAIChat.dll" del /f /q "!PLUG!\ParaAIChat.dll"
del /f /q "!PLUG!\ParaAIChat.dll.bak-*" 2>nul
del /f /q "!PLUG!\CSCore.dll" 2>nul
echo        dll removed

echo.
if exist "!BACKUP!" (
  echo  Done. Your data is safe here:
  echo    !BACKUP!
) else (
  echo  Done. Nothing to back up.
)
echo  To install again, run install.bat.
echo.
pause
exit /b 0
