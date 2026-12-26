"""Single-dispatch transport for the Phase III inference worker.

Both ends generate fresh NaCl Box keys per dispatch. Trust the operator's
committed dispatch and the key artifact name from that exact Actions run.
Only the encrypted envelope crosses the public repository. Delivery timing,
ciphertext length, random dispatch ID and public keys are public. The worker
and approved model provider necessarily see the submitted plaintext.
"""
from __future__ import annotations

import base64
import contextlib
import http.client
import json
import lzma
import os
import re
import secrets
import subprocess
import sys
import time
import zlib
from pathlib import Path

from nacl.public import Box, PrivateKey, PublicKey

COMPARISON = os.environ.get("WIP_PHASE_IV") == "design-comparison"
BRANCH = "feature/fidelis-wip-runtime" if COMPARISON else "research/phase-iii-fidelis-generalization"
REPO = "jjackbauer/Modus"
DISPATCH = Path(__file__).with_name("dispatch.json")
LIMIT = 960_000
CHUNK = 3072
# Private client and worker must run the same version. The public wire cap
# remains in force. Apply the expansion bound before parsing a compressed body.
PACK_AT = 512_000
REQUEST_LIMIT = 2_000_000
PACKED = b"M3Z1\x00"


def check(ok):
    if not ok:
        raise ValueError("invalid relay state")


def store(path, raw):
    fd = os.open(path, os.O_EXCL | os.O_CREAT | os.O_WRONLY, 0o600)
    with os.fdopen(fd, "wb") as stream:
        stream.write(raw)


def encode(value):
    return json.dumps(value, sort_keys=True, ensure_ascii=False, allow_nan=False,
                      separators=(",", ":")).encode("utf-8")


def parse(raw):
    def unique(pairs):
        value = dict(pairs)
        check(len(value) == len(pairs))
        return value
    value = json.loads(raw, object_pairs_hook=unique)
    check(type(value) is dict)
    encode(value)
    return value


def public(value):
    check(re.fullmatch("[0-9a-f]{64}", value))
    return PublicKey(bytes.fromhex(value))


def dispatch(raw):
    value = parse(raw)
    check(set(value) == {"id", "sender"})
    check(re.fullmatch("[0-9a-f]{32}", value["id"]))
    public(value["sender"])
    return value


def create(folder):
    folder.mkdir(mode=0o700)
    key = PrivateKey.generate()
    data = {"id": secrets.token_hex(16), "sender": bytes(key.public_key).hex()}
    store(folder / "client.private", bytes(key))
    store(folder / "dispatch.json", encode(data))


def request_bytes(raw):
    check(len(raw) <= REQUEST_LIMIT)
    if len(raw) >= PACK_AT:
        packed = PACKED + zlib.compress(raw)
        if len(packed) < len(raw):
            return packed
    return raw


def expand_request(raw):
    # Called only after successful authenticated decryption. Accept one
    # complete stream, never a prefix, trailing bytes or a second member.
    if not raw.startswith(PACKED):
        check(len(raw) <= REQUEST_LIMIT)
        return raw
    decoder = zlib.decompressobj()
    try:
        data = decoder.decompress(raw[len(PACKED):], REQUEST_LIMIT + 1)
    except zlib.error:
        raise ValueError("invalid packed request") from None
    check(len(data) <= REQUEST_LIMIT and decoder.eof
          and not decoder.unused_data and not decoder.unconsumed_tail)
    return data


def seal(key, peer, nonce, run, direction, payload):
    check(type(payload) is dict and re.fullmatch("[1-9][0-9]{0,24}", run))
    inner = dict(id=nonce, run=run, direction=direction, payload=payload)
    body = encode(inner)
    if direction == "request":
        body = request_bytes(body)
    cipher = Box(key, public(peer)).encrypt(body)
    return encode(dict(id=nonce, run=run, ciphertext=base64.b64encode(cipher).decode("ascii")))


def unseal(key, peer, nonce, run, direction, raw):
    envelope = parse(raw)
    check(set(envelope) == {"id", "run", "ciphertext"})
    check((envelope["run"], envelope["id"]) == (run, nonce))
    cipher = base64.b64decode(envelope["ciphertext"], validate=True)
    body = Box(key, public(peer)).decrypt(cipher)
    inner = parse(expand_request(body) if direction == "request" else body)
    check((inner["run"], inner["id"], inner["direction"]) == (run, nonce, direction))
    check(type(inner["payload"]) is dict)
    return inner["payload"]


# Long registered review series repeat most of the source on every snapshot.
# Keep the ordinary envelope limit. Only the read-only prefix can use this codec.
HISTORY_LIMIT = 32_000_000


def pack_history(payload):
    request = payload.get("request")
    if not isinstance(request, dict) or request.get("individualConvergence") is not True or "convergencePrefix" not in request:
        return payload
    request = dict(request)
    check("historyArchive" not in request and request.get("event") == "resolve-veto")
    raw = encode(dict(items=request.pop("convergencePrefix")))
    check(len(raw) <= HISTORY_LIMIT)
    request["historyArchive"] = base64.b64encode(lzma.compress(raw, preset=3)).decode("ascii")
    return dict(payload, request=request)


def unpack_history(payload):
    request = payload.get("request")
    if not isinstance(request, dict) or "historyArchive" not in request:
        return payload
    request = dict(request)
    check(request.get("individualConvergence") is True and request.get("event") == "resolve-veto"
          and "convergencePrefix" not in request)
    data = base64.b64decode(request.pop("historyArchive"), validate=True)
    decoder = lzma.LZMADecompressor(format=lzma.FORMAT_XZ, memlimit=64_000_000)
    raw = decoder.decompress(data, max_length=HISTORY_LIMIT + 1)
    check(len(raw) <= HISTORY_LIMIT and decoder.eof and not decoder.unused_data)
    history = parse(raw)
    check(set(history) == {"items"} and isinstance(history["items"], list))
    request["convergencePrefix"] = history["items"]
    return dict(payload, request=request)


