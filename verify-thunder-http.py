"""Native SDK HTTP/HTTPS checks, including resume and thunder:// decoding.
Usage: python verify-thunder-http.py [path-to-SimpleDownloader.Backend.exe]
"""
import base64
import hashlib
import http.server
import importlib.util
import pathlib
import tempfile
import threading
import time
import urllib.request

ROOT = pathlib.Path(__file__).resolve().parent
spec = importlib.util.spec_from_file_location('thunder_checks', ROOT / 'verify-thunder-bt.py')
checks = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checks)
payload = bytes(range(256)) * 16384
throttle = threading.Lock()


class Handler(http.server.BaseHTTPRequestHandler):
    def handle(self):
        try: super().handle()
        except ConnectionError: pass

    def do_GET(self):
        if self.path.startswith('/redirect'):
            self.send_response(302)
            self.send_header('Location', '/file.bin')
            self.send_header('Content-Length', '0')
            self.end_headers()
            return
        start, end = 0, len(payload) - 1
        value = self.headers.get('Range')
        if value:
            first, last = value.removeprefix('bytes=').split('-', 1)
            start, end = int(first), min(int(last) if last else end, end)
            self.send_response(206)
            self.send_header('Content-Range', f'bytes {start}-{end}/{len(payload)}')
        else:
            self.send_response(200)
        self.send_header('Content-Length', str(end - start + 1))
        self.send_header('Accept-Ranges', 'bytes')
        self.end_headers()
        try:
            for offset in range(start, end + 1, 16384):
                with throttle:
                    self.wfile.write(payload[offset:min(offset + 16384, end + 1)])
                    time.sleep(.008)
        except (ConnectionError, OSError):
            pass

    def log_message(self, *args): pass


with tempfile.TemporaryDirectory(prefix='simple-thunder-http-') as temp:
    target = pathlib.Path(temp)
    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        url = f'http://127.0.0.1:{server.server_port}/redirect'
        checks.worker(url, target, cancel_after_data=True, file_name='custom.bin')
        result = checks.worker(url, target, file_name='custom.bin')
        assert hashlib.sha256((target / 'custom.bin').read_bytes()).digest() == hashlib.sha256(payload).digest()
        assert result['P2PBytes'] == 0 and result['OtherBytes'] > 0, result
        wrapped = 'thunder://' + base64.b64encode(('AA' + url + 'ZZ').encode()).decode()
        checks.worker(wrapped, target, file_name='wrapped.bin')
        assert (target / 'wrapped.bin').read_bytes() == payload
        print('PASS: HTTP redirect, custom filename, stop/resume, thunder://, source counters, and SHA-256')
    finally:
        server.shutdown()
    url = 'https://raw.githubusercontent.com/Krusen/BencodeNET/master/LICENSE.md'
    expected = urllib.request.urlopen(url, timeout=30).read()
    result = checks.worker(url, target, file_name='license.txt')
    assert (target / 'license.txt').read_bytes() == expected
    print('PASS: HTTPS native SDK download matches the reference bytes')
