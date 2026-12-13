"""Minimal Python SDK for RanScheduler external jobs.

Usage (in a job script):

    from ranscheduler_sdk import run

    def execute(ctx):
        print("hello from python")
        return {"ok": True}

    if __name__ == "__main__":
        run(execute)

The engine invokes the script as:

    python -u job.py --request request.json --result result.json
"""

import argparse
import json
import sys
import traceback


def _load_request(path):
    with open(path, "r", encoding="utf-8") as stream:
        return json.load(stream)


def _write_result(path, payload):
    with open(path, "w", encoding="utf-8") as stream:
        json.dump(payload, stream, ensure_ascii=False, indent=2)


def run(handler):
    parser = argparse.ArgumentParser()
    parser.add_argument("--request", required=True)
    parser.add_argument("--result", required=True)
    # The engine passes --entry for compatibility; the script selects its
    # handler by calling run(handler) itself.
    parser.add_argument("--entry")
    args = parser.parse_args()

    request = _load_request(args.request)
    context = {
        "job_id": request.get("jobId"),
        "job_name": request.get("jobName"),
        "job_cron": request.get("jobCron"),
        "firing_time": request.get("firingTime"),
        "arguments": request.get("arguments"),
        "timeout_seconds": request.get("timeoutSeconds"),
    }

    try:
        result = handler(context)
        _write_result(args.result, {
            "success": True,
            "log": "",
            "result": result,
            "error": None,
        })
    except Exception as exc:  # noqa: BLE001 - report the real failure to the engine
        traceback.print_exc()
        _write_result(args.result, {
            "success": False,
            "log": "",
            "result": None,
            "error": f"{type(exc).__name__}: {exc}",
        })
        sys.exit(1)
