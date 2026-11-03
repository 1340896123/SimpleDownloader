"""Windows integration check: native SDK downloads a local BEP 3 torrent, stops, resumes, and verifies SHA-256.
Run after building: python verify-thunder-bt.py [path-to-SimpleDownloader.Backend.exe]
"""
import ctypes
import hashlib
import http.server
import json
import pathlib
import queue
import socket
import struct
import subprocess
import sys
import tempfile
import threading
import time
import uuid

ROOT = pathlib.Path(__file__).resolve().parent
EXE = pathlib.Path(sys.argv[1]) if len(sys.argv) > 1 else ROOT / 'bin/qt/SimpleDownloader.Backend.exe'
kernel = ctypes.WinDLL('kernel32', use_last_error=True)
kernel.CreateEventW.argtypes = [ctypes.c_void_p, ctypes.c_bool, ctypes.c_bool, ctypes.c_wchar_p]
kernel.CreateEventW.restype = ctypes.c_void_p
kernel.SetEvent.argtypes = kernel.CloseHandle.argtypes = [ctypes.c_void_p]


def encode(value):
    if isinstance(value, int): return b'i' + str(value).encode() + b'e'
    if isinstance(value, bytes): return str(len(value)).encode() + b':' + value
    if isinstance(value, list): return b'l' + b''.join(map(encode, value)) + b'e'
    return b'd' + b''.join(encode(k) + encode(value[k]) for k in sorted(value)) + b'e'


def free_port():
    with socket.socket() as sock:
        sock.bind(('127.0.0.1', 0))
        return sock.getsockname()[1]


def worker(source, directory, cancel_after_data=False, timeout=90, file_name='', proxy_url='', proxy_token=''):
    name = 'Local\\SimpleDownloader-Test-' + uuid.uuid4().hex
    event = kernel.CreateEventW(None, True, False, name)
    assert event, ctypes.get_last_error()
    process = subprocess.Popen([str(EXE), '--thunder-worker'], stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding='utf-8')
    process.stdin.write(json.dumps({'Source': str(source), 'Directory': str(directory), 'CancelEvent': name,
                                    'FileName': file_name, 'ProxyUrl': proxy_url, 'ProxyToken': proxy_token}) + '\n')
    process.stdin.close()
    updates = queue.Queue()

    def read():
        for line in process.stdout: updates.put(json.loads(line))
        updates.put(None)

    threading.Thread(target=read, daemon=True).start()
    cancelled = False
    completed = False
    last = {}
    deadline = time.monotonic() + timeout
    try:
        while time.monotonic() < deadline:
            try: update = updates.get(timeout=1)
            except queue.Empty: continue
            if update is None: break
            last = update
            if update['Downloaded'] > 0:
                print('bytes', update['Downloaded'], 'P2P', update['P2PBytes'], 'complete', update['Completed'], flush=True)
                if cancel_after_data and not cancelled:
                    kernel.SetEvent(event)
                    cancelled = True
            completed |= update['Completed']
        else: raise AssertionError(f'Worker timed out: {last}')
        process.wait(timeout=15)
        error = process.stderr.read()
        assert process.returncode == (2 if cancelled else 0), (process.returncode, error, last)
        assert cancelled or completed, (error, last)
        return last
    finally:
        if process.poll() is None:
            kernel.SetEvent(event)
            try: process.wait(timeout=12)
            except subprocess.TimeoutExpired: process.kill(); process.wait()
        kernel.CloseHandle(event)


def test_bt(multifile=False):
    with tempfile.TemporaryDirectory(prefix='simple-thunder-bt-') as temp:
        folder = pathlib.Path(temp)
        seed = folder / 'seed'
        seed.mkdir()
        target = folder / 'download'
        target.mkdir()
        payload = b''.join(hashlib.sha256(struct.pack('<I', n)).digest() for n in range(16384))
        if multifile:
            (seed / 'bundle/sub').mkdir(parents=True)
            (seed / 'bundle/first.bin').write_bytes(payload[:len(payload) // 2])
            (seed / 'bundle/sub/second.bin').write_bytes(payload[len(payload) // 2:])
        else:
            (seed / 'payload.bin').write_bytes(payload)
        peer_port = free_port()

        class Tracker(http.server.BaseHTTPRequestHandler):
            def do_GET(self):
                response = encode({b'interval': 1, b'min interval': 1, b'complete': 1, b'incomplete': 0,
                                   b'peers': socket.inet_aton('127.0.0.1') + struct.pack('>H', peer_port)})
                self.send_response(200)
                self.send_header('Content-Length', str(len(response)))
                self.end_headers()
                self.wfile.write(response)

            def log_message(self, *args): pass

        tracker = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Tracker)
        threading.Thread(target=tracker.serve_forever, daemon=True).start()
        piece_size = 32768
        info = {b'name': b'payload.bin', b'length': len(payload), b'piece length': piece_size,
                b'pieces': b''.join(hashlib.sha1(payload[i:i + piece_size]).digest() for i in range(0, len(payload), piece_size))}
        if multifile:
            del info[b'length']
            info[b'name'] = b'bundle'
            info[b'files'] = [{b'length': len(payload) // 2, b'path': [b'first.bin']},
                              {b'length': len(payload) // 2, b'path': [b'sub', b'second.bin']}]
        torrent = folder / 'fixture.torrent'
        torrent.write_bytes(encode({b'announce': f'http://127.0.0.1:{tracker.server_port}/announce'.encode(), b'info': info}))
        seeder = subprocess.Popen([str(ROOT / 'engine/aria2c.exe'), '--no-conf', '--enable-dht=false', '--enable-dht6=false',
                                   '--enable-peer-exchange=false', '--bt-enable-lpd=false', '--bt-seed-unverified=true',
                                   '--seed-time=5', '--seed-ratio=0', '--max-upload-limit=64K', '--bt-tracker-interval=1',
                                   f'--listen-port={peer_port}', f'--dir={seed}', str(torrent)],
                                  stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL)
        try:
            worker(torrent, target, cancel_after_data=True)
            assert any(target.iterdir()), 'Stop deleted the partial files'
            completed = worker(torrent, target)
            assert completed['P2PBytes'] > 0, 'Native SDK did not report P2P receive bytes'
            assert completed['OtherBytes'] == 0, 'Local BT fixture should receive exclusively from its peer'
            if multifile:
                actual = (target / 'first.bin').read_bytes() + (target / 'sub/second.bin').read_bytes()
            else:
                actual = (target / 'payload.bin').read_bytes()
            assert hashlib.sha256(actual).digest() == hashlib.sha256(payload).digest(), 'Payload checksum mismatch'
            print('PASS: native BT, real P2P counters, cancellation, resume, completion, and SHA-256')
        finally:
            seeder.terminate()
            seeder.wait(timeout=10)
            tracker.shutdown()


if __name__ == '__main__':
    test_bt()
    test_bt(multifile=True)
