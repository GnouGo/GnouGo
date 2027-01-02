"""Opt-in native Ollama checks on an already installed, loopback-only deployment."""
import argparse
import hashlib
import http.client
import json
from pathlib import Path
import runpy
import threading
import time

MODELS = ("qwen4:35b-a3b-nvfp4", "qwen3.6:35b")
SAMPLE = runpy.run_path(str(Path(__file__).with_name("sample-ollama-macos.py")))["sample"]
COUNTERS = ("prompt_eval_count", "prompt_eval_duration", "eval_count", "eval_duration",
            "total_duration", "load_duration", "done_reason")


def connect():
    return http.client.HTTPConnection("127.0.0.1", 11434, timeout=300)


def api(path, body=None):
    connection = connect()
    try:
        connection.request("GET" if body is None else "POST", "/api/" + path,
                           None if body is None else json.dumps(body), {"Content-Type": "application/json"})
        response = connection.getresponse()
        if response.status != 200:
            raise RuntimeError(f"Ollama {path} returned {response.status}")
        return json.load(response)
    finally:
        connection.close()


def deployment(model):
    if model not in MODELS or api("status")["cloud"]["disabled"] is not True:
        raise ValueError("Expected a pinned local model and cloud disabled")
    entry = next(item for item in api("tags")["models"] if item["name"] == model)
    show = api("show", {"model": model})
    return dict(model=model, digest=entry["digest"], size=entry["size"], version=api("version")["version"],
                capabilities=show.get("capabilities"), thinking=show.get("thinking"), details=entry.get("details"))


def unload():
    for item in api("ps")["models"]:
        if item["name"] not in MODELS:
            raise RuntimeError("Other model in use")
        api("generate", {"model": item["name"], "keep_alive": 0, "stream": False})
    for _ in range(60):
        if not api("ps")["models"]:
            return
        time.sleep(0.5)
    raise RuntimeError("Cold start unavailable")


class Memory:
    def __init__(self):
        self.rows = [SAMPLE()]
        self.stop = threading.Event()

    def watch(self):
        while not self.stop.wait(0.75):
            self.rows.append(SAMPLE())

    def __enter__(self):
        self.worker = threading.Thread(target=self.watch)
        self.worker.start()
        return self

    def __exit__(self, *args):
        self.stop.set()
        self.worker.join()
        self.rows.append(SAMPLE())

    def report(self):
        return dict(samples=len(self.rows), swapBaselineBytes=self.rows[0]["swapUsedBytes"],
                    peakMemoryBytes=max((r["rssBytes"] for r in self.rows if r["rssBytes"]), default=None),
                    swapPeakBytes=max(r["swapUsedBytes"] for r in self.rows),
                    memoryPressure=sorted({r["pressureLevel"] for r in self.rows}))


def closed(**fields):
    return {"type": "object", "properties": fields, "required": list(fields), "additionalProperties": False}


SIMPLE = closed(total={"type": "integer"})
NESTED = closed(items={"type": "array", "items": {"$ref": "#/$defs/item"}},
                note={"anyOf": [{"type": "string"}, {"type": "null"}]})
NESTED["$defs"] = dict(item=closed(kind={"type": "string", "enum": ["sum", "count"]}, total={"type": "integer"}))
EXPECTED = {"items": [{"kind": "sum", "total": 42}], "note": None}
CHAIN = {"$ref": "#/$defs/link", "$defs": {"link": closed(
    value={"type": "integer"}, next={"anyOf": [{"$ref": "#/$defs/link"}, {"type": "null"}]})}}
LINKS = {"value": 1, "next": {"value": 2, "next": None}}
PROMPT = "Return only JSON with the integer total of 19 plus 23."


def trials(levels):
    for name in ("cold", "warm"):
        yield name, PROMPT, SIMPLE, False, True, 128
    yield "nonstream", PROMPT, SIMPLE, False, False, 128
    yield "nested", "Return one items entry of kind sum with total 19 plus 23 and a null note.", NESTED, False, True, 200
    yield "recursive", "Return the two-link chain 1 then 2, ending with next set to null.", CHAIN, False, True, 128
    yield "limit", PROMPT, SIMPLE, False, True, 1
    yield "tools", "Call read_local_number with index 7 exactly once. Do not answer directly.", None, False, True, 200
    for level in levels:
        yield "thinking-" + str(level), PROMPT, SIMPLE, level, True, 512


