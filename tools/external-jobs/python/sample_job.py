"""Example RanScheduler Python job.

Run from the repository root:
    python tools/external-jobs/python/sample_job.py --request req.json --result res.json

In the CLI:
    rs task add --name py-hello --cron "0/30 * * * * ?" --type python \
      --script D:/path/to/sample_job.py
"""

import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from ranscheduler_sdk import run


def execute(context):
    print(f"[Python] job={context['job_name']} id={context['job_id']}")
    print(f"[Python] arguments={context['arguments']}")
    time.sleep(0.2)
    return {"language": "python", "message": "hello from Python"}


if __name__ == "__main__":
    run(execute)
