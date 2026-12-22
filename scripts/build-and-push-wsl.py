"""Run the existing release script with the local Docker Engine in WSL."""

from contextlib import contextmanager
import fcntl
import ipaddress
import json
import os
from pathlib import Path
import select
import signal
import socket
import socketserver
import subprocess
import sys
import tempfile
import threading
from urllib.parse import urlsplit


class BuildError(Exception):
    pass


def output(*command, env=None):
    return subprocess.check_output(command, env=env, text=True).strip()


def systemctl(*arguments):
    subprocess.run(("systemctl", *arguments), check=True)


@contextmanager
def daemon_proxy(directory, values, info, env):
    if info.get("HttpProxy") or info.get("HttpsProxy"):
        yield
        return
    if output("docker", "ps", "-q", env=env):
        raise BuildError("Docker needs a temporary proxy. Stop its running containers before retrying.")

    proxy_file = directory / "daemon.env"
    proxy_file.write_text("".join(f"{key}={json.dumps(value)}\n" for key, value in values.items()), encoding="utf-8")
    dropin_dir = Path("/run/systemd/system/docker.service.d")
    dropin_dir.mkdir(parents=True, exist_ok=True)
    dropin = dropin_dir / f"90-rewind-build-proxy-{os.getpid()}.conf"
    with dropin.open("x", encoding="utf-8") as file:
        file.write(f"[Service]\nEnvironmentFile=-{proxy_file}\n")
    print("Using the WSL proxy for Docker registry access.", flush=True)
    try:
        systemctl("daemon-reload")
        systemctl("restart", "docker.service")
        yield
    finally:
        dropin.unlink()
        systemctl("daemon-reload")
        active = subprocess.run(("systemctl", "is-active", "--quiet", "docker.service")).returncode == 0
        if not active or not output("docker", "ps", "-q", env=env):
            systemctl("restart", "docker.service")
        else:
            print("Docker now has running containers. The temporary service settings expire on its next restart.",
                  file=sys.stderr)


class ProxyHandler(socketserver.BaseRequestHandler):
    def handle(self):
        if ipaddress.ip_address(self.client_address[0]) not in self.server.subnet:
            return
        try:
            with socket.create_connection(self.server.upstream, timeout=10) as upstream:
                self.request.settimeout(120)
                upstream.settimeout(120)
                peers = {self.request: upstream, upstream: self.request}
                readers = list(peers)
                while readers:
                    ready, _, _ = select.select(readers, [], [], 120)
                    if not ready:
                        return
                    for reader in ready:
                        data = reader.recv(65536)
                        if data:
                            peers[reader].sendall(data)
                        else:
                            readers.remove(reader)
                            peers[reader].shutdown(socket.SHUT_WR)
        except OSError:
            return


class ProxyServer(socketserver.ThreadingTCPServer):
    daemon_threads = True

    def __init__(self, gateway, subnet, upstream):
        self.subnet = ipaddress.ip_network(subnet)
        self.upstream = upstream
        super().__init__((gateway, 0), ProxyHandler)


@contextmanager
def build_proxy(directory, values, env):
    # Keep registry credentials and settings from the WSL root Docker client.
    original = Path(env.get("DOCKER_CONFIG") or Path.home() / ".docker") / "config.json"
    settings = json.loads(original.read_text(encoding="utf-8")) if original.is_file() else {}
    proxies = settings.setdefault("proxies", {})
    local = proxies.setdefault("unix:///var/run/docker.sock", dict(proxies.get("default", {})))
    listeners = {}
    try:
        for variable, field in (("HTTP_PROXY", "httpProxy"), ("HTTPS_PROXY", "httpsProxy")):
            if variable not in values or local.get(field):
                continue
            proxy = urlsplit(values[variable])
            if proxy.hostname not in {"localhost", "127.0.0.1", "::1"}:
                local[field] = values[variable]
                continue
            if proxy.scheme != "http":
                raise BuildError("A loopback build proxy must use an HTTP proxy URL.")
            if not listeners:
                bridge = json.loads(output("docker", "network", "inspect", "bridge", env=env))[0]
                network = next(config for config in bridge["IPAM"]["Config"] if ":" not in config["Gateway"])
            upstream = (proxy.hostname, proxy.port or 80)
            if upstream not in listeners:
                listener = ProxyServer(network["Gateway"], network["Subnet"], upstream)
                listeners[upstream] = listener
                threading.Thread(target=listener.serve_forever, daemon=True).start()
            gateway, port = listeners[upstream].server_address
            userinfo, separator, _ = proxy.netloc.rpartition("@")
            local[field] = proxy._replace(netloc=f"{userinfo}{separator}{gateway}:{port}").geturl()
        if "NO_PROXY" in values:
            local.setdefault("noProxy", values["NO_PROXY"])
        if local:
            config = directory / "config.json"
            config.write_text(json.dumps(settings), encoding="utf-8")
            env = env | {"DOCKER_CONFIG": str(directory)}
        yield env
    finally:
        for listener in listeners.values():
            listener.shutdown()
            listener.server_close()


def build(mode):
    script = Path(__file__).resolve().with_name("build-and-push.sh")
    if not script.is_file():
        raise BuildError(f"Missing release script: {script}")
    env = os.environ.copy()
    env.pop("DOCKER_HOST", None)
    env.update(DOCKER_CONTEXT="default", BUILDX_BUILDER="default")
    systemctl("start", "docker.service")
    values = {key: env.get(key) or env[key.lower()]
              for key in ("HTTP_PROXY", "HTTPS_PROXY", "NO_PROXY")
              if env.get(key) or env.get(key.lower())}
    if not (values.get("HTTP_PROXY") or values.get("HTTPS_PROXY")):
        return subprocess.call(("bash", str(script), mode), env=env)

    with Path("/run/lock/rewind-docker-build.lock").open("a") as lock:
        try:
            fcntl.flock(lock, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except BlockingIOError as error:
            raise BuildError("A Rewind build is already using the temporary Docker proxy.") from error
        info = json.loads(output("docker", "info", "--format", "{{json .}}", env=env))
        with tempfile.TemporaryDirectory(prefix="rewind-docker-build-", dir="/run") as work:
            directory = Path(work)
            with daemon_proxy(directory, values, info, env), build_proxy(directory, values, env) as build_env:
                return subprocess.call(("bash", str(script), mode), env=build_env)


def interrupt(_signal, _frame):
    raise KeyboardInterrupt


if __name__ == "__main__":
    if sys.argv[1:] not in (["--push"], ["--load"]):
        sys.exit("Usage: build-and-push-wsl.py [--push|--load]")
    signal.signal(signal.SIGTERM, interrupt)
    try:
        sys.exit(build(sys.argv[1]))
    except KeyboardInterrupt:
        sys.exit(130)
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
    except (BuildError, OSError, ValueError) as error:
        print(error, file=sys.stderr)
        sys.exit(1)
