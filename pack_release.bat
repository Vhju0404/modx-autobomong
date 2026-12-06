@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo === [1/3] Dong goi ban sach v2.5.0 (KHONG kem data/, key, log, pdb) ===
set STAGE=release\ModX_HTeam_AutoBoMong_v250
set ZIP=release\ModX_HTeam_AutoBoMong_v250_Public.zip
if exist "%STAGE%" rmdir /s /q "%STAGE%"
if exist "%ZIP%" del /f /q "%ZIP%"
mkdir "%STAGE%"
mkdir "%STAGE%\game"

copy /Y "ModX_HTeam_AutoBoMong.exe" "%STAGE%\" >nul
copy /Y "README.md" "%STAGE%\" >nul
copy /Y "HDSD.md" "%STAGE%\" >nul
copy /Y "game\NroClient250.exe" "%STAGE%\game\" >nul
copy /Y "game\nro-swarm.exe" "%STAGE%\game\" >nul
if exist "game\assets" xcopy /E /I /Y /Q "game\assets" "%STAGE%\game\assets" >nul

if exist "%STAGE%\data" rmdir /s /q "%STAGE%\data"
del /f /q "%STAGE%\game\*.log" 2>nul
del /f /q "%STAGE%\game\*.pdb" 2>nul

echo === [2/3] Nen file ZIP phat hanh ===
powershell -NoProfile -Command "Compress-Archive -Path '%STAGE%\*' -DestinationPath '%ZIP%' -Force"
if errorlevel 1 exit /b 1

echo === [3/3] XONG! File share sach 100%% tai: %ZIP% ===
