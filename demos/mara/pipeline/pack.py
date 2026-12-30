"""Copy the page to a folder with its .bin files written as JSON, for hosts that do not serve .bin to everyone.

    python3 pack.py <folder>"""
import base64, json, pathlib, shutil, sys
web, out = pathlib.Path(__file__).resolve().parent.parent/"web", pathlib.Path(sys.argv[1])
for f in web.rglob("*"):
    if f.is_dir(): continue
    t = out/f.relative_to(web); t.parent.mkdir(parents=True, exist_ok=True)
    if f.suffix == ".bin": t.with_suffix(".json").write_text(json.dumps({"about": f"Mara Venn geometry, same bytes as {f.name}; layout in character.js", "base64": base64.b64encode(f.read_bytes()).decode()}))
    else: shutil.copyfile(f, t)
p = out/"index.html"; p.write_text(p.read_text().replace("<html lang", "<html data-packed lang", 1))