def check(name, content, calls):
    if name == "tools":
        return {"toolValid": len(calls) == 1 and calls[0]["function"]["name"] == "read_local_number"
                and calls[0]["function"]["arguments"] == {"index": 7}}
    try:
        result = json.loads(content)
    except ValueError:
        return {"schemaValid": False, "correct": False}
    if name == "recursive":
        link = result
        while link is not None:
            if not isinstance(link, dict) or set(link) != {"value", "next"} or type(link["value"]) is not int:
                return dict(schemaValid=False, correct=False)
            link = link["next"]
        return dict(schemaValid=result is not None, correct=result == LINKS)
    if name == "nested":
        valid = (isinstance(result, dict) and set(result) == {"items", "note"}
                 and isinstance(result["note"], (str, type(None))) and isinstance(result["items"], list)
                 and all(isinstance(x, dict) and set(x) == {"total", "kind"} and x["kind"] in ("sum", "count")
                         and type(x["total"]) is int for x in result["items"]))
    else:
        valid = isinstance(result, dict) and set(result) == {"total"} and type(result["total"]) is int
    return dict(schemaValid=valid, correct=valid and result == (EXPECTED if name == "nested" else {"total": 42}))


def probe(model, name, prompt, schema, think, stream, limit):
    body = dict(model=model, messages=[dict(role="user", content=prompt)], think=think, stream=stream,
                options=dict(num_ctx=32768, num_predict=limit, temperature=0, seed=42))
    if schema:
        body["format"] = schema
    else:
        body["tools"] = [dict(type="function", function=dict(name="read_local_number",
                         description="Read a test number", parameters=closed(index={"type": "integer"})))]
    payload = json.dumps(body).encode()
    report = dict(name=name, think=think, stream=stream, limit=limit, sha256=hashlib.sha256(payload).hexdigest(),
                  firstTokenMs=None, thinkingChars=0)
    connection = connect()
    started = time.monotonic()
    try:
        connection.request("POST", "/api/chat", payload, {"Content-Type": "application/json"})
        response = connection.getresponse()
        report["http"] = response.status
        content, calls = "", []
        for line in response:
            row = json.loads(line)
            if "error" in row:
                report["error"] = row["error"][:160]
                break
            message = row.get("message", {})
            report["thinkingChars"] += len(message.get("thinking", ""))
            content += message.get("content", "")
            calls.extend(message.get("tool_calls", []))
            if stream and report["firstTokenMs"] is None and (content or calls or report["thinkingChars"]):
                report["firstTokenMs"] = round((time.monotonic() - started) * 1000)
            if row.get("done"):
                report.update({key: row.get(key) for key in COUNTERS})
                report.update(check(name, content, calls))
        report["elapsedMs"] = round((time.monotonic() - started) * 1000)
        return report
    finally:
        connection.close()


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("model", choices=MODELS)
    parser.add_argument("output", type=Path)
    parser.add_argument("--off-only", action="store_true", help="Probe without thinking profiles")
    parser.add_argument("--additional", action="store_true", help="Only recursive, off and xhigh checks")
    args = parser.parse_args()
    info = deployment(args.model)
    levels = (info.get("thinking") or {}).get("values") or []
    settings = [x for x in ("off", "low", "medium", "high", "xhigh") if x in levels]
    if not settings and "thinking" in (info["capabilities"] or []):
        settings = [True]
    with args.output.open("x", encoding="utf-8") as file:
        def save(row):
            print(json.dumps(row), file=file, flush=True)
            print(json.dumps(row), flush=True)
        save(info)
        if not args.additional:
            unload()
        elif [m["digest"] for m in api("ps")["models"]] != [info["digest"]]:
            raise RuntimeError("Run additional checks on the already loaded model")
        for trial in trials([] if args.off_only else settings):
            if args.additional and trial[0] not in ("recursive", "thinking-off", "thinking-xhigh"):
                continue
            save(dict(dispatch=trial[0]))
            with Memory() as memory:
                row = probe(args.model, *trial)
            row.update(memory.report())
            row["loaded"] = [{k: m.get(k) for k in ("name", "digest", "size", "size_vram", "context_length")}
                             for m in api("ps")["models"]]
            save(row)
            if "error" not in row and not row.get("done_reason"):
                raise RuntimeError("Incomplete response. Inspect before any new run.")


if __name__ == "__main__":
    main()
