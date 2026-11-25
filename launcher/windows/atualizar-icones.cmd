@echo off
rem Faz o Windows redesenhar os icones (o cache guarda o icone antigo do launcher).
ie4uinit.exe -show
ie4uinit.exe -ClearIconCache 2>nul
echo Icones atualizados. Se ainda aparecer o antigo, reinicie o PC.
pause
