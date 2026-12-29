import type { ModelView } from "./modelView.js";

/** Small DOM control shared by the two React shells, like the Telos measurement panel. */
export function mountModelViews(host: HTMLElement, assembly: boolean, change: (view: ModelView | null) => void) {
  let view: ModelView | null = null;
  host.style.cssText = "position:absolute;right:12px;top:var(--viewport-actions-top,12px);z-index:12;max-width:calc(100% - 24px);font:var(--type-ui,12px)/1.4 system-ui;color:var(--text-primary,#24231f)";
  const controls = document.createElement("div");
  controls.setAttribute("role", "group");
  controls.setAttribute("aria-label", "Model views");
  controls.style.cssText = "display:flex;flex-wrap:wrap;gap:4px;align-items:center;justify-content:flex-end;background:var(--panel-bg,#faf9f5);padding:4px;border:1px solid var(--border,#aea897);border-radius:4px";
  const note = document.createElement("small");
  note.style.cssText = "display:block;text-align:right;padding:3px 6px;background:var(--panel-bg,#faf9f5);font-size:11px";
  host.append(controls, note);
  function button(title: string, action: () => void, pressed?: boolean) {
    const b = document.createElement("button");
    b.type = "button";
    b.style.cssText = "font:inherit;cursor:pointer;padding:4px 8px;border:0;border-radius:2px;background:" +
      (pressed ? "var(--gold,#eaba5d);color:#151411" : "var(--control-bg,#efece3);color:inherit");
    b.textContent = title;
    if (pressed !== undefined) b.setAttribute("aria-pressed", String(pressed));
    b.onclick = action;
    controls.append(b);
  }
  function update(next: ModelView | null) {
    view = next;
    change(view);
    render();
  }
  function render() {
    controls.replaceChildren();
    note.hidden = !view;
    note.style.display = view ? "block" : "none";
    button("Section", () => update(view?.mode === "section" ? null :
      { mode: "section", axis: 0, flip: false, amount: 0.5 }), view?.mode === "section");
    if (assembly) button("Explode", () => update(view?.mode === "explode" ? null :
      { mode: "explode", axis: "auto", amount: 0.48 }), view?.mode === "explode");
    if (!view) return;
    const axes = document.createElement("select");
    axes.setAttribute("aria-label", "View axis");
    axes.style.cssText = "font:inherit;height:26px;background:var(--control-bg,#efece3);color:inherit;border:1px solid var(--border,#aea897)";
    if (view.mode === "explode") axes.add(new Option("Auto", "auto"));
    ["X", "Y", "Z"].forEach((axis, i) => axes.add(new Option(axis, String(i))));
    axes.value = String(view.axis);
    axes.onchange = () => {
      if (!view) return;
      view = axes.value === "auto" && view.mode === "explode" ? { ...view, axis: "auto" } :
        { ...view, axis: Number(axes.value) as 0 | 1 | 2 };
      change(view);
    };
    const range = document.createElement("input"), amount = document.createElement("output");
    range.type = "range";
    range.style.cssText = "width:clamp(80px,11vw,168px);accent-color:var(--gold,#b37f20);cursor:pointer";
    range.min = view.mode === "section" ? "1" : "0";
    range.max = view.mode === "section" ? "99" : "100";
    range.setAttribute("aria-label", view.mode === "section" ? "Section position" : "Explosion distance");
    range.value = String(Math.round(view.amount * 100));
    amount.style.cssText = "font-variant-numeric:tabular-nums;min-width:4ch";
    amount.textContent = range.value + "%";
    range.oninput = () => {
      if (!view) return;
      amount.textContent = range.value + "%";
      view = { ...view, amount: Number(range.value) / 100 };
      change(view);
    };
    controls.append(axes, range, amount);
    if (view.mode === "section") button("Flip", () => {
      if (view?.mode === "section") update({ ...view, flip: !view.flip });
    }, view.flip);
    button("Reset view", () => update(null));
    note.textContent = "View only · " + (view.mode === "section" ? "Gold shows closed cuts" : "Parts separated for inspection");
  }
  render();
  return () => { host.replaceChildren(); };
}
