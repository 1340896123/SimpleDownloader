"""Integration checks for the published .NET service over standard JSON-RPC 2.0 stdio."""
import hashlib
import json
import pathlib
import queue
import subprocess
import sys
import tempfile
import threading
import time


class Backend:
    def __init__(self, executable, data):
        self.child = subprocess.Popen([str(executable), '--rpc', '--data-directory', str(data)],
                                      stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.PIPE,
                                      text=True, encoding='utf-8', creationflags=subprocess.CREATE_NO_WINDOW)
        self.responses = queue.Queue()
        self.next_id = 0
        threading.Thread(target=self.read, daemon=True).start()

    def read(self):
        for line in self.child.stdout:
            self.responses.put(json.loads(line))

    def call(self, method, params=(), error=False):
        self.next_id += 1
        message = {'jsonrpc': '2.0', 'id': self.next_id, 'method': method, 'params': list(params)}
        self.child.stdin.write(json.dumps(message) + '\n')
        self.child.stdin.flush()
        result = self.responses.get(timeout=30)
        assert result['jsonrpc'] == '2.0' and result['id'] == self.next_id, result
        if error:
            assert 'error' in result, result
            return result['error']
        assert 'error' not in result, result
        return result['result']

    def close(self):
        if self.child.poll() is None:
            self.child.stdin.close()
            self.child.wait(timeout=20)
        assert self.child.returncode == 0, self.child.stderr.read()


def wait_for(client, condition, seconds=90):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        state = client.call('downloads.list')
        if condition(state):
            return state
        time.sleep(.15)
    raise AssertionError(state)


def main():
    executable = pathlib.Path(sys.argv[1]).resolve()
    with tempfile.TemporaryDirectory(prefix='sd-rpc-check-') as temporary:
        root = pathlib.Path(temporary)
        fixture = subprocess.Popen([sys.executable, str(pathlib.Path(__file__).with_name('http_fixture.py'))],
                                   stdout=subprocess.PIPE, text=True, creationflags=subprocess.CREATE_NO_WINDOW)
        port = fixture.stdout.readline().strip()
        assert port.isdigit()
        client = Backend(executable, root / 'state')
        try:
            assert client.call('downloads.list')['items'] == []
            assert client.call('downloads.parallel', [2])['maxParallel'] == 2
            client.call('downloads.parallel', [9], error=True)
            client.call('downloads.add', [{'sources': ['invalid'], 'directory': str(root)}], error=True)
            sources = [f'http://127.0.0.1:{port}/{name}.bin' for name in ('first', 'second', 'third')]
            options = {'sources': sources, 'directory': str(root / 'files')}
            state = client.call('downloads.add', [options])
            assert (root / 'state' / 'proxy.json').is_file(), 'Isolated service wrote proxy settings outside its data directory'
            assert len(state['items']) == 3 and sum(x['status'] == 1 for x in state['items']) == 2
            client.call('downloads.add', [options], error=True)
            state = wait_for(client, lambda s: all(i['progress']['downloaded'] > 0 for i in s['items'][:2]))
            first = state['items'][0]['id']
            client.call('downloads.command', ['pause', first])
            state = wait_for(client, lambda s: s['items'][0]['status'] == 3 and s['items'][2]['status'] == 1)
            client.call('downloads.command', ['resume', first])
            state = wait_for(client, lambda s: all(x['status'] in (4, 5) for x in s['items']))
            assert all(x['status'] == 4 for x in state['items']), state
            expected = hashlib.sha256(bytes(range(256)) * 32768).digest()
            for item in state['items']:
                assert hashlib.sha256((root / 'files' / item['name']).read_bytes()).digest() == expected
                assert 'proxyToken' not in json.dumps(item)
            print('PASS: published JSON-RPC service, batch validation, concurrency, pause/resume, queue advancement, real SDK SHA-256', flush=True)
            # Leave an active transfer behind and close stdin, as the Qt window does.
            client.call('downloads.add', [{'sources': [f'http://127.0.0.1:{port}/shutdown.bin'], 'directory': str(root / 'files')}])
            wait_for(client, lambda s: s['items'][-1]['progress']['downloaded'] > 0)
            client.close()
            client = Backend(executable, root / 'state')
            state = client.call('downloads.list')
            assert state['maxParallel'] == 2 and state['items'][-1]['status'] == 3
            client.call('downloads.command', ['remove', state['items'][-1]['id']])
            client.call('downloads.command', ['clearCompleted'])
            assert client.call('downloads.list')['items'] == []
            assert (root / 'files' / 'first.bin').exists()
            print('PASS: EOF shutdown, paused restore, parallel setting persistence, record removal preserves files', flush=True)
        finally:
            client.close()
            fixture.terminate()
            fixture.wait(timeout=10)


if __name__ == '__main__':
    main()
