@echo off
setlocal
pushd "%~dp0" || exit /b 1

dotnet run --project "TableBuilder.csproj" -- --all "Tables" "..\planet miner\Assets\Resources\Config" %*
set "TABLE_BUILD_EXIT=%ERRORLEVEL%"

popd
exit /b %TABLE_BUILD_EXIT%
