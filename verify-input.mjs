import { spawn } from 'node:child_process';
import { mkdtemp, readFile } from 'node:fs/promises';
import { tmpdir } from 'node:os';
import { join } from 'node:path';

const directory = await mkdtemp(join(tmpdir(), 'aria-input-test-'));
const child = spawn(join(import.meta.dirname, 'engine', 'aria2c.exe'), ['--no-conf', `--dir=${directory}`, '--input-file=-', '--console-log-level=error'], { stdio: ['pipe', 'ignore', 'inherit'] });
child.stdin.end('http://127.0.0.1:18766/file\n header=Authorization: Bearer test-token\n out=sample.txt\n');
const code = await new Promise(resolve => child.on('exit', resolve));
if (code !== 0 || await readFile(join(directory, 'sample.txt'), 'utf8') !== 'verified') throw new Error('Download failed');
console.log('Input and downloaded file verified');
