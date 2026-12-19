@echo off
setlocal
powershell.exe -NoProfile -Command "if ((Get-ItemProperty HKLM:\SYSTEM\CurrentControlSet\Control).ContainerType -ne 4 -or !(Test-Path C:\Users\WDAGUtilityAccount)) { exit 1 }"
if errorlevel 1 exit /b 2
mkdir C:\RouteLab || exit /b 3
cd /d C:\RouteLab
copy C:\RouteInput\* . >NUL
copy sing-box.exe upstream.exe >NUL
copy selected-udp.exe control-udp.exe >NUL
copy %SystemRoot%\System32\curl.exe selected.exe >NUL
copy selected.exe control.exe >NUL
for /f %%i in ('powershell.exe -NoProfile -Command "([Net.Dns]::GetHostAddresses('stun.cloudflare.com') | Where-Object AddressFamily -eq InterNetwork | Select-Object -First 1).IPAddressToString"') do set "stun=%%i"
if not defined stun exit /b 4
echo STUN %stun%
sing-box.exe check -c off.json || exit /b 5
sing-box.exe check -c on.json || exit /b 6
start "" /b upstream.exe run -c upstream.json > C:\Evidence\upstream.log 2>&1
call :pair baseline
guard.exe lock C:\RouteLab\selected.exe C:\RouteLab\selected-udp.exe || exit /b 7
call :trial off || exit /b 8
call :trial on || exit /b 9
guard.exe recover || exit /b 10
call :pair recovered
exit /b 0

:trial
start "" /b sing-box.exe run -c %1.json > C:\Evidence\%1.log 2>&1
powershell.exe -NoProfile -Command "Start-Sleep 4; Get-NetAdapter | Format-Table Name,Status; Find-NetRoute -RemoteIPAddress 1.1.1.1 | Format-Table InterfaceAlias,DestinationPrefix"
start "" /b guard.exe lease C:\RouteLab\selected.exe C:\RouteLab\selected-udp.exe > C:\Evidence\%1-lease.log 2>&1
powershell.exe -NoProfile -Command "Start-Sleep 2"
findstr /c:"Committed" C:\Evidence\%1-lease.log || exit /b 1
call :pair %1
powershell.exe -NoProfile -Command "$p=Get-Process sing-box; if($p.Path -ne 'C:\RouteLab\sing-box.exe'){exit 2}; $p | Stop-Process -Force; Start-Sleep 3"
if errorlevel 1 exit /b 2
call :pair %1-stopped
exit /b 0

:pair
echo ==== %1 ====
for %%n in (selected control) do (
 start "" /b %%n.exe --max-time 7 -sS -o NUL -w "%%{http_code} %%{local_ip}\n" https://1.1.1.1 > C:\Evidence\%1-%%n-tcp.txt 2>&1
 start "" /b %%n-udp.exe %stun% > C:\Evidence\%1-%%n-udp.txt 2>&1
)
powershell.exe -NoProfile -Command "Get-Process selected,control,selected-udp,control-udp -ErrorAction SilentlyContinue | Wait-Process -Timeout 12"
for %%n in (selected control) do (
 echo %%n
 type C:\Evidence\%1-%%n-tcp.txt
 type C:\Evidence\%1-%%n-udp.txt
)
exit /b 0
