@echo off
rem Static runner for tests\smoke.ps1.
rem The PowerShell harness sets these environment variables, so no quoting has to survive
rem two shells:
rem   HUB_CLI   - executable
rem   HUB_ARGS  - already-quoted argument string
rem   HUB_OUT   - stdout file
rem   HUB_ERR   - stderr file
rem   HUB_CODE  - file that receives the exit code
rem
rem The redirect is written BEFORE echo on purpose: "echo 7> file" makes cmd redirect
rem handle 7, not stdout, and the code file silently stays empty.
"%HUB_CLI%" %HUB_ARGS% > "%HUB_OUT%" 2> "%HUB_ERR%"
set HUB_RC=%ERRORLEVEL%
> "%HUB_CODE%" echo %HUB_RC%
exit /b %HUB_RC%
