#!/bin/bash
# Сборка Debug + самопроверка интерфейса со скриншотами.
# bash tools/selftest.sh <папка результата> [dark|light] [size=1100x700] [файл.scheduler] [--lang=uk|en]
cd /d/myprojects/Schedule_creator
"/c/Program Files/dotnet/dotnet.exe" build src/ScheduleCreator.App -nologo -v q 2>&1 | grep -E 'error' | sed 's/\[D:.*//' | sort -u | head -30
OUT=$1; shift
timeout 400 src/ScheduleCreator.App/bin/Debug/net10.0-windows/Scheduler.exe --selftest "$OUT" "$@"
grep -E "FAIL|Exception|   at |ПРОЙДЕНЫ|ЕСТЬ ОШИБКИ" "$OUT/log.txt" | cut -c1-600
