"""Trusted, single-worker DeepSeek transport for Linux research jobs.

Only the orchestrator can choose a role, prompt, immutable prefix and budget.
One session is one text request. There are no implicit retries, shell commands,
tools, model-selected destinations, redirects or raw content in telemetry.
Keep this file, the ledger and credentials outside all build/agent mounts.

2026-12-19 https://api-docs.deepseek.com/quick_start/pricing/
Phase II integrity/ledger.py uses off-peak Flash rates. Peak is twice that.
Amounts below are nanodollars. Usage × tariff is an estimate, never an invoice.
Reserve the higher rate, no cache hits, one input token per serialized UTF-8
byte plus 1024 for message framing, and all requested output tokens. This is
a conservative text token bound under the current tokenizer, not a provider
billing guarantee. Requalify on tariff or tokenizer changes. A failed estimate
bound halts the ledger. A lost response holds its entire reservation.

The orchestrator must persist each trusted batch across job restarts. Anchor
summary()['head'] independently and pass it as expected_head on resume. A
hash chain on this filesystem cannot detect replacement of the whole batch.
"""
from __future__ import annotations

import fcntl
import hashlib
import http.client
import json
import os
import re
import stat
import time
from contextlib import contextmanager
from datetime import datetime, timezone
from decimal import Decimal, InvalidOperation
from pathlib import Path
from urllib.parse import urlsplit

MODEL = "deepseek-flash"
WINDOW = 1_048_576
NANO = 10**9
OFF_PEAK = (3, 150, 600)  # cache hit, miss, output in nano USD per token
MAX_BYTES = 8 * 1024 * 1024


class BrokerError(RuntimeError):
    """Safe for diagnostics. Never include request or response text."""


def _encode(value):
    return json.dumps(value, ensure_ascii=False, sort_keys=True, allow_nan=False,
                      separators=(",", ":")).encode("utf8")


def _hash(raw):
    return hashlib.sha256(raw).hexdigest()


def _unique(pairs):
    obj = dict(pairs)
    if len(obj) != len(pairs):
        raise ValueError("duplicate key")
    return obj


def _json(raw):
    obj = json.loads(raw, object_pairs_hook=_unique)
    if type(obj) is not dict:
        raise ValueError("expected object")
    _encode(obj)  # reject non-finite values and invalid Unicode
    return obj


def _utc():
    return datetime.now(timezone.utc).isoformat()


def _credentials():
    key = os.getenv("DEEPSEEK_API_KEY", "").strip()
    base = os.getenv("DEEPSEEK_BASE_URL", "").strip()
    if not key or not re.fullmatch(r"https://api\.deepseek\.com(?::443)?(?:/v1)?/?", base):
        raise BrokerError("missing provider credentials or unapproved endpoint")
    return key, urlsplit(base).path.rstrip("/") + "/chat/completions"


def _post(key, path, body, timeout):
    conn = http.client.HTTPSConnection("api.deepseek.com", timeout=timeout)
    try:
        conn.request("POST", path, body, {"Content-Type": "application/json",
                                          "Authorization": "Bearer " + key})
        response = conn.getresponse()
        if response.status != 200:
            raise BrokerError(f"http-{response.status}")
        raw = response.read(MAX_BYTES + 1)
        if len(raw) > MAX_BYTES:
            raise BrokerError("oversized-response")
        return _json(raw)
    finally:
        conn.close()


def _usage(response):
    usage = response["usage"]
    total, hit, miss, output = (usage[k] for k in
        ("prompt_tokens", "prompt_cache_hit_tokens", "prompt_cache_miss_tokens", "completion_tokens"))
    if (any(type(n) is not int or n < 0 for n in (total, hit, miss, output))
            or hit + miss != total or not total):
        raise ValueError("unreconciled usage")
    low = sum(v * rate for v, rate in zip((hit, miss, output), OFF_PEAK))
    return dict(input=total, hit=hit, miss=miss, output=output,
                estimateLowNano=low, estimateHighNano=2 * low)


def _usd(n):
    return format(Decimal(n) / NANO, "f")


