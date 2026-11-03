#!/bin/bash
# Publish a validated static build without changing Caddy or historical packages.
set -euo pipefail
version=${1:?Usage: publish.sh VERSION ARCHIVE}
archive=${2:?Usage: publish.sh VERSION ARCHIVE}
[[ "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]
test -f "$archive"
root=/var/www/simpledownloader
test -L "$root/current"
release="$root/releases/$(date -u +%Y%m%dT%H%M%SZ)-$version"
test ! -e "$release"
install -d -m 755 "$release"
tar -xzf "$archive" -C "$release"
python3 - "$release" "$root/current" "$version" <<'PY'
import hashlib, json, pathlib, sys
release, current, version = pathlib.Path(sys.argv[1]), pathlib.Path(sys.argv[2]), sys.argv[3]
feed = json.loads((release/'latest.json').read_text())
name = 'SimpleDownloader-Setup-%s-win-x64.exe' % version
package = release/'downloads'/name
assert feed['version'] == version
assert feed['downloadUrl'] == 'https://sdown.123756.xyz/downloads/' + name
assert feed['sizeBytes'] == package.stat().st_size
assert feed['sha256'] == hashlib.sha256(package.read_bytes()).hexdigest()
assert ('v' + version) in (release/'index.html').read_text()
for previous in (current/'downloads').iterdir():
    candidate = release/'downloads'/previous.name
    if candidate.exists():
        assert candidate.read_bytes() == previous.read_bytes(), 'Historical download changed: ' + previous.name
print('PASS: release version, size, SHA-256 and immutable historical downloads')
PY
cp -an "$root/current/downloads/." "$release/downloads/"
find "$release" -type d -exec chmod 755 {} +
find "$release" -type f -exec chmod 644 {} +
previous=$(readlink "$root/current")
next="$root/current.next-$$"
ln -s "$release" "$next"
mv -Tf "$next" "$root/current"
echo "Published: $release"
echo "Previous: $previous"
