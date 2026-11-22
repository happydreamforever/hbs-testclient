#!/usr/bin/env python3
"""Incrementally load-test the real HBS HTTP login on an owned loopback fixture.

This script starts its own mongod and HTTP-only host and seeds synthetic users.
It never uses the configured or live game database. See docs/HTTP_LOGIN_LOAD.md.
"""
import argparse
import asyncio
import base64
import collections
import hashlib
import json
import os
from pathlib import Path
import resource
import socket
import subprocess
import sys
import tempfile
import time

TESTCLIENT = Path(__file__).resolve().parents[1]
SERVER = TESTCLIENT.parent / 'HBS_src'
PASSWORD = 'isolated-load-password'
DATABASE = 'hbs_test_http_isolated'


def free_ports(count):
    sockets = []
    try:
        for _ in range(count):
            sock = socket.socket()
            sock.bind(('127.0.0.1', 0))
            sockets.append(sock)
        return [sock.getsockname()[1] for sock in sockets]
    finally:
        for sock in sockets:
            sock.close()


def wait_for_listener(port, process, timeout=40):
    deadline = time.monotonic() + timeout
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise RuntimeError('fixture process exited with code ' + str(process.returncode))
        try:
            with socket.create_connection(('127.0.0.1', port), timeout=.2):
                return
        except OSError:
            time.sleep(.05)
    raise TimeoutError('fixture listener did not start: ' + str(port))


def percentile(values, fraction):
    if not values:
        return None
    values = sorted(values)
    return round(values[min(len(values) - 1, int((len(values) - 1) * fraction))], 1)


def source_ip(number):
    # Linux routes all of 127/8 to loopback, allowing distinct test addresses.
    if number < 1 or number >= 0x00ffffff:
        raise ValueError('not enough unique loopback addresses for these stages')
    return socket.inet_ntoa((0x7f000000 + number).to_bytes(4, 'big'))


def local_capacity_error(count, shared_source_ip=False):
    soft, _ = resource.getrlimit(resource.RLIMIT_NOFILE)
    if soft != resource.RLIM_INFINITY and count + 128 > soft:
        return f'{count} connections exceed the process file-descriptor limit {soft}'
    if shared_source_ip:
        try:
            low, high = map(int, Path('/proc/sys/net/ipv4/ip_local_port_range').read_text().split())
            if count > high - low + 1:
                return f'{count} connections exceed the single-IP ephemeral port range {low}-{high}'
        except (OSError, ValueError):
            pass
    # This conservative preflight is not a measured server capacity. It keeps
    # one local generator + server + MongoDB from exhausting the shared host.
    try:
        fields = Path('/proc/meminfo').read_text().splitlines()
        available = int(next(line for line in fields if line.startswith('MemAvailable:')).split()[1]) * 1024
        try:
            cgroup = next(line.split('::', 1)[1] for line in Path('/proc/self/cgroup').read_text().splitlines()
                          if line.startswith('0::'))
            group = Path('/sys/fs/cgroup') / cgroup.lstrip('/')
            maximum = (group / 'memory.max').read_text().strip()
            if maximum != 'max':
                available = min(available, max(0, int(maximum) - int((group / 'memory.current').read_text())))
        except (OSError, StopIteration, ValueError):
            pass
        estimate = count * 128 * 1024
        if estimate > available // 2:
            return (f'estimated connection memory {estimate // (1024 * 1024)} MiB '
                    f'exceeds half of available host memory {available // (1024 * 1024)} MiB')
    except (OSError, StopIteration, ValueError):
        pass
    return None


