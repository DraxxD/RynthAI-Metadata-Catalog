@echo off
rem Opdaterer RynthAI-metadatakataloget og aabner det i browseren.
rem Forudsaetning: .NET 10 SDK og git. Repos hentes/opdateres automatisk i .\repos\ hvis de ikke findes ved siden af.
cd /d "%~dp0"
dotnet run RynthKatalog.cs
if errorlevel 1 (
  echo.
  echo Noget gik galt - se fejlen ovenfor.
  pause
  exit /b 1
)
start "" "%~dp0index.html"
