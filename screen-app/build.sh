#!/bin/sh
# בונה את LuachScreen.exe — קובץ אחד שכולל הכול — ושם אותו ב-screen/ שבמאגר (משם הוא מוגש להורדה מהאתר).
# גם ממק/לינוקס. צריך .NET SDK.
set -e
cd "$(dirname "$0")"
ROOT=..
# רשימת קבצי האתר שנארזים ב-EXE ומתעדכנים ממנו (site-files.json באתר)
FILES="index.html hayomyom.js rebbe-1.js rebbe-3.js rebbe-4.js rebbe-5.js rebbe-6.js sw.js manifest.webmanifest apple-touch-icon.png icon-512.png dates.html backgrounds.html remote.html ble.js raffle.js $(cd $ROOT && ls photos/*.jpg prizes/*.png | tr '\n' ' ')"
VERSION=$(grep -o 'luach-v[0-9]*' $ROOT/sw.js | head -1)
python3 - "$ROOT/site-files.json" "$VERSION" $FILES <<'PY'
import json, sys
out, ver, files = sys.argv[1], sys.argv[2], sys.argv[3:]
json.dump({"version": ver, "files": files}, open(out, "w"), ensure_ascii=False, indent=1)
PY
rm -rf bin obj && mkdir -p obj
( cd $ROOT && zip -q -X screen-app/obj/site.zip site-files.json $FILES )
dotnet build LuachScreen.csproj -c Release -nologo
rm -rf $ROOT/screen && mkdir -p $ROOT/screen
cp bin/Release/LuachScreen.exe $ROOT/screen/LuachScreen.exe
# version.json: התוכנה בודקת כאן אם יש גרסה חדשה (עדכון מדף הניהול)
APPVER=$(grep -o '<Version>[^<]*' LuachScreen.csproj | cut -d'>' -f2)
SHA=$(shasum -a 256 $ROOT/screen/LuachScreen.exe | cut -d' ' -f1)
printf '{"app":"%s","sha256":"%s","site":"%s"}\n' "$APPVER" "$SHA" "$VERSION" > $ROOT/screen/version.json
ls -l $ROOT/screen
echo "site $VERSION"