async def login_burst(api_port, count, address_offset, timeout, shared_source_ip=False):
    async def connect(index):
        try:
            reader, writer = await asyncio.wait_for(
                asyncio.open_connection('127.0.0.1', api_port,
                                        local_addr=(source_ip(1 if shared_source_ip else address_offset + index + 1), 0)), 20)
            return index, reader, writer, None
        except Exception as error:
            return index, None, None, type(error).__name__

    connection_start = time.monotonic()
    connections = await asyncio.gather(*(connect(index) for index in range(count)))
    connection_seconds = time.monotonic() - connection_start
    start = time.monotonic()
    sent_at = {}
    for index, reader, writer, error in connections:
        if writer is None:
            continue
        body = json.dumps({'username': f'loaduser{index:07}', 'password': PASSWORD},
                          separators=(',', ':')).encode()
        request = (b'POST /api/login HTTP/1.1\r\nHost: 127.0.0.1\r\n'
                   b'Content-Type: application/json\r\nConnection: close\r\nContent-Length: '
                   + str(len(body)).encode() + b'\r\n\r\n' + body)
        sent_at[index] = time.monotonic()
        writer.write(request)
    send_seconds = time.monotonic() - start

    async def receive(item):
        index, reader, writer, error = item
        if writer is None:
            return 'connect_' + error, None
        try:
            async def read_response():
                header = await reader.readuntil(b'\r\n\r\n')
                lines = header.decode('iso-8859-1').split('\r\n')
                status = int(lines[0].split(' ')[1])
                fields = dict(line.split(':', 1) for line in lines[1:] if ':' in line)
                length = int(next((v.strip() for k, v in fields.items()
                                   if k.lower() == 'content-length'), '0'))
                data = await reader.readexactly(length)
                if status != 200:
                    return 'http_' + str(status)
                body = json.loads(data)
                if (body.get('playerId') != 100000 + index
                        or body.get('username') != f'loaduser{index:07}'
                        or body.get('passToken') != 'test-token-' + str(index)):
                    return 'wrong_identity'
                return 'success'

            remaining = max(0, timeout - (time.monotonic() - sent_at[index]))
            outcome = await asyncio.wait_for(read_response(), timeout=remaining)
            elapsed = time.monotonic() - sent_at[index]
            return ('timeout' if elapsed > timeout else outcome), round(elapsed * 1000, 1)
        except Exception as error:
            name = 'timeout' if isinstance(error, asyncio.TimeoutError) else 'read_' + type(error).__name__
            return name, round((time.monotonic() - sent_at[index]) * 1000, 1)
        finally:
            writer.close()

    results = await asyncio.gather(*(receive(item) for item in connections))
    elapsed = time.monotonic() - start
    outcomes = collections.Counter(item[0] for item in results)
    successful = [item[1] for item in results if item[0] == 'success']
    return {
        'requested': count,
        'connected_before_burst': sum(item[3] is None for item in connections),
        'connect_seconds': round(connection_seconds, 3),
        'send_seconds': round(send_seconds, 3),
        'response_deadline_seconds': timeout,
        'wall_seconds': round(elapsed, 3),
        'outcomes': dict(outcomes),
        'success_p50_ms': percentile(successful, .50),
        'success_p95_ms': percentile(successful, .95),
        'success_p99_ms': percentile(successful, .99),
        'success_rps': round(len(successful) / elapsed, 2) if elapsed else 0,
    }


async def slow_connection_probe(api_port, count):
    async def connect(index):
        return await asyncio.open_connection('127.0.0.1', api_port,
                                             local_addr=(source_ip(0xc80001 + index), 0))
    clients = await asyncio.gather(*(connect(index) for index in range(count)))
    for _, writer in clients:
        writer.write(b'POST /api/login HTTP/1.1\r\nHost: test\r\nContent-Length: 80\r\n')
    await asyncio.sleep(1)
    try:
        return {'partial_connections': count,
                'normal_login': await login_burst(api_port, 1, 0x100000, 3)}
    finally:
        for _, writer in clients:
            writer.close()
        await asyncio.sleep(.2)


async def read_deadline_probe(api_port):
    reader, writer = await asyncio.open_connection('127.0.0.1', api_port,
                                                   local_addr=(source_ip(0xb00001), 0))
    writer.write(b'POST /api/login HTTP/1.1\r\nHost: test\r\n')
    start = time.monotonic()
    try:
        data = await asyncio.wait_for(reader.read(1), timeout=20)
        return {'outcome': 'closed' if not data else 'unexpected_response',
                'elapsed_seconds': round(time.monotonic() - start, 2)}
    except asyncio.TimeoutError:
        return {'outcome': 'timeout', 'elapsed_seconds': round(time.monotonic() - start, 2)}
    finally:
        writer.close()


