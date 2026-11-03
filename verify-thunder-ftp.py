"""Optional FTP integration check using the mature pyftpdlib server.
Install test dependency: python -m pip install --target obj/verify-deps pyftpdlib==2.2.0
Run: python verify-thunder-ftp.py [path-to-SimpleDownloader.Backend.exe]
"""
import hashlib
import importlib.util
import logging
import pathlib
import sys
import tempfile
import threading

ROOT = pathlib.Path(__file__).resolve().parent
sys.path.insert(0, str(ROOT / 'obj/verify-deps'))
from pyftpdlib.authorizers import DummyAuthorizer
from pyftpdlib.handlers import FTPHandler
from pyftpdlib.servers import FTPServer

spec = importlib.util.spec_from_file_location('thunder_checks', ROOT / 'verify-thunder-bt.py')
checks = importlib.util.module_from_spec(spec)
spec.loader.exec_module(checks)
logging.getLogger('pyftpdlib').setLevel(logging.ERROR)
with tempfile.TemporaryDirectory(prefix='thunder-ftp-') as temp:
    directory = pathlib.Path(temp)
    seed = directory / 'seed'
    seed.mkdir()
    payload = bytes(range(256)) * 8192
    (seed / 'payload.bin').write_bytes(payload)
    authorizer = DummyAuthorizer()
    authorizer.add_anonymous(str(seed))
    handler = type('FixtureHandler', (FTPHandler,), {'authorizer': authorizer})
    server = FTPServer(('127.0.0.1', 0), handler)
    threading.Thread(target=server.serve_forever, kwargs={'timeout': .1, 'handle_exit': False}, daemon=True).start()
    try:
        target = directory / 'download'
        result = checks.worker(f'ftp://127.0.0.1:{server.socket.getsockname()[1]}/payload.bin', target)
        assert hashlib.sha256((target / 'payload.bin').read_bytes()).digest() == hashlib.sha256(payload).digest()
        assert result['P2PBytes'] == 0 and result['OtherBytes'] > 0
        print('PASS: native SDK FTP download and SHA-256')
    finally:
        server.close_all()
