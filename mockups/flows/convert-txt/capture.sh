#!/bin/zsh
# Recaptures every state of the Convert .txt to .hl7 dialog from the real app, running in the Windows VM in UTM.
# Needs the VM started and logged in. Shots land in ./shots; publish canvas.html with them.
set -e
cd "${0:A:h}"
UTMCTL=/Applications/UTM.app/Contents/MacOS/utmctl
VM=${PARRAT_VM:-Windows}
HOST=192.168.64.1      # the Mac's address on UTM's shared network
PORT=8765
STAGE=$(mktemp -d)
RUN=$(date +%s)

dotnet build capture/Capture.csproj -nologo -v q | tail -3
(cd capture/bin/Debug/net8.0-windows && zip -q -r "$STAGE/bundle.zip" win-x64)
zip -q -r "$STAGE/bundle.zip" samples

# The guest agent moves large files slowly, so the VM downloads the bundle over the host-only network instead.
(cd "$STAGE" && python3 -m http.server $PORT --bind $HOST >/dev/null 2>&1) &
SERVER=$!
trap 'kill $SERVER 2>/dev/null; rm -rf "$STAGE"' EXIT
sleep 1

$UTMCTL file push "$VM" 'C:\Windows\Temp\parrat-flow-run.ps1' < run-in-vm.ps1
$UTMCTL exec "$VM" --cmd powershell.exe -NoProfile -ExecutionPolicy Bypass -File 'C:\Windows\Temp\parrat-flow-run.ps1' -Url "http://$HOST:$PORT/bundle.zip" -RunId $RUN

# exec returns before the script finishes, and a status file from an earlier run may still be there.
for i in {1..120}; do
  out=$($UTMCTL file pull "$VM" 'C:\Windows\Temp\parrat-flow-status.txt' 2>/dev/null || true)
  [[ $out == run=$RUN$'\n'* ]] && break
  sleep 2
done
out=${out#*$'\n'}
print -r -- "$out"
[[ $out == shots=* ]] || exit 1

mkdir -p shots
for name in ${(s:,:)${${out%%$'\n'*}#shots=}}; do
  $UTMCTL file pull "$VM" "C:\\parrat-flow\\shots\\$name" > "shots/$name"
done
ls shots
