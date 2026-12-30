"""Copy the page to a folder with its .bin files as compressed text, for hosts that only serve common file types to everyone.

    python3 pack.py <folder>"""
import base64, gzip, pathlib, shutil, sys
web, out = pathlib.Path(__file__).resolve().parent.parent/"web", pathlib.Path(sys.argv[1])
for f in web.rglob("*"):
    if f.is_dir(): continue
    t = out/f.relative_to(web); t.parent.mkdir(parents=True, exist_ok=True)
    if f.suffix == ".bin": t.with_suffix(".txt").write_bytes(base64.b64encode(gzip.compress(f.read_bytes(), 9, mtime=0)))
    else: shutil.copyfile(f, t)
p = out/"index.html"; p.write_text(p.read_text().replace("<html lang", "<html data-packed lang", 1))
