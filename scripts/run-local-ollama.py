"""Run opt-in protected GnOuGo planning trials against two locally qualified Qwen builds."""
import argparse
from decimal import Decimal
import hashlib
from http.server import BaseHTTPRequestHandler, HTTPServer
import json
import os
from pathlib import Path
import runpy
import secrets
import subprocess
import threading
import time

import jsonschema
from referencing import Registry

ROOT = Path(__file__).resolve().parents[1]
BENCH = "GnOuGo.Agent.Planning.Benchmark"
PROGRAM = ROOT / "tests" / BENCH / "bin/Release/net11.0" / BENCH
native = runpy.run_path(str(ROOT / "scripts/probe-local-ollama.py"))
prepare = runpy.run_path(str(ROOT / "scripts/prepare-local-ollama.py"))
STABLE = prepare["STABLE"]
REPETITIONS = prepare["REPETITIONS"]


def append(path, record):
    with path.open("a", encoding="utf-8") as file:
        print(json.dumps(record), file=file, flush=True)
        os.fsync(file.fileno())


def validate(text, schema, branch_limit=10000):
    try:
        # A deeply nested union can revisit the same failing branch exponentially.
        # Bound only the secondary observer. Unknown never earns validation credit.
        base = jsonschema.validators.validator_for(schema)

        def bounded(check):
            def visit(*args):
                nonlocal branch_limit
                branch_limit -= 1
                if branch_limit < 0:
                    raise TimeoutError("Observer branch limit")
                return check(*args)
            return visit

        observer = jsonschema.validators.extend(base, {
            key: bounded(base.VALIDATORS[key]) for key in ("$ref", "anyOf", "oneOf") if key in base.VALIDATORS})
        validator = observer(schema, registry=Registry())
        return validator.is_valid(json.loads(text))
    except (ValueError, jsonschema.ValidationError):
        return False
    except Exception:
        return None


def allowed_effort(model, value, phased, thinking):
    if thinking:
        return value is True if model == native["MODELS"][1] else value == "low"
    return value is False or phased and (value is True if model == native["MODELS"][1] else value in ("low", "high"))


class Observer(BaseHTTPRequestHandler):
    """Single-use loopback relay. Never forwards credentials, URLs or custom headers."""
    def log_message(self, *args):
        pass

    def do_POST(self):
        relay = self.server
        if self.path != "/api/chat" or not secrets.compare_digest(
                self.headers.get("Authorization", ""), "Bearer " + relay.token):
            return self.send_error(403)
        length = int(self.headers.get("Content-Length", 0))
        if not 0 < length < 1000000:
            return self.send_error(413)
        payload = self.rfile.read(length)
        body = json.loads(payload)
        options = body.get("options", {})
        if (relay.blocked or len(relay.calls) >= (512 if relay.expanded is True else 64) or body.get("model") != relay.info["model"]
                or not allowed_effort(body["model"], body.get("think"), relay.phased, relay.thinking is True)
                or body.get("stream") is not True
                or options.get("num_ctx") != 32768 or not 1 <= options.get("num_predict", 0) <= 8192
                or body.get("tools") or not isinstance(body.get("format"), dict)
                or native["deployment"](body["model"])["digest"] != relay.info["digest"]):
            append(relay.path / "refused.jsonl", dict(options=options, stream=body.get("stream"),
                   think=body.get("think"), formatType=type(body.get("format")).__name__))
            return self.send_error(403)
        # A paired trial scripts construction, varying only the consumer
        # argument. Follow-ups require an explicit planning-only trial.
        if relay.pair is not None and relay.pair.respond(self, body):
            return
        relay.blocked = True
        admitted_hash = hashlib.sha256(payload).hexdigest()
        if relay.stable is True:
            if STABLE.keys() & options.keys():
                return self.send_error(403)
            expected = json.loads(payload, parse_float=Decimal)
            expected["options"].update(STABLE)
            options.update(STABLE)
            payload = json.dumps(body, separators=(",", ":"), ensure_ascii=False, allow_nan=False).encode()
            if json.loads(payload, parse_float=Decimal) != expected:
                return self.send_error(403)
            # The host already admitted the full original request. Apply its
            # byte estimator again to the native body including the overlay.
            if (len(payload) + 2) // 3 + 256 > 7999:
                append(relay.path / "refused.jsonl", dict(reason="native_input_limit", bytes=len(payload)))
                return self.send_error(413)
        call = dict(stage="planning", sha256=hashlib.sha256(payload).hexdigest(),
                    admittedSha256=admitted_hash, nativeBytes=len(payload),
                    firstTokenMs=None, schemaValid=None, truncated=None, options=options, think=body["think"])
        relay.calls.append(call)
        append(relay.path / "dispatch.jsonl", call)
        connection = native["connect"]()
        started = time.monotonic()
        try:
            connection.request("POST", "/api/chat", payload, {"Content-Type": "application/json"})
            response = connection.getresponse()
            call["http"] = response.status
            self.send_response(response.status)
            self.send_header("Content-Type", response.getheader("Content-Type", "application/x-ndjson"))
            self.send_header("Connection", "close")
            self.end_headers()
            content = []
            call["thinkingChars"] = 0
            for line in response:
                self.wfile.write(line)
                row = json.loads(line)
                message = row.get("message", {})
                if call["firstTokenMs"] is None and (message.get("thinking") or message.get("content")):
                    call["firstTokenMs"] = round((time.monotonic() - started) * 1000)
                call["thinkingChars"] += len(message.get("thinking", ""))
                content.append(message.get("content", ""))
                if row.get("done") is True:
                    call.update({key: row.get(key) for key in native["COUNTERS"]})
                    call["truncated"] = row.get("done_reason") == "length"
                    call["visibleChars"] = sum(map(len, content))
                    append(relay.path / "completed.jsonl", call)
                    call["schemaValid"] = validate("".join(content), body["format"])
                    if relay.pair is not None and call["schemaValid"] and "decision" in body["format"]["properties"]:
                        call["verdict"] = json.loads("".join(content))["decision"]["verdict"]
                    relay.blocked = False
        except (BrokenPipeError, ConnectionResetError, TimeoutError) as error:
            relay.blocked = True
            call["deliveryError"] = type(error).__name__
        finally:
            connection.close()
            call["elapsedMs"] = round((time.monotonic() - started) * 1000)
            # Private, opt-in inspection of the frozen fixtures only. No headers,
            # provider credentials, thinking traces or relay tokens.
            if relay.inspect is True:
                append(relay.path / "private.jsonl", dict(messages=body["messages"],
                       schema=body["format"], response="".join(content)))
            append(relay.path / "calls.jsonl", call)