class Broker:
    def __init__(self, ledger_path, budget_usd="0.50", max_calls=12, timeout=120, expected_head=None):
        self.path = Path(ledger_path)
        try:
            amount = Decimal(str(budget_usd)) * NANO
            if (not amount.is_finite() or amount <= 0 or amount != int(amount)
                    or type(max_calls) is not int or max_calls < 1
                    or type(timeout) is not int or not 1 <= timeout <= 1800):
                raise BrokerError("invalid limits")
        except (InvalidOperation, ValueError, OverflowError):
            raise BrokerError("invalid limits") from None
        self.head = expected_head
        self.timeout = timeout
        self.policy = dict(version=1, model=MODEL, window=WINDOW, maxCalls=max_calls,
                           budgetNano=int(amount), rates=list(OFF_PEAK))
        with self._locked():
            pass

    @contextmanager
    def _locked(self):
        try:
            self.path.parent.mkdir(mode=0o700, parents=True, exist_ok=True)
            flags = os.O_APPEND | os.O_RDWR | os.O_NOFOLLOW | os.O_NONBLOCK
            created = False
            try:
                if self.head is not None:
                    fd = os.open(self.path, flags)
                else:
                    fd = os.open(self.path, flags | os.O_CREAT | os.O_EXCL, 0o600)
                    created = True
            except FileExistsError:
                fd = os.open(self.path, flags)
            with os.fdopen(fd, "a+b", buffering=0) as stream:
                info = os.fstat(fd)
                if not stat.S_ISREG(info.st_mode) or info.st_nlink != 1:
                    raise BrokerError("unsafe ledger")
                fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
                previous = "0" * 64
                anchored = self.head is None
                rows = []
                stream.seek(0)
                for line in stream:
                    row = _json(line)
                    if (line != _encode(row) + b"\n" or row["previous"] != previous
                            or row["digest"] != _hash(_encode([previous, row["data"]]))):
                        raise BrokerError("ledger integrity failure")
                    previous = row["digest"]
                    anchored |= previous == self.head
                    rows.append(row["data"])
                if not anchored:
                    raise BrokerError("ledger anchor lost")
                self.head = previous
                if created:
                    self._append(stream, self.policy)
                    directory = os.open(self.path.parent, os.O_DIRECTORY)
                    try:
                        os.fsync(directory)
                    finally:
                        os.close(directory)
                    rows = [self.policy]
                if not rows or rows[0] != self.policy:
                    raise BrokerError("missing or changed budget policy")
                self.rows = []
                for row in rows[1:]:
                    if row["event"] == "reserve" and row["id"] == len(self.rows) + 1:
                        self.rows.append(row)
                    elif (row["event"] == "finish" and self.rows and row["id"] == len(self.rows)
                          and self.rows[-1]["event"] == "reserve"):
                        self.rows[-1].update(row)
                    else:
                        raise BrokerError("invalid ledger sequence")
                yield stream
        except (OSError, ValueError, KeyError, TypeError, RecursionError):
            raise BrokerError("ledger unavailable or malformed") from None

    def _append(self, stream, data):
        digest = _hash(_encode([self.head, data]))
        raw = _encode(dict(previous=self.head, data=data, digest=digest)) + b"\n"
        if stream.write(raw) != len(raw):
            raise BrokerError("short ledger write")
        os.fsync(stream.fileno())
        self.head = digest

    @property
    def sessions(self):
        return len(self.rows)

    @property
    def remaining_usd(self):
        held = sum(r.get("estimateHighNano", r["reservedNano"]) for r in self.rows)
        return Decimal(self.policy["budgetNano"] - held) / NANO

    def summary(self):
        with self._locked():
            roles = {}
            for r in self.rows:
                role = roles.setdefault(r["role"], dict(calls=0, succeeded=0, failed=0, unresolved=0))
                role["calls"] += 1
                role[r.get("status", "unresolved")] += 1
            def total(key, rows=None):
                return sum(r.get(key, 0) for r in (self.rows if rows is None else rows))
            unpriced = [r for r in self.rows if "estimateHighNano" not in r]
            return dict(head=self.head, model=MODEL, sessions=self.sessions, roles=roles,
                        remainingUSD=str(self.remaining_usd), unpriced=len(unpriced),
                        heldUSD=_usd(total("reservedNano", unpriced)), providerUSD=None,
                        estimateLowUSD=_usd(total("estimateLowNano")),
                        estimateHighUSD=_usd(total("estimateHighNano")),
                        retryHighUSD=_usd(total("estimateHighNano", [r for r in self.rows if r["retryOf"]])),
                        failedHighUSD=_usd(total("estimateHighNano", [r for r in self.rows if r.get("status") == "failed"])),
                        **{k: total(k) for k in ("input", "hit", "miss", "output", "elapsedMs")})

    def generate(self, role, system, prefix, suffix, max_tokens=4096, retry_of=None, *, exact_edits=False, edit_base=None):
        if (not all(type(s) is str for s in (role, system, prefix, suffix))
                or not re.fullmatch("[a-zA-Z0-9_.-]{1,96}", role) or not system or not prefix
                or type(max_tokens) is not int or not 1 <= max_tokens <= 65_536):
            raise BrokerError("invalid request")
        key, path = _credentials()
        framed = role in ('designer','implementation','test-engineering')
        if framed:
            system=system.replace('No prose outside JSON.','Return exactly the requested plain text records without markdown fences.')
        else:
            system += "\nReturn a single JSON object with no surrounding commentary."
        body = _encode(dict(model=MODEL, thinking={"type": "disabled"}, max_tokens=max_tokens,
                            **({} if framed else {"response_format":{"type":"json_object"}}),
                            messages=[dict(role="system", content=system),
                                      dict(role="user", content=prefix + "\n\n" + suffix)]))
        prefix_hash = _hash(_encode([system, prefix]))
        upper = len(body) + 1024
        reserve = 2 * (upper * OFF_PEAK[1] + max_tokens * OFF_PEAK[2])
        with self._locked() as stream:
            if any(r.get("error") == "bound-exceeded" for r in self.rows):
                raise BrokerError("previous bound exceeded")
            if any(r["role"] == role and r["prefix"] != prefix_hash for r in self.rows):
                raise BrokerError("immutable prefix changed")
            if retry_of is not None and (type(retry_of) is not int or not 1 <= retry_of <= self.sessions
                                         or self.rows[retry_of - 1]["role"] != role):
                raise BrokerError("invalid retry reference")
            if upper + max_tokens > WINDOW:
                raise BrokerError("context bound exceeded")
            if self.sessions >= self.policy["maxCalls"] or self.remaining_usd * NANO < reserve:
                raise BrokerError("budget exhausted")
            row = dict(event="reserve", id=self.sessions + 1, role=role, retryOf=retry_of,
                       prefix=prefix_hash, request=_hash(body), model=MODEL, started=_utc(),
                       reservedNano=reserve, maxInput=upper, maxOutput=max_tokens)
            self._append(stream, row)
            self.rows.append(row)
            start = time.monotonic()
            end = dict(id=row["id"], event="finish", status="failed")
            stage = "provider"
            try:
                response = _post(key, path, body, self.timeout)
                stage = "model"
                if response["model"] not in (MODEL, "deepseek-v4-flash", "deepseek-v4.1-flash", "deepseek-v4.1-flash-1214"):
                    raise ValueError
                end["returnedModel"] = response["model"]
                stage = "usage"
                end.update(_usage(response))
                if end["input"] > upper or end["output"] > max_tokens:
                    raise BrokerError("bound-exceeded")
                stage = "completion"
                choices = response["choices"]
                if len(choices)==1 and choices[0].get("finish_reason")=="length":
                    raise BrokerError("output-limit")
                if len(choices) != 1 or choices[0]["finish_reason"] != "stop":
                    raise ValueError
                stage = "json"
                content=choices[0]["message"]["content"]
                try:
                    if framed:
                        from wire import decode
                        stage="framing"
                        value=decode(role,content,exact_edits=exact_edits)
                        if exact_edits and edit_base is not None:
                            from edits import expand
                            try:
                                expand(edit_base,value)
                            except ValueError as failure:
                                if str(failure)=='file byte limit':
                                    raise BrokerError('record-format-file-byte-limit') from None
                                if str(failure).startswith('ambiguous or stale edit '):
                                    raise BrokerError('record-format-stale-anchor') from None
                                raise
                    else:
                        value=_json(content)
                except json.JSONDecodeError as e:
                    raise BrokerError("json-syntax-at-"+str(e.pos)) from None
                except ValueError as failure:
                    # Never copy model text, paths or a parser exception into a retry.
                    if framed and exact_edits and edit_base is not None:
                        label={
                            'overlapping replacements':'overlap',
                            'expected alternating search and replacement markers':'markers',
                            'expected a non-identical replacement':'no-op',
                            'invalid creation':'creation',
                            'duplicate file':'file-header',
                            'unframed file':'file-header',
                            'incomplete file':'file-end',
                        }.get(str(failure))
                        if label:
                            raise BrokerError('record-format-'+label) from None
                    raise BrokerError("record-format" if framed else "json-duplicate-or-invalid") from None
                end.update(status="succeeded", result=_hash(_encode(value)))
            except BrokerError as exc:
                end["error"] = str(exc)
            except Exception:
                end["error"] = stage
            end.update(elapsedMs=int((time.monotonic() - start) * 1000), finished=_utc())
            self._append(stream, end)
            row.update(end)
            if end["status"] != "succeeded":
                raise BrokerError(f"session {row['id']} failed ({end['error']})")
            return value
