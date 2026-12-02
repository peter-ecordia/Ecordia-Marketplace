@echo off
rem Starts Ecordia Assess for development:
rem   the portal (assessors, centres, platform) on http://localhost:5290, in its own window; it also runs the jobs
rem   the partner API on http://localhost:5280 (reference at /docs, practice e-portfolio at /dev/portfolio)
rem First time: run update-db.ps1. Sign-in links are written to the dev-emails folder. Stripe is simulated.
cd /d "%~dp0"
for %%P in (EcordiaAssess.Api.exe EcordiaAssess.Portal.exe) do (
  tasklist /FI "IMAGENAME eq %%P" 2>nul | find /I "%%P" >nul
  if not errorlevel 1 (
    echo Stopping %%P that is already running...
    taskkill /IM %%P /F >nul 2>&1
  )
)
timeout /t 2 /nobreak >nul
echo Starting the portal on http://localhost:5290 in a new window...
start "Ecordia Assess portal" cmd /c dotnet run --project src\EcordiaAssess.Portal --launch-profile http
echo Starting the partner API on http://localhost:5280 ...
dotnet run --project src\EcordiaAssess.Api --launch-profile http
pause
