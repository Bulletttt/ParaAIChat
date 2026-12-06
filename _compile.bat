@echo off
chcp 936 >nul
setlocal enabledelayedexpansion
set GAME=G:\SteamLibrary\steamapps\common\Paralives
set CSC=C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe
set MANAGED=%GAME%\Paralives_Data\Managed
set LOG=E:\paralives-mod\build.log

set REFS=/r:"%MANAGED%\Paralives.dll" /r:"%GAME%\BepInEx\core\BepInEx.dll"
set REFS=!REFS! /r:"%GAME%\BepInEx\core\0Harmony.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.CoreModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.IMGUIModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.TextRenderingModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.InputLegacyModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.UnityWebRequestModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.ScreenCaptureModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.ImageConversionModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.UnityWebRequestAudioModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.AudioModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.VideoModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.AnimationModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.PhysicsModule.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.UnityWebRequestTextureModule.dll"
set REFS=!REFS! /r:"%MANAGED%\Newtonsoft.Json.dll"
set REFS=!REFS! /r:"%MANAGED%\netstandard.dll"
set REFS=!REFS! /r:"%MANAGED%\System.Runtime.dll"
set REFS=!REFS! /r:"%MANAGED%\mscorlib.dll"
set REFS=!REFS! /r:"%MANAGED%\System.dll"
set REFS=!REFS! /r:"%MANAGED%\System.Core.dll"
set REFS=!REFS! /r:"%MANAGED%\System.Numerics.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.UI.dll"
set REFS=!REFS! /r:"%MANAGED%\UnityEngine.UIModule.dll"
set REFS=!REFS! /r:"%MANAGED%\System.Drawing.dll"
set REFS=!REFS! /r:"E:\paralives-mod\CSCore.dll"

"%CSC%" /nologo /noconfig /target:library /optimize+ /nostdlib+ /out:"E:\paralives-mod\ParaAIChat.dll" "E:\paralives-mod\*.cs" !REFS! > "%LOG%" 2>&1
if errorlevel 1 (
  type "%LOG%"
  exit /b 1
)
echo BUILD OK
