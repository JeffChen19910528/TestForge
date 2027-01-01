#!/usr/bin/env bash
# Runtime acceptance of the packaged Linux application: install, scan, run the examples, report,
# restart, history, disk full, uninstall. Usage: smoke.sh <tar.gz> <source tree with example dependencies> <results.json>
set -uo pipefail
archive=$1 source=$2 results=$3
work=$(mktemp -d "/tmp/tf smoke 測試.XXXXXX")
export TESTFORGE_HOME="$work/data home"
pass=0 fail=0 entries=()
check() { # name, command...
  local name=$1; shift
  if "$@" >"$work/step.log" 2>&1; then status=Passed; pass=$((pass+1)); else status=Failed; fail=$((fail+1)); echo "---"; tail -20 "$work/step.log"; fi
  echo "$status  $name"
  entries+=("{\"name\":\"$name\",\"status\":\"$status\"}")
}
# expect <exit code> <command...>
expect() { local want=$1; shift; "$@"; local got=$?; [ "$got" = "$want" ] || { echo "exit $got, expected $want"; return 1; }; }

mkdir -p "$work/extract"
check "archive extracts" tar -xzf "$archive" -C "$work/extract"
app=$(echo "$work"/extract/*)
check "user install without root" bash "$app/install.sh" "$work/installed app"
tf="$work/installed app/testforge"
check "installed binary is a Linux ELF" bash -c 'file "$1" | grep -q "ELF 64-bit"' _ "$tf"
check "version is reported" bash -c '"$1" --version | grep -qx "$2"' _ "$tf" "$(basename "$archive" | cut -d- -f2)"
check "doctor finds the required tools" "$tf" doctor
check "data directory is private to the user" bash -c '[ "$(stat -c %a "$TESTFORGE_HOME")" = 700 ]'

# Each example is copied so the run sees paths with spaces and non-ASCII characters.
mkdir -p "$work/專案 copies"
for e in dotnet-xunit:1 python-pytest:1 js-vitest:1 ts-jest:0 playwright-web:0 api-service:0 mock-service:0; do
  name=${e%:*} code=${e#*:}
  cp -a "$source/examples/$name" "$work/專案 copies/$name"
  check "$name: scan and register" "$tf" project scan "$work/專案 copies/$name"
  check "$name: discover" "$tf" test discover "$name"
  check "$name: untrusted project is not run" expect 4 "$tf" test run "$name"
  check "$name: run exits $code" expect "$code" "$tf" test run "$name" --trust
done
id=$("$tf" history python-pytest | head -1 | cut -d' ' -f1)
for format in html json xml csv; do check "report $format" "$tf" report "$id" --format "$format" --output "$work/report.$format"; done
check "html report names the project" grep -q python-pytest "$work/report.html"

port=5612
"$tf" serve --port $port >"$work/server.log" 2>&1 & server=$!
ready() { for _ in $(seq 100); do curl -fs "http://localhost:$port/api/health" >/dev/null && return 0; sleep 0.1; done; return 1; }
check "API and dashboard start" ready
auth="Authorization: Bearer $("$tf" token)"
check "a request without the token is refused" bash -c '[ "$(curl -s -o /dev/null -w %{http_code} http://127.0.0.1:'$port'/api/projects)" = 401 ]'
check "the token is accepted" curl -fs -H "$auth" "http://localhost:$port/api/projects"
check "dashboard page is served" bash -c 'curl -fs http://localhost:'$port'/ | grep -q "<title>TestForge</title>"'
# Only root can act as a second user; without it this check is not recorded at all.
if [ "$(id -u)" = 0 ]; then
  check "another local user is refused" bash -c '[ "$(su nobody -s /bin/sh -c "curl -s -o /dev/null -w %{http_code} http://127.0.0.1:'$port'/api/projects")" = 403 ]'
fi
check "only loopback is listening" bash -c '! ss -ltnH "sport = :'$port'" 2>/dev/null | grep -vE "127\.0\.0\.1|\[::1\]"'
kill -TERM $server; wait $server
"$tf" serve --port $port >>"$work/server.log" 2>&1 & server=$!
check "server restarts" ready
check "history survives the restart" bash -c 'curl -fs -H "$3" "http://localhost:$1/api/executions" | grep -q "$2"' _ $port "$id" "$auth"
kill -TERM $server; wait $server

# SIGTERM on the CLI must not leave test processes behind.
mkdir -p "$work/long"
printf 'import os,time,unittest\nclass T(unittest.TestCase):\n    def test_long(self):\n        open("%s","w").write(str(os.getpid())); time.sleep(300)\n' "$work/pid" > "$work/long/test_long.py"
"$tf" project scan "$work/long" >/dev/null
"$tf" test run long --trust >"$work/long.log" 2>&1 & cli=$!
for _ in $(seq 200); do [ -s "$work/pid" ] && break; sleep 0.1; done
kill -TERM $cli; wait $cli; code=$?
check "terminating the CLI reports cancellation" test "$code" = 5
sleep 1
check "test process is gone after termination" bash -c '[ -s "$1" ] && ! kill -0 "$(cat "$1")" 2>/dev/null' _ "$work/pid"

printf 'name: smoke\nstages:\n  - name: build\n    jobs:\n      - name: hello\n        type: command\n        command: echo hi > out.txt\n        artifacts:\n          - { path: out.txt }\n' > "$work/smoke.yml"
check "pipeline is imported" "$tf" pipeline import python-pytest "$work/smoke.yml"
check "pipeline runs and produces an artifact" bash -c '"$1" pipeline run smoke | grep -q "artifact .* out.txt"' _ "$tf"

check "cleanup preview runs" "$tf" cleanup
check "backup" "$tf" backup "$work/backup.zip"

# A real full disk: a 24 MB file system that is then filled up.
if [ "$(id -u)" = 0 ]; then
  mkdir -p "$work/tiny"; mount -t tmpfs -o size=24m tmpfs "$work/tiny"
  (
    export TESTFORGE_HOME="$work/tiny/home"
    mkdir -p "$work/disk"; printf 'import unittest\nclass T(unittest.TestCase):\n    def test_a(self): pass\n' > "$work/disk/test_a.py"
    "$tf" project scan "$work/disk" >/dev/null
    check "low disk space blocks a run with an explanation" bash -c '"$1" test run disk --trust 2>&1 | grep -q "Not enough disk space"' _ "$tf"
    id2=$("$tf" history disk | head -1 | cut -d' ' -f1)
    dd if=/dev/zero of="$work/tiny/filler" bs=1M >/dev/null 2>&1
    check "report output on a full disk fails cleanly" bash -c 'out=$("$1" report "$2" --output "$3" 2>&1); code=$?; echo "$out"; [ $code = 3 ] && echo "$out" | grep -q "Not enough disk space" && [ ! -e "$3" ] && ! echo "$out" | grep -q "Unhandled"' _ "$tf" "$id2" "$work/tiny/report.html"
    check "database write on a full disk fails cleanly" bash -c 'mkdir -p "$2"; out=$("$1" project scan "$2" 2>&1); code=$?; echo "$out"; [ $code != 0 ] && [ $code -lt 128 ] && ! echo "$out" | grep -q "Unhandled"' _ "$tf" "$work/second"
    rm "$work/tiny/filler"
    check "the database is intact after the disk was full" "$tf" history disk
    echo "$pass $fail" > "$work/counts"; printf '%s\n' "${entries[@]}" > "$work/entries"
  )
  read -r pass fail < "$work/counts"; mapfile -t entries < "$work/entries"
  umount "$work/tiny"
fi

check "uninstall removes the application" bash -c 'bash "$1/uninstall.sh" "$1" && [ ! -e "$1" ]' _ "$work/installed app"
check "uninstall keeps the data" test -f "$TESTFORGE_HOME/testforge.db"

(IFS=,; echo "[${entries[*]}]") > "$results"
echo "$pass passed, $fail failed"
rm -rf "$work"
[ "$fail" = 0 ]
