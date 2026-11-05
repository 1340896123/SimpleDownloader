"""Real SDK/RPC speed regression. Usage: python checks/speed_checks.py <backend.exe>"""
import collections
import hashlib
import http.server
import pathlib
import sys
import tempfile
import threading
import time

from rpc_checks import Backend, wait_for


PAYLOAD = bytes(range(256)) * 32768


class Handler(http.server.BaseHTTPRequestHandler):
    def handle(self):
        try:
            super().handle()
        except (ConnectionError, OSError):
            pass  # The SDK also opens probe connections that it immediately closes.

    def do_GET(self):
        start, end = 0, len(PAYLOAD) - 1
        value = self.headers.get('Range')
        if value:
            first, last = value.removeprefix('bytes=').split('-', 1)
            start, end = int(first), min(int(last) if last else end, end)
            self.send_response(206)
            self.send_header('Content-Range', f'bytes {start}-{end}/{len(PAYLOAD)}')
        else:
            self.send_response(200)
        self.send_header('Content-Length', str(end - start + 1))
        self.send_header('Accept-Ranges', 'bytes')
        self.end_headers()
        try:
            for offset in range(start, end + 1, 16384):
                self.server.flow.wait()
                # Bound aggregate throughput, including the SDK's parallel ranges,
                # so every machine has time to observe several native updates.
                with self.server.throttle:
                    self.wfile.write(PAYLOAD[offset:min(offset + 16384, end + 1)])
                    time.sleep(.02)
        except (ConnectionError, OSError):
            pass

    def log_message(self, *args):
        pass


def assert_stopped(item):
    progress = item['progress']
    assert progress['speed'] == progress['p2PSpeed'] == 0, item


def main():
    executable = pathlib.Path(sys.argv[1]).resolve()
    server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Handler)
    server.flow = threading.Event()
    server.flow.set()
    server.throttle = threading.Lock()
    threading.Thread(target=server.serve_forever, daemon=True).start()
    try:
        with tempfile.TemporaryDirectory(prefix='sd-speed-check-') as temporary:
            root = pathlib.Path(temporary)
            client = Backend(executable, root / 'state')
            trace = collections.deque(maxlen=25)
            started = time.monotonic()

            def read():
                item = client.call('downloads.list')['items'][0]
                progress = item['progress']
                trace.append((round(time.monotonic() - started, 2), item['status'],
                              progress['downloaded'], progress['speed'], progress['p2PSpeed']))
                assert item['status'] != 5, (item['error'], list(trace))
                return item

            try:
                client.call('downloads.add', [{'sources': [f'http://127.0.0.1:{server.server_port}/speed.bin'],
                                               'directory': str(root / 'files')}])
                state = wait_for(client, lambda s: s['items'][0]['progress']['speed'] > 0)
                previous = initial = state['items'][0]['progress']['downloaded']
                duplicates = 0
                deadline = time.monotonic() + 3
                while time.monotonic() < deadline:
                    item = read()
                    assert item['status'] == 1, ('Transfer ended before speed observation', list(trace))
                    progress = item['progress']
                    assert progress['speed'] > 0, ('Zero-speed flash during ongoing transfer', list(trace))
                    assert progress['p2PSpeed'] == 0, ('HTTP source counted as P2P', list(trace))
                    duplicates += progress['downloaded'] == previous
                    previous = progress['downloaded']
                    time.sleep(.15)
                assert duplicates > 0 and previous > initial, ('No batched progress observed', list(trace))
                print('PASS: real SDK/RPC batched counters keep a positive speed between updates', flush=True)

                # Stop only source data, leaving the download in Running state.
                # Allow socket buffers/native counters to drain before timing the stall.
                server.flow.clear()
                unchanged = time.monotonic()
                deadline = unchanged + 15
                while True:
                    item = read()
                    assert item['status'] == 1, ('Source stall changed task status', list(trace))
                    progress = item['progress']
                    now = time.monotonic()
                    if progress['downloaded'] != previous:
                        previous = progress['downloaded']
                        unchanged = now
                    if now - unchanged >= 3.5 and progress['speed'] == 0:
                        assert_stopped(item)
                        break
                    assert now < deadline, ('Source stall retained stale speed', list(trace))
                    time.sleep(.15)
                server.flow.set()
                wait_for(client, lambda s: s['items'][0]['progress']['downloaded'] > previous
                         and s['items'][0]['progress']['speed'] > 0)
                print('PASS: real source stall decays to zero and resumed traffic restores speed', flush=True)

                paused = client.call('downloads.command', ['pause', item['id']])['items'][0]
                assert_stopped(paused)
                wait_for(client, lambda s: s['items'][0]['status'] == 3)
                client.close()
                client = Backend(executable, root / 'state')
                restored = read()
                assert restored['status'] == 3, restored
                assert_stopped(restored)
                resumed = client.call('downloads.command', ['resume', restored['id']])['items'][0]
                assert_stopped(resumed)
                wait_for(client, lambda s: s['items'][0]['progress']['speed'] > 0)
                completed = wait_for(client, lambda s: s['items'][0]['status'] in (4, 5))['items'][0]
                assert completed['status'] == 4, completed
                assert_stopped(completed)
                assert hashlib.sha256((root / 'files' / 'speed.bin').read_bytes()).digest() == hashlib.sha256(PAYLOAD).digest()
                print('PASS: pause, paused restart, resume, completion clear speed; resumed file SHA-256 matches', flush=True)
            finally:
                server.flow.set()
                client.close()
    finally:
        server.flow.set()
        server.shutdown()
        server.server_close()


if __name__ == '__main__':
    main()
