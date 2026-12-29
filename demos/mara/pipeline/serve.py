"""Serve ../web on localhost."""
import functools, http.server, pathlib
class H(http.server.SimpleHTTPRequestHandler):
    extensions_map = {**http.server.SimpleHTTPRequestHandler.extensions_map, ".js": "text/javascript", ".wgsl": "text/plain"}
    def end_headers(self): self.send_header("Cache-Control", "no-store"); super().end_headers()
web = pathlib.Path(__file__).resolve().parent.parent / "web"
s = http.server.ThreadingHTTPServer(("127.0.0.1", 8137), functools.partial(H, directory=str(web)))
print("http://127.0.0.1:8137"); s.serve_forever()
