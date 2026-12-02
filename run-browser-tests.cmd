@echo off
rem Runs the browser tests (tests\e2e) against a development copy started with start-dev.cmd.
cd /d "%~dp0tests\e2e"
if not exist node_modules call npm install
call npx playwright test %*
