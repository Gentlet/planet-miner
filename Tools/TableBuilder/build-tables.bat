@echo off
setlocal DisableDelayedExpansion
set "TABLE_BUILD_OPERATION=Table build"
if "%~1"=="--check" set "TABLE_BUILD_OPERATION=Table check"

pushd "%~dp0"
if errorlevel 1 (
    set "TABLE_BUILD_EXIT=1"
    goto report
)

dotnet run --project "TableBuilder.csproj" -- --all "Tables" "..\..\Assets\Resources\Config" %*
set "TABLE_BUILD_EXIT=%ERRORLEVEL%"
popd

:report
echo(
if "%TABLE_BUILD_EXIT%"=="0" (
    echo [OK] %TABLE_BUILD_OPERATION% succeeded.
) else (
    >&2 echo [FAILED] %TABLE_BUILD_OPERATION% failed ^(exit code %TABLE_BUILD_EXIT%^).
)

rem The Explorer shell command has a trailing space inside the outer quotes.
set "TABLE_BUILD_EXPLORER_COMMAND=%ComSpec% /c ""%~f0" ""
setlocal EnableDelayedExpansion
if /i "!cmdcmdline!"=="!TABLE_BUILD_EXPLORER_COMMAND!" pause
exit /b %TABLE_BUILD_EXIT%
