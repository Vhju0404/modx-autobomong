@echo off
chcp 65001 >nul
setlocal
cd /d "%~dp0"

echo === [1/4] Chay Unit Test Golang ===
go test -count=1 ./...
if errorlevel 1 exit /b 1

echo === [2/4] Build Client .NET 10 Win32 (game\NroClient250.exe) ===
pushd client
dotnet publish src\NroClientBase.csproj -c Release -r win-x64 --self-contained true -p:PublishAot=false -p:PublishSingleFile=true -p:PublishTrimmed=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -p:DebugSymbols=false "-p:PathMap=%CD%=/src" -o dist -v minimal
if errorlevel 1 (popd & exit /b 1)
copy /Y "dist\NroClient250.exe" "..\game\NroClient250.exe" >nul
popd

echo === [3/4] Build Rust Multi-Session Daemon (game\nro-swarm.exe) ===
pushd swarm-rs
set RUSTFLAGS=--remap-path-prefix=%USERPROFILE%=/u --remap-path-prefix=%CD%=/src
cargo test
if errorlevel 1 (popd & exit /b 1)
cargo build --release
if errorlevel 1 (popd & exit /b 1)
copy /Y "target\release\nro-swarm.exe" "..\game\nro-swarm.exe" >nul
popd

echo === [4/4] Build ModX_HTeam_AutoBoMong.exe ===
go build -trimpath -ldflags "-w -s -H windowsgui" -o ModX_HTeam_AutoBoMong.exe .
if errorlevel 1 exit /b 1

echo === HOAN TAT! Mo ModX_HTeam_AutoBoMong.exe de su dung ===
