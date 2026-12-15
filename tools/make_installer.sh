#!/usr/bin/env bash
# Собирает установщик в папку installer/: Scheduler-Setup-<версия>.exe и version.json для проверки обновлений.
# Установщик — это та же программа под другим именем: по имени файла она открывает окно установки.
set -e
cd "$(dirname "$0")/.."
DOTNET="/c/Program Files/dotnet/dotnet.exe"
VER=$(grep -o '<Version>[^<]*' src/ScheduleCreator.App/ScheduleCreator.App.csproj | cut -d'>' -f2)
"$DOTNET" publish src/ScheduleCreator.App -c Release -o publish -nologo -v q
mkdir -p installer
rm -f installer/Scheduler-Setup-*.exe
cp publish/Scheduler.exe "installer/Scheduler-Setup-$VER.exe"
# оба файла прикладываются к релизу v<версия>; адрес ленты — Setup/Updates.FeedUrl
REPO=${REPO:-"Bruh-SomeBody/Scheduler"}
URL_BASE=${URL_BASE:-"https://github.com/$REPO/releases/download/v$VER"}
SHA=$(sha256sum "installer/Scheduler-Setup-$VER.exe" | cut -c1-64)
cat > installer/version.json <<J
{
  "version": "$VER",
  "url": "$URL_BASE/Scheduler-Setup-$VER.exe",
  "sha256": "$SHA",
  "notes": ""
}
J
echo "Готово: installer/Scheduler-Setup-$VER.exe"