def qualify(info, probes, phased=False, thinking=False):
    data = [json.loads(line) for line in probes.read_text().splitlines()]
    checks = {r["name"]: r for r in data if "name" in r}
    required = ["cold", "warm", "nested", "nonstream"]
    if phased or thinking:
        required += (["thinking-True"] if info["model"] == native["MODELS"][1] else
                     ["thinking-low", "thinking-high"] if phased else ["thinking-low"])
    loaded = checks.get("warm", {}).get("loaded", [])
    if (info != data[0] or len(loaded) != 1 or loaded[0].get("digest") != info["digest"]
            or loaded[0].get("context_length") != 32768
            or checks.get("limit", {}).get("done_reason") != "length"
            or any(checks.get(k, {}).get("correct") is not True or
                   checks[k].get("done_reason") != "stop" for k in required)):
        raise ValueError("Native deployment checks did not pass")


def run(test, prompt, path, probes, phased=False, navigation_low=False, inspect=False, verify=False, expanded=False, thinking=False, pair=None):
    if pair is not None and (verify or expanded or phased or navigation_low or thinking or "repetition" not in test):
        raise ValueError("Paired reviews require stable planning-only trials")
    model = test["model"]
    info = native["deployment"](model)
    qualify(info, probes, phased, thinking)
    path.mkdir(mode=0o700)
    if test["start"] == "cold":
        native["unload"]()
    elif [item["digest"] for item in native["api"]("ps")["models"]] != [info["digest"]]:
        raise ValueError("Warm start requires the preceding model in memory")
    task = dict(test, thinking=thinking, phased=phased, navigationLow=navigation_low, digest=info["digest"], version=info["version"],
                promptHash=hashlib.sha256(prompt.encode()).hexdigest())
    append(path / "trial.jsonl", task)
    with HTTPServer(("127.0.0.1", 0), Observer) as relay:
        relay.pair = pair
        relay.stable = "repetition" in test
        relay.thinking = thinking
        relay.inspect, relay.expanded = inspect, expanded
        relay.info, relay.path, relay.token = info, path, secrets.token_hex(32)
        relay.blocked, relay.calls, relay.phased = False, [], phased
        thread = threading.Thread(target=relay.serve_forever)
        thread.start()
        try:
            payload = dict(root=str(ROOT), thinking=thinking, verify=verify, expanded=expanded, model=model, case=test["case"], phased=phased,
                           navigationLow=navigation_low, inspect=inspect, prompt=prompt, port=relay.server_port, token=relay.token)
            env = {k: os.environ[k] for k in ("PATH", "TMPDIR", "DOTNET_ROOT", "LANG") if k in os.environ}
            env.update(HOME=str(path), NO_PROXY="*", DOTNET_CLI_TELEMETRY_OPTOUT="1")
            (path / "Desktop").mkdir()
            with native["Memory"]() as memory, (path / "host.log").open("x") as log:
                subprocess.run([PROGRAM, "--local-ollama-qualification"], cwd=path, input=json.dumps(payload),
                               text=True, env=env, stdout=log, stderr=subprocess.STDOUT, check=True)
        finally:
            relay.shutdown()
            thread.join()
    loaded = native["api"]("ps")["models"]
    context = loaded[0].get("context_length") if len(loaded) == 1 and loaded[0]["digest"] == info["digest"] else None
    record = dict(task, **json.loads((path / "result.json").read_text()), **memory.report(),
                  calls=relay.calls, expanded=expanded, effectiveContext=context)
    append(path.parent / "records.jsonl", record)
    print(json.dumps({key: record[key] for key in ("case", "model", "start", "status", "modelCalls",
                                                   "diagnostics", "planningMs", "independentlyVerified", "verificationFailure")}), flush=True)
    if context != 32768 or relay.blocked or (path / "refused.jsonl").exists() or not relay.calls:
        raise RuntimeError("Inspect local admission or incomplete delivery before continuing")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--cases", nargs="+", required=True)
    parser.add_argument("--models", nargs="+", choices=native["MODELS"], default=native["MODELS"])
    parser.add_argument("--verify", action="store_true", help="Review and execute exact isolated arithmetic fixtures only")
    parser.add_argument("--expanded", action="store_true", help="Allow 512 calls and 5000 nodes for large arithmetic trials")
    parser.add_argument("--inspect", action="store_true", help="Keep private wire observations under ignored artifacts")
    parser.add_argument("--cold-only", action="store_true")
    parser.add_argument("--stable", action="store_true", help="Repeat each condition five times with native seed 42 and temperature 0")
    profile = parser.add_mutually_exclusive_group()
    profile.add_argument("--phased", action="store_true", help="Off for navigation, enabled for drafting and review")
    profile.add_argument("--thinking", action="store_true", help="Enable native reasoning in all phases")
    parser.add_argument("--navigation-low", action="store_true", help="Also enable low for navigation in phased trials")
    parser.add_argument("--generic", action="store_true", help="Isolated planning-only generalization cases")
    args = parser.parse_args()
    if args.generic and (args.verify or args.expanded or args.phased or args.thinking):
        parser.error("Use --generic alone with ordinary capacity, thinking off and no execution")
    if args.expanded and (not args.verify or not set(args.cases) <= {"sum-500", "irregular-20", "irregular-100", "irregular-500"}):
        parser.error("Use --expanded with --verify and large synthetic cases only")
    if args.navigation_low and not args.phased:
        parser.error("--navigation-low requires --phased")
    os.umask(0o077)
    directory = args.directory.resolve()
    if args.inspect and ROOT / "artifacts" not in directory.parents:
        parser.error("Use an isolated directory under artifacts for private observations")
    directory.mkdir(exist_ok=True)
    plan = prepare["manifest"](args.generic)
    prompts = {c["case"]: c["naturalTemplate"].replace("{run}", "workflows/local-qualification") for c in plan["cases"]}
    if not set(args.cases) <= prompts.keys():
        parser.error("Choose cases from the prepared manifest")
    for repetition in range(1, (REPETITIONS if args.stable else 1) + 1):
        for test in plan["runOrder"]:
            model, case = test["model"], test["case"]
            if case not in args.cases or model not in args.models or args.cold_only and test["start"] == "warm":
                continue
            name = "q4" if model == native["MODELS"][0] else "q36"
            path = directory / (case + "-" + name + "-" + test["start"])
            if args.stable:
                test = dict(test, repetition=repetition, **STABLE)
                path = path.with_name(path.name + "-" + str(repetition))
            run(test, prompts[case], path, directory.parent / (name + "-native.jsonl"),
                args.phased, args.navigation_low, args.inspect, args.verify, args.expanded, args.thinking)


if __name__ == "__main__":
    main()
