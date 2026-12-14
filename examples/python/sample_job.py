"""RanScheduler Python 任务示例。

引擎会以以下形式启动：
    python -u sample_job.py --request request.json --result result.json
"""

import os
import sys
import time

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))

from ranscheduler_sdk import run


def execute(context):
    arguments = context.get("arguments") or {}
    print(f"[Python] job={context['job_name']} id={context['job_id']}")
    print(f"[Python] arguments={arguments}")

    # 模拟业务处理
    time.sleep(0.2)

    return {
        "language": "python",
        "message": "hello from Python",
        "env": arguments.get("env", "unknown"),
    }


if __name__ == "__main__":
    run(execute)
