@echo off
rem UTF-8 encoding: keep this line so the Chinese messages below display correctly
chcp 65001 >nul
setlocal
rem ============================================================
rem  把 BIM 作業批改系統安裝到 Revit 2026（.NET 8 版本）
rem  只裝給目前登入的使用者（%APPDATA%），不需要系統管理員權限
rem  使用前：先在 Visual Studio 建置 RevitGradingTool（Debug）
rem  移除：刪掉 %APPDATA%\Autodesk\Revit\Addins\2026\RevitGradingTool.addin
rem ============================================================
set "DLL=%~dp0RevitGradingTool\bin\Debug\net8.0-windows\RevitGradingTool.dll"
set "SRC=%~dp0RevitGradingTool\RevitGradingTool.addin"
set "DEST=%APPDATA%\Autodesk\Revit\Addins\2026"
set "OUT=%DEST%\RevitGradingTool.addin"

if exist "%DLL%" goto dll_ok
echo [錯誤] 找不到 RevitGradingTool.dll：
echo        "%DLL%"
echo        請先在 Visual Studio 建置 RevitGradingTool 專案（Debug，會同時編出 2024 和 2026 兩個版本），再執行一次。
pause
exit /b 1
:dll_ok

if not exist "%DEST%" mkdir "%DEST%"

rem 用範本產生 .addin，把 Assembly 換成這台電腦上 DLL 的實際路徑（UTF-8 存檔，路徑有中文也沒問題）
powershell -NoProfile -Command "$t = Get-Content -Raw -Encoding UTF8 -LiteralPath $env:SRC; $t = [regex]::Replace($t, '<Assembly>.*?</Assembly>', [Text.RegularExpressions.MatchEvaluator]{ param($m) '<Assembly>' + $env:DLL + '</Assembly>' }); [IO.File]::WriteAllText($env:OUT, $t, (New-Object Text.UTF8Encoding $true))"
if errorlevel 1 goto write_fail
if not exist "%OUT%" goto write_fail

echo.
echo 安裝完成！
echo   .addin：%OUT%
echo   DLL   ：%DLL%
echo.

if exist "%ProgramData%\Autodesk\Revit\Addins\2026\RevitGradingTool.addin" (
    echo [提醒] C:\ProgramData\Autodesk\Revit\Addins\2026 裡也有一份 RevitGradingTool.addin，
    echo        兩份都在會載入兩次，請手動刪掉 ProgramData 那一份。
    echo.
)

tasklist /FI "IMAGENAME eq Revit.exe" 2>nul | find /I "Revit.exe" >nul
if not errorlevel 1 echo [提醒] Revit 正在執行：請關掉 Revit 再重新開啟，才會載入外掛。

echo 開啟 Revit 2026 後，上方會出現「BIM 批改」分頁。
echo 第一次開啟如果跳出「安全性 - 未簽署的增益集」，請選「永遠載入」。
echo.
pause
exit /b 0

:write_fail
echo [錯誤] 無法寫入 "%OUT%"
pause
exit /b 1
