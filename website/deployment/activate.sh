#!/bin/bash
# Run on ssh fwd only after the sdown DNS change has been authorized.
set -euo pipefail
main=/etc/caddy/Caddyfile
site=/etc/caddy/simpledownloader.Caddyfile
candidate=/etc/caddy/Caddyfile.simpledownloader-candidate
test -f /var/www/simpledownloader/current/latest.json
install -m 644 "$site.pending" "$site"
python3 - <<'PY'
from pathlib import Path
main=Path('/etc/caddy/Caddyfile').read_text()
line='import /etc/caddy/simpledownloader.Caddyfile'
if line not in main.splitlines():
    main=main.rstrip()+'\n\n'+line+'\n'
Path('/etc/caddy/Caddyfile.simpledownloader-candidate').write_text(main)
PY
caddy validate --adapter caddyfile --config "$candidate"
backup="$main.before-simpledownloader-$(date -u +%Y%m%dT%H%M%SZ)"
cp -p "$main" "$backup"
cp "$candidate" "$main"
if ! systemctl reload caddy; then
    cp -p "$backup" "$main"
    systemctl reload caddy
    echo 'Activation failed; previous Caddy configuration restored.' >&2
    exit 1
fi
echo "Activated sdown.123756.xyz. Previous configuration: $backup"
echo 'Wait for the public DNS record and automatic HTTPS certificate before enabling the Cloudflare proxy.'
