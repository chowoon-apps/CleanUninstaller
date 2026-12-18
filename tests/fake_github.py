"""업데이트 모듈 시험용 가짜 GitHub 서버 (개발 환경 전용).
사용: python3 -I fake_github.py <포트> <CleanUninstaller.exe>
  /ok/repos/chowoon-apps/CleanUninstaller/releases/latest    -> v0.2.1 릴리스 정보
  /none/...                                                   -> 404 (릴리스 없음)
  /limit/...                                                  -> 403 (조회 제한)
  /files/good.exe   -> 빌드한 EXE,  /files/slow.exe -> 같은 파일을 천천히,  /files/junk.bin -> 3바이트
"""
import hashlib, json, sys, time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

port, exe = int(sys.argv[1]), sys.argv[2]
data = open(exe, "rb").read()
sha = hashlib.sha256(data).hexdigest().upper()
base = f"http://127.0.0.1:{port}"
latest = "/repos/chowoon-apps/CleanUninstaller/releases/latest"


class H(BaseHTTPRequestHandler):
    def log_message(self, *a):
        pass

    def send(self, code, body, ctype="application/octet-stream"):
        self.send_response(code)
        self.send_header("Content-Type", ctype)
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        p = self.path
        if p == "/ok" + latest:
            rel = {"tag_name": "v0.2.1", "html_url": base, "body": "시험\nSHA256: " + sha,
                   "assets": [{"name": "CleanUninstaller.exe", "size": len(data),
                               "browser_download_url": base + "/files/good.exe",
                               "digest": "sha256:" + sha.lower()}]}
            self.send(200, json.dumps(rel).encode(), "application/json")
        elif p == "/none" + latest:
            self.send(404, b'{"message":"Not Found"}', "application/json")
        elif p == "/limit" + latest:
            self.send(403, b'{"message":"rate limit"}', "application/json")
        elif p == "/files/good.exe":
            self.send(200, data)
        elif p == "/files/junk.bin":
            self.send(200, bytes([1, 2, 3]))
        elif p == "/files/slow.exe":
            self.send_response(200)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            try:
                for i in range(0, len(data), 4096):
                    self.wfile.write(data[i:i + 4096])
                    self.wfile.flush()
                    time.sleep(0.05)
            except (BrokenPipeError, ConnectionResetError):
                pass
        else:
            self.send(404, b"")


ThreadingHTTPServer(("127.0.0.1", port), H).serve_forever()
