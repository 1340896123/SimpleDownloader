"""Throttled standard HTTP Range fixture for native parallel-download checks."""
import collections
import http.server
import json
import threading
import time

payload = bytes(range(256)) * 32768
active = collections.Counter()
maximum = 0
lock = threading.Lock()


class Handler(http.server.BaseHTTPRequestHandler):
    def handle(self):
        try:
            super().handle()
        except (ConnectionError, OSError):
            pass  # The native SDK may close parallel probe connections before sending a request.

    def do_GET(self):
        global maximum
        if self.path == '/metrics':
            with lock:
                body = json.dumps({'maximum': maximum, 'active': list(active)}).encode()
            self.send_response(200)
            self.send_header('Content-Length', str(len(body)))
            self.end_headers()
            self.wfile.write(body)
            return
        if self.path.startswith('/missing'):
            self.send_error(404)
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
        with lock:
            active[self.path] += 1
            maximum = max(maximum, len(active))
        try:
            for offset in range(start, end + 1, 16384):
                self.wfile.write(payload[offset:min(offset + 16384, end + 1)])
                time.sleep(.02)
        except (ConnectionError, OSError):
            pass
        finally:
            with lock:
                active[self.path] -= 1
                if not active[self.path]:
                    del active[self.path]

    def log_message(self, *args):
        pass


server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler)
print(server.server_port, flush=True)
server.serve_forever()
