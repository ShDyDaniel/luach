@echo off
chcp 65001 >nul
rem ===== לוח הקומה — שומר מסך מלא (watchdog) =====
set "URL=https://shdydaniel.github.io/luach/"
set "DIR=C:\luach"
rem מצב מקומי מותקן? הלוח נפתח מהמחשב עצמו ועובד גם בלי אינטרנט
set "NETHOST=github.com"
set "NETPORT=443"
if exist "%DIR%\app\local\luach-local.js" (
  set "URL=http://localhost:8770/"
  set "NETHOST=127.0.0.1"
  set "NETPORT=8770"
)
rem תוכנת המסך המלא (LuachScreen) מותקנת? משתמשים בה במקום Chrome — היא לא יכולה לצאת ממסך מלא
set "SCREEN=%DIR%\app\screen\LuachScreen.exe"
set "PAUSED=%DIR%\screen-paused.flag"
rem הדלקה חדשה: אם התוכנה נסגרה עם סיסמה לפני הכיבוי — היא חוזרת עכשיו
if exist "%PAUSED%" del "%PAUSED%" >nul 2>&1
set "PROFILE=%DIR%\chrome-profile"
set "FLAGS=--kiosk --start-fullscreen --user-data-dir=%PROFILE% --no-first-run --no-default-browser-check --disable-infobars --disable-session-crashed-bubble --hide-crash-restore-bubble --disable-features=TranslateUI --autoplay-policy=no-user-gesture-required --overscroll-history-navigation=0 --noerrdialogs --disable-pinch --disable-component-update --check-for-update-interval=604800 --disable-background-timer-throttling --disable-renderer-backgrounding --disable-backgrounding-occluded-windows"

set "CHROME="
if exist "C:\Program Files\Google\Chrome\Application\chrome.exe" set "CHROME=C:\Program Files\Google\Chrome\Application\chrome.exe"
if not defined CHROME if exist "C:\Program Files (x86)\Google\Chrome\Application\chrome.exe" set "CHROME=C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
if not defined CHROME if exist "%LocalAppData%\Google\Chrome\Application\chrome.exe" set "CHROME=%LocalAppData%\Google\Chrome\Application\chrome.exe"
if not defined CHROME if exist "C:\Users\luach\AppData\Local\Google\Chrome\Application\chrome.exe" set "CHROME=C:\Users\luach\AppData\Local\Google\Chrome\Application\chrome.exe"

rem --- המתנה שהרשת תעלה (רימון חוסם ping! לכן בודקים HTTPS בפורט 443, עד ~60 שניות) ---
set /a NETTRY=0
:netwait
if exist "%DIR%\STOP.flag" goto end
set "NETOK=0"
for /f %%i in ('powershell -NoProfile -Command "$c=New-Object Net.Sockets.TcpClient;try{[void]$c.ConnectAsync('%NETHOST%',%NETPORT%).Wait(2500);if($c.Connected){'1'}else{'0'}}catch{'0'}finally{$c.Close()}"') do set "NETOK=%%i"
if "%NETOK%"=="1" goto netok
set /a NETTRY+=1
if %NETTRY% geq 20 goto netok
timeout /t 3 /nobreak >nul
goto netwait
:netok

timeout /t 4 /nobreak >nul

:loop
if exist "%DIR%\STOP.flag" goto end
if exist "%SCREEN%" goto screenapp
rem ALIVE = כמה תהליכי chrome עם חלון גלוי (0 = הקיוסק נעלם/קרס, גם אם נשאר תהליך רפאים)
set "ALIVE=1"
for /f %%i in ('powershell -NoProfile -Command "@(Get-Process chrome -ErrorAction SilentlyContinue ^| Where-Object {$_.MainWindowHandle -ne 0}).Count"') do set "ALIVE=%%i"
if not "%ALIVE%"=="0" goto wait
rem אין חלון קיוסק גלוי — לנקות שאריות ולפתוח מחדש
taskkill /f /im chrome.exe >nul 2>&1
timeout /t 1 /nobreak >nul
if exist "%PROFILE%\Default\Preferences" powershell -NoProfile -Command "$p='%PROFILE%\Default\Preferences'; (Get-Content -Raw $p) -replace '\"exit_type\":\"[^\"]*\"','\"exit_type\":\"Normal\"' -replace '\"exited_cleanly\":false','\"exited_cleanly\":true' | Set-Content -NoNewline $p" >nul 2>&1
if defined CHROME start "" "%CHROME%" %FLAGS% "%URL%"
if not defined CHROME start "" "%URL%"
:wait
timeout /t 12 /nobreak >nul
goto loop

:screenapp
rem נסגרה עם סיסמה? לא פותחים מחדש (עד ההדלקה הבאה, או פתיחה ידנית מהקיצור "לוח הקומה")
if exist "%PAUSED%" goto wait
rem התוכנה לא רצה (נסגרה/קרסה)? פותחים אותה שוב
tasklist /fi "imagename eq LuachScreen.exe" 2>nul | find /i "LuachScreen.exe" >nul
if errorlevel 1 start "" "%SCREEN%" "%URL%"
goto wait

:end
