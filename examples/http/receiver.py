#!/usr/bin/env python3
"""简单的 HTTP 接收端，用来测试 RanScheduler 的 HTTP 任务。

运行：
    python examples/http/receiver.py --port 9099

接收：
    POST http://127.0.0.1:9099/hook
"""

import argparse
import json
from datetime import datetime
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


class Handler(BaseHTTPRequestHandler):
    def _read_body(self):
        length = int(self.headers.get("Content-Length", "0") or "0")
        return self.rfile.read(length).decode("utf-8", errors="replace")

    def _reply(self, status, payload):
        body = json.dumps(payload, ensure_ascii=False).encode("utf-8")
        self.send_response(status)
        self.send_header("Content-Type", "application/json; charset=utf-8")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        print(f"[receiver] {datetime.now():%H:%M:%S} GET {self.path}")
        self._reply(200, {"ok": True, "method": "GET", "path": self.path})

    def do_POST(self):
        body = self._read_body()
        print(f"[receiver] {datetime.now():%H:%M:%S} POST {self.path}")
        print(f"[receiver] body={body}")
        self._reply(200, {"ok": True, "method": "POST", "path": self.path, "body": body})

    def log_message(self, format, *args):
        # 用上面的业务日志代替默认访问日志
        return


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=9099)
    args = parser.parse_args()

    server = ThreadingHTTPServer(("127.0.0.1", args.port), Handler)
    print(f"[receiver] listening on http://127.0.0.1:{args.port}/hook")
    try:
        server.serve_forever()
    except KeyboardInterrupt:
        print("\n[receiver] stopped")
    finally:
        server.server_close()


if __name__ == "__main__":
    main()
