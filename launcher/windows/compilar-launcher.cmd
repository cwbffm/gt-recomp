@echo off
rem Compila e instala o launcher GT Recomp sem alterar a politica de scripts do Windows.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0compilar-launcher.ps1"