def seed_accounts(mongosh, mongo_port, directory, first, last, password_hash, server_root):
    seed_file = directory / 'seed.js'
    seed_file.write_text('''const conn = new Mongo(%s);
const d = conn.getDB(%s);
const fs = require('fs');
const avatar = JSON.parse(fs.readFileSync(%s,'utf8'));
const home = JSON.parse(fs.readFileSync(%s,'utf8'));
const hash = %s;
for (let base=%d; base<%d; base+=100) {
  let users=[], players=[];
  for (let i=base; i<Math.min(base+100,%d); i++) {
    const id=100000+i, name='loaduser'+String(i).padStart(7,'0');
    let a=JSON.parse(JSON.stringify(avatar));
    a.PlayerID=id; a.PlayerName=name; a.UserToken='test-token-'+i;
    users.push({_id:NumberLong(id),PlayerId:NumberLong(id),Username:name,
      UsernameKey:name.toUpperCase(),PasswordHash:hash,PassToken:'test-token-'+i,
      PlayerProvisioningPending:false});
    players.push({_id:NumberLong(id),PlayerId:NumberLong(id),Avatar:a,Home:home});
  }
  d.Users.insertMany(users); d.Players.insertMany(players);
}
''' % (json.dumps(f'127.0.0.1:{mongo_port}'), json.dumps(DATABASE),
       json.dumps(str(server_root / 'Gamefiles/starting_pp.json')),
       json.dumps(str(server_root / 'Gamefiles/level/starting_home.json')),
       json.dumps(password_hash), first, last, last))
    result = subprocess.run([mongosh, '--quiet', '--nodb', str(seed_file)],
                            stdout=subprocess.PIPE, stderr=subprocess.STDOUT,
                            text=True, timeout=300)
    if result.returncode:
        raise RuntimeError('fixture seed failed: ' + result.stdout[-2000:])


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--server-bin', required=True, type=Path, help='Directory containing the HBS.dll to test')
    parser.add_argument('--server-root', type=Path, default=SERVER, help='HBS source directory containing Gamefiles')
    parser.add_argument('--dotnet', default='dotnet', help='A .NET Core 3.1 dotnet executable or wrapper')
    parser.add_argument('--host', type=Path, default=TESTCLIENT / 'tools/http-load-host/bin/Release/netcoreapp3.1/HttpLoadHost.dll')
    parser.add_argument('--mongod', default='mongod')
    parser.add_argument('--mongosh', default='mongosh')
    parser.add_argument('--stages', default='1,10,50,100,250,500,750,1000')
    parser.add_argument('--timeout', type=float, default=15, help='Response deadline after issuing the burst')
    parser.add_argument('--log-level', type=int, choices=(0, 1, 2), default=1,
                        help='Server log level, default 1 as in HBS server.properties')
    parser.add_argument('--slow-connections', type=int, default=0, help='Also probe incomplete request handling')
    parser.add_argument('--probe-read-deadline', action='store_true', help='Verify incomplete requests are eventually closed')
    parser.add_argument('--continue-after-failure', action='store_true')
    parser.add_argument('--shared-source-ip', action='store_true',
                        help='Use one loopback source IP for every login (limited by local ephemeral ports)')
    parser.add_argument('--output', required=True, type=Path)
    args = parser.parse_args()
    if sys.platform != 'linux':
        parser.error('this isolated fixture requires Linux loopback aliases')
    try:
        stages = [int(value) for value in args.stages.split(',')]
    except ValueError:
        parser.error('--stages must be comma-separated positive integers')
    if not stages or any(value < 1 for value in stages) or args.timeout <= 0 or args.slow_connections < 0:
        parser.error('stages and timeout must be positive; slow-connections must be nonnegative')
    if args.slow_connections:
        capacity_error = local_capacity_error(args.slow_connections)
        if capacity_error:
            parser.error('slow-connection probe: ' + capacity_error)
    for path in (args.server_bin / 'HBS.dll', args.host,
                 args.server_root / 'Gamefiles/starting_pp.json',
                 args.server_root / 'Gamefiles/level/starting_home.json'):
        if not path.is_file():
            parser.error('required file not found: ' + str(path))
    if not args.shared_source_ip and len(stages) * max(stages) + 1 >= 0x00ffffff:
        parser.error('not enough distinct loopback source addresses for all stages')

    report = {
        'type': 'isolated_real_auth', 'stages': [], 'password_iterations': 100000,
        'response_deadline_seconds': args.timeout, 'runtime': 'netcoreapp3.1',
        'log_level': args.log_level,
        'cpu_affinity_count': len(os.sched_getaffinity(0)),
        'source_ip_mode': 'shared' if args.shared_source_ip else 'distinct',
        'note': 'Distinct synthetic accounts; production login code, starting-home JSON, and private MongoDB.',
    }
    args.output.parent.mkdir(parents=True, exist_ok=True)
    mongo_port, api_port = free_ports(2)
    with tempfile.TemporaryDirectory(prefix='hbs-http-bench-') as temp:
        directory = Path(temp)
        for name in ('db', 'Config', 'Logs'):
            (directory / name).mkdir()
        (directory / 'Config/server.properties').write_text(
            f'APIPort={api_port}\nAPIHost=127.0.0.1\nLogLevel={args.log_level}\n'
            f'MongoConnectionString=mongodb://127.0.0.1:{mongo_port}/?serverSelectionTimeoutMS=5000&retryWrites=false\n'
            f'MongoDatabaseName={DATABASE}\n')
        salt = b'isolatedbench123'
        digest = hashlib.pbkdf2_hmac('sha256', PASSWORD.encode(), salt, 100000, dklen=32)
        password_hash = ('PBKDF2-SHA256$100000$' + base64.b64encode(salt).decode()
                         + '$' + base64.b64encode(digest).decode())
        mongo = host = None
        with (directory / 'mongo-stdout.log').open('w') as mongo_log, (directory / 'host.log').open('w') as host_log:
            try:
                mongo = subprocess.Popen([args.mongod, '--bind_ip', '127.0.0.1', '--port', str(mongo_port),
                    '--dbpath', str(directory / 'db'), '--logpath', str(directory / 'mongod.log'),
                    '--nounixsocket', '--wiredTigerCacheSizeGB', '0.25',
                    '--setParameter', 'diagnosticDataCollectionEnabled=false'],
                    stdout=mongo_log, stderr=subprocess.STDOUT)
                wait_for_listener(mongo_port, mongo)
                seed_accounts(args.mongosh, mongo_port, directory, 0, 1, password_hash, args.server_root)
                seeded = 1
                environment = dict(os.environ, HBS_HTTP_LOAD_TEST='1')
                host = subprocess.Popen([args.dotnet, str(args.host.resolve()), str(args.server_bin.resolve())],
                    cwd=directory, env=environment, stdin=subprocess.DEVNULL,
                    stdout=host_log, stderr=subprocess.STDOUT)
                try:
                    wait_for_listener(api_port, host)
                except Exception:
                    host_log.flush()
                    raise RuntimeError('HTTP fixture failed: ' + (directory / 'host.log').read_text()[-3000:])
                print('Isolated HTTP and MongoDB fixtures ready.', flush=True)
                if args.slow_connections:
                    report['slow_connections'] = asyncio.run(slow_connection_probe(api_port, args.slow_connections))
                    print(json.dumps({'slow_connections': report['slow_connections']}), flush=True)
                if args.probe_read_deadline:
                    report['read_deadline'] = asyncio.run(read_deadline_probe(api_port))
                    print(json.dumps({'read_deadline': report['read_deadline']}), flush=True)
                for index, count in enumerate(stages):
                    capacity_error = local_capacity_error(count, args.shared_source_ip)
                    if capacity_error:
                        report['stages'].append({'requested': count, 'not_attempted': capacity_error})
                        print(json.dumps(report['stages'][-1]), flush=True)
                        break
                    if count > seeded:
                        seed_accounts(args.mongosh, mongo_port, directory, seeded, count,
                                      password_hash, args.server_root)
                        seeded = count
                    result = asyncio.run(login_burst(api_port, count, index * max(stages), args.timeout,
                                                     args.shared_source_ip))
                    report['stages'].append(result)
                    args.output.write_text(json.dumps(report, indent=2) + '\n')
                    print(json.dumps(result), flush=True)
                    if result['outcomes'].get('success', 0) != count and not args.continue_after_failure:
                        break
            finally:
                for process in (host, mongo):
                    if process and process.poll() is None:
                        process.terminate()
                        try:
                            process.wait(timeout=15)
                        except subprocess.TimeoutExpired:
                            process.kill()
                            process.wait()
    args.output.write_text(json.dumps(report, indent=2) + '\n')
    passed = all(item.get('outcomes', {}).get('success') == item['requested'] for item in report['stages'])
    if args.slow_connections:
        passed = passed and report['slow_connections']['normal_login']['outcomes'].get('success') == 1
    if args.probe_read_deadline:
        passed = passed and report['read_deadline']['outcome'] == 'closed'
    return 0 if passed else 1


if __name__ == '__main__':
    sys.exit(main())
