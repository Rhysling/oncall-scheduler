@echo off
rem Starts the OnCall API on http://localhost:5293 (the port the web dev server proxies to).
dotnet run --project "%~dp0src\OnCall.Api" --launch-profile http
