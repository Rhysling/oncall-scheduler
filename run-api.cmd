@echo off
rem Starts the OnCall API on http://localhost:5293 (the port the web dev server proxies to).
rem UseAppHost=false runs it as "dotnet OnCall.Api.dll" instead of an unsigned OnCall.Api.exe that Smart App Control blocks.
dotnet run --project "%~dp0src\OnCall.Api" --launch-profile http -p:UseAppHost=false