def client_seal(folder, run, runner, payload):
    key = PrivateKey((folder / "client.private").read_bytes())
    data = dispatch((folder / "dispatch.json").read_bytes())
    check(bytes(key.public_key).hex() == data["sender"])
    raw = seal(key, runner, data["id"], run, "request", pack_history(payload))
    check(len(raw) <= LIMIT)
    store(folder / "binding.json", encode(dict(run=run, runner=runner)))
    store(folder / "request.json", raw)


def client_open(folder, raw):
    key = PrivateKey((folder / "client.private").read_bytes())
    data = dispatch((folder / "dispatch.json").read_bytes())
    binding = parse((folder / "binding.json").read_bytes())
    return unseal(key, binding["runner"], data["id"], binding["run"], "response", raw)


def log_lines(raw):
    content = base64.b64encode(raw).decode("ascii")
    total = (len(content) + CHUNK - 1) // CHUNK
    for i in range(total):
        yield f"M3REPLY-{i:05d}-{total:05d} " + content[i * CHUNK:(i + 1) * CHUNK]


def recover_log(log):
    rows = re.findall(r"M3REPLY-(\d{5})-(\d{5}) ([A-Za-z0-9+/=]+)", log)
    check(rows and all(int(i) == j and int(n) == len(rows) for j, (i, n, _) in enumerate(rows)))
    return base64.b64decode("".join(row[2] for row in rows), validate=True)


def fetch(token):
    conn = http.client.HTTPSConnection("api.github.com", timeout=12)
    try:
        path = f"/repos/{REPO}/contents/research/phase3/request.json?ref={BRANCH}"
        conn.request("GET", path, headers={
            "User-Agent": "Modus/PhaseIII", "Authorization": "Bearer " + token,
            "Accept": "application/vnd.github.raw+json",
        })
        result = conn.getresponse()
        if result.status in (404, 429, 500, 502, 503, 504):
            return None
        check(result.status == 200)
        raw = result.read(LIMIT + 1)
        check(len(raw) <= LIMIT)
        return raw
    finally:
        conn.close()


def wait_for_message(data, run, token, seconds=720):
    end = time.monotonic() + seconds
    while time.monotonic() < end:
        try:
            raw = fetch(token)
        except (OSError, http.client.HTTPException):
            raw = None
        if raw:
            try:
                envelope = parse(raw)
            except (ValueError,UnicodeError):
                # A partial envelope from a different run cannot authorize a call.
                time.sleep(6)
                continue
            if envelope.get("id") == data["id"] and envelope.get("run") == run:
                return raw
        time.sleep(6)
    raise TimeoutError


def infer(payload):
    # No dynamic module, file, command or tool is selected by a message.
    host = Path(__file__).resolve().parents[2] / "WIP/Wip.Factory.Host/bin/Release/net10.0/Wip.Factory.Host.dll"
    # Only the fixed host receives plaintext, never argv, files, or job logs.
    env = os.environ.copy()
    if COMPARISON:
        env["WIP_TRIAL_INPUT_SHA256"] = payload["input"]
        payload = payload["request"]
    child = subprocess.run(["dotnet", str(host), "factory", "web-compare" if COMPARISON else "web-produce"],
                           env=env, input=encode(payload), stdout=subprocess.PIPE,
                           stderr=subprocess.DEVNULL, timeout=6150 if COMPARISON else 1050, check=True)
    return parse(child.stdout)


def main(action):
    check(os.environ["GITHUB_REPOSITORY"] == REPO)
    check(os.environ["GITHUB_REF"] == "refs/heads/" + BRANCH)
    check(os.environ["GITHUB_RUN_ATTEMPT"] == "1")
    check(os.environ["GITHUB_ACTOR"] == "jjackbauer")
    run = os.environ["GITHUB_RUN_ID"]
    data = dispatch(DISPATCH.read_bytes())
    root = Path(os.environ["RUNNER_TEMP"]) / "modus-dispatch"
    private = root / "worker.private"
    inbox = root / "sealed.json"
    if action == "handshake":
        root.mkdir(mode=0o700)
        key = PrivateKey.generate()
        store(private, bytes(key))
        store(root / "public.txt", bytes(key.public_key).hex().encode())
        with open(os.environ["GITHUB_OUTPUT"], "a", encoding="ascii") as out:
            print("public=" + bytes(key.public_key).hex(), file=out)
        return True
    if action == "receive":
        store(inbox, wait_for_message(data, run, os.environ["GH_TOKEN"]))
        return True
    check(action == "produce")
    key = PrivateKey(private.read_bytes())
    private.unlink()
    request = unseal(key, data["sender"], data["id"], run, "request", inbox.read_bytes())
    ok = True
    with open(os.devnull, "w") as sink, contextlib.redirect_stdout(sink), contextlib.redirect_stderr(sink):
        try:
            result = infer(unpack_history(request) if COMPARISON else request)
            check(type(result) is dict)
            encode(result)
        except Exception as failure:
            # Never surface exception messages, source excerpts or plaintext in job logs.
            result = {"relayError": type(failure).__name__}
            ok = False
    response = seal(key, data["sender"], data["id"], run, "response", result)
    store(root / "response.json", response)
    for line in log_lines(response):
        print(line)
    return ok


if __name__ == "__main__":
    try:
        success = main(sys.argv[1])
    except BaseException:
        print("Relay stopped before delivery.")
        success = False
    sys.exit(0 if success else 1)
