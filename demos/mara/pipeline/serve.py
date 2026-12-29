"""Serve ../web on localhost, with Telos from its own build at /telos/."""
import http.server, pathlib, sys
HERE = pathlib.Path(__file__).resolve().parent
WEB, TELOS = HERE.parent / "web", HERE.parents[2] / "Aetheris.Web.Runtime" / "telos" / "dist"
if not (TELOS / "host.js").exists():
    sys.exit("Build Telos first: npm --prefix Aetheris.Web.Runtime/telos ci, then npm --prefix Aetheris.Web.Runtime/telos run build")
class Page(http.server.SimpleHTTPRequestHandler):
    extensions_map = {**http.server.SimpleHTTPRequestHandler.extensions_map, ".js": "text/javascript", ".wgsl": "text/plain"}
    def __init__(self, *a): super().__init__(*a, directory=str(WEB))
    def translate_path(self, path):
        if not path.startswith("/telos/"): return super().translate_path(path)
        self.directory = str(TELOS)
        try: return super().translate_path(path[6:])
        finally: self.directory = str(WEB)
    def end_headers(self): self.send_header("Cache-Control", "no-store"); super().end_headers()
    def log_message(self, *a): pass
if __name__ == "__main__":
    s = http.server.ThreadingHTTPServer(("127.0.0.1", 8137), Page)
    print("http://127.0.0.1:8137", flush=True); s.serve_forever()
