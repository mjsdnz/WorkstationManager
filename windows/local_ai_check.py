"""Check CUDA visibility and run a fixed smoke prompt on an already-loaded local model."""

import ctypes
import json
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.request import HTTPRedirectHandler, ProxyHandler, Request, build_opener

LOCAL_OLLAMA_URL = "http://127.0.0.1:11434"


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


def request(path, body=None):
    opener = build_opener(ProxyHandler({}), NoRedirect())
    data = json.dumps(body).encode() if body is not None else None
    try:
        return opener.open(Request(LOCAL_OLLAMA_URL + path, data=data,
                                   headers={"Content-Type": "application/json"}), timeout=30)
    except HTTPError as error:
        error.close()
        raise


def cuda_devices():
    for library in ("/usr/lib/wsl/lib/libcuda.so.1", "libcuda.so.1"):
        try:
            cuda = ctypes.CDLL(library)
            break
        except OSError:
            continue
    else:
        return None
    count = ctypes.c_int()
    try:
        if cuda.cuInit(0) != 0 or cuda.cuDeviceGetCount(ctypes.byref(count)) != 0:
            return 0
    except AttributeError:
        return None
    return count.value


def check_model(send=request):
    try:
        with send("/api/ps") as response:
            inventory = json.load(response)
    except (OSError, URLError):
        return {"status": "service_unavailable"}
    except (TypeError, ValueError):
        return {"status": "invalid_response"}

    models = inventory.get("models") if isinstance(inventory, dict) else None
    if not isinstance(models, list):
        return {"status": "invalid_response"}
    candidates = []
    for model in models:
        if not isinstance(model, dict):
            continue
        name = model.get("name")
        if (isinstance(name, str) and name and not name.lower().endswith(("-cloud", ":cloud"))
                and not model.get("remote_host") and not model.get("remote_model")
                and model.get("digest") and type(model.get("size")) is int and model["size"] > 0):
            candidates.append(model)
    if not candidates:
        return {"status": "no_local_model_loaded"}

    model = min(candidates, key=lambda item: item["name"])
    result = {key: model[key] for key in ("name", "digest", "context_length", "size_vram") if key in model}
    data = {
        "model": model["name"], "prompt": 'Reply with the JSON object {"status":"ready"}.',
        "stream": True, "options": {"temperature": 0, "num_predict": 32},
        "format": {"type": "object", "properties": {"status": {"const": "ready"}}, "required": ["status"]},
    }
    start = time.monotonic()
    parts = []
    try:
        with send("/api/generate", data) as response:
            for line in response:
                item = json.loads(line)
                if item.get("error"):
                    break
                if item.get("response"):
                    if not parts:
                        result["first_output_ms"] = round((time.monotonic() - start) * 1000)
                    parts.append(item["response"])
                    if sum(map(len, parts)) > 4096:
                        break
                if item.get("done"):
                    if json.loads("".join(parts)) == {"status": "ready"}:
                        return dict(result, status="ok")
                    break
    except (OSError, URLError, ValueError, TypeError, AttributeError):
        pass
    return dict(result, status="inference_failed")


if __name__ == "__main__":
    if sys.argv[1:] == ["--version"]:
        try:
            with request("/api/version") as response:
                version = json.load(response).get("version")
        except (OSError, ValueError, AttributeError):
            version = None
        print(json.dumps({"version": version}))
    elif sys.argv[1:] == ["--cuda-only"]:
        print(json.dumps({"status": "disabled", "cuda_devices": cuda_devices()}))
    else:
        print(json.dumps(dict(check_model(), cuda_devices=cuda_devices())))
