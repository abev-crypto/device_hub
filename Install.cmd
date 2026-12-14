@echo off
setlocal

where dotnet >nul 2>&1
if errorlevel 1 (
    echo The .NET 10 SDK is required to build Device Hub from source.
    goto failed
)

dotnet publish "%~dp0src\G600Studio.csproj" -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=none -o "%~dp0bin\SetupBuild"
if errorlevel 1 goto failed

copy /y "%~dp0bin\SetupBuild\G600Studio.exe" "%~dp0bin\DeviceHub-Setup.exe" >nul
if errorlevel 1 goto failed
if /i "%~1"=="--build-only" exit /b 0

start "" /wait "%~dp0bin\DeviceHub-Setup.exe"
if errorlevel 1 goto failed
exit /b 0

:failed
echo Device Hub setup failed.
if /i not "%~1"=="--build-only" pause
exit /b 1
