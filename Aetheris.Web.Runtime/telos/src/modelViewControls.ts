import type { ModelView, RemovalPlan } from "./modelView.js";

/** Small DOM control shared by the two React shells, like the Telos measurement panel. */
export function mountModelViews(host: HTMLElement, assembly: boolean, change: (view: ModelView | null) => void,
  plan?: RemovalPlan | null) {
  let view: ModelView | null = null;
  let frame = 0;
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
    return b;
  }
  function update(next: ModelView | null) {
    cancelAnimationFrame(frame);
    view = next;
    change(view);
    render();
  }
  function sequence(current: Extract<ModelView, { mode: "sequence" }>) {
    const { steps, base } = current.plan;
    let position = current.amount * steps.length, direction = 0, last = 0;
    const slider = document.createElement("input");
    slider.type = "range";
    slider.min = "0";
    slider.max = String(steps.length);
    slider.step = "0.01";
    slider.style.cssText = "width:clamp(90px,11vw,168px);accent-color:var(--gold,#b37f20);cursor:pointer";
    slider.setAttribute("aria-label", "Disassembly progress");
    const short = (path: string) => path.split(".").slice(1).join(".") || path;
    const assemble = button("Assemble", () => play(-1));
    const disassemble = button("Disassemble", () => play(1));
    controls.append(slider);
    button("Reset view", () => update(null));
    const caption = document.createElement("div");
    note.replaceChildren(caption);
    const support = current.plan.support;
    if (support) {
      const details = document.createElement("details");
      details.style.cssText = "text-align:left;max-width:410px;max-height:190px;overflow:auto;margin-left:auto";
      const title = document.createElement("summary");
      title.style.cssText = "cursor:pointer;font-weight:600;padding:4px 0";
      title.textContent = support.gravity ? "Support under " + support.gravity + " gravity" : "Required parts";
      if (current.plan.orderChanges?.length) title.textContent += " · Order changed";
      details.append(title);
      function row(text: string) {
        const line = document.createElement("div");
        line.style.cssText = "padding:4px 0;border-top:1px solid var(--border,#aea897)";
        line.textContent = text;
        details.append(line);
      }
      for (const change of current.plan.orderChanges ?? [])
        row("Remove " + short(change.movedFirst) + " before " + short(change.deferred) + ". " + change.reason);
      row(current.plan.message);
      for (const state of support.states) row(state.message);
      note.append(details);
    }
    function describe() {
      slider.value = String(position);
      assemble.textContent = direction < 0 ? "Pause" : "Assemble";
      disassemble.textContent = direction > 0 ? "Pause" : "Disassemble";
      const index = direction < 0 ? Math.ceil(position) - 1 : Math.floor(position);
      const step = steps[index];
      const label = position === 0 ? "Assembled" : position === steps.length ? "Disassembled" :
        direction < 0 ? `Install ${steps.length-index}/${steps.length} · ${short(step.path)} ${step.direction[0] === "+" ? "-" : "+"}${step.direction[1]}` :
          `Remove ${index+1}/${steps.length} · ${short(step.path)} ${step.direction}`;
      slider.setAttribute("aria-valuetext", label);
      caption.textContent = label + "  ·  Fixed " + short(base) + "  ·  Mesh checked";
      note.title = current.plan.message;
    }
    function seek(next: number) {
      position = Math.min(steps.length, Math.max(0, next));
      if ((position === 0 && direction < 0) || (position === steps.length && direction > 0)) direction = 0;
      view = { ...current, amount: position / steps.length };
      change(view);
      describe();
    }
    function tick(now: number) {
      // The first animation timestamp may precede the button's click event.
      seek(position + direction * Math.max(0, Math.min(120, now - last)) / 900);
      last = now;
      if (direction) frame = requestAnimationFrame(tick);
    }
    function play(sign: number) {
      cancelAnimationFrame(frame);
      if ((position === 0 && sign < 0) || (position === steps.length && sign > 0))
        seek(sign < 0 ? steps.length : 0);
      direction = direction === sign ? 0 : sign;
      last = performance.now();
      if (direction) frame = requestAnimationFrame(tick);
      describe();
    }
    slider.oninput = () => { cancelAnimationFrame(frame); direction = 0; seek(Number(slider.value)); };
    describe();
  }
  function toolAccess(current: Extract<ModelView, { mode: "tool" }>) {
    const checks = plan!.toolChecks!;
    if (checks.length > 1) {
      const select = document.createElement("select");
      select.setAttribute("aria-label", "Checked fastener");
      checks.forEach((check,i) => select.add(new Option(check.part,String(i))));
      select.selectedIndex = checks.indexOf(current.check);
      select.onchange = () => update({ ...current, check: checks[select.selectedIndex] });
      controls.append(select);
    }
    const tool = current.check.witness?.dimensions;
    if (tool?.swing) {
      const slider = document.createElement("input"), angle = document.createElement("output");
      slider.type = "range";
      slider.setAttribute("aria-label", "Wrench stroke");
      slider.value = String(100 * current.amount);
      slider.style.cssText = "width:106px;cursor:pointer;accent-color:var(--gold,#b37f20)";
      function label(fraction: number) {
        const value = (tool!.start + tool!.swing * fraction).toFixed(1) + "°";
        angle.textContent = value;
        slider.setAttribute("aria-valuetext", value);
      }
      label(current.amount);
      slider.oninput = () => {
        view = { ...current, amount: Number(slider.value)/100 };
        label(view.amount);
        change(view);
      };
      controls.append(slider,angle);
    }
    button("Reset view", () => update(null));
    note.textContent = current.check.message;
    const decision = current.check.decision;
    if (decision) {
      const details = document.createElement("details");
      details.style.cssText = "text-align:left;max-width:440px;max-height:200px;overflow:auto;margin-left:auto";
      const title = document.createElement("summary");
      title.textContent = decision.inventory + " · " + decision.alternatives.length + " tool positions checked";
      title.style.cssText = "cursor:pointer;font-weight:600;padding:4px 0";
      details.append(title);
      function row(label: string, reason: string) {
        const line = document.createElement("div"), name = document.createElement("strong");
        name.textContent = label;
        line.style.cssText = "padding:4px 0;border-top:1px solid var(--border,#aea897)";
        line.append(name, document.createElement("br"), reason);
        details.append(line);
      }
      for (const change of plan?.orderChanges ?? []) {
        if (change.deferred === current.check.part) row("Remove " + change.movedFirst + " first", change.reason);
      }
      decision.alternatives.forEach((option, i) => {
        const pose = option.startDeg == null ? "" : " at " + option.startDeg + "°";
        row(option.name + pose + " · " + (i === decision.selectedIndex ? "Selected" : option.status), option.reason);
      });
      note.append(details);
    }
  }
  function render() {
    controls.replaceChildren();
    note.hidden = !view;
    note.style.display = view ? "block" : "none";
    button("Section", () => update(view?.mode === "section" ? null :
      { mode: "section", axis: 0, flip: false, amount: 0.5 }), view?.mode === "section");
    if (assembly) button("Explode", () => update(view?.mode === "explode" ? null :
      { mode: "explode", axis: "auto", amount: 0.48 }), view?.mode === "explode");
    if (assembly && plan) {
      const checks = plan.toolChecks;
      if (checks?.length) button("Tool access", () => update(view?.mode === "tool" ? null : {
        mode: "tool", axis: "auto", amount: 0.5, check: checks.find(c => c.status !== "Clear") ?? checks[0]
      }), view?.mode === "tool");
      if (plan.status === "Complete" && plan.steps.length) {
        button("Sequence", () => update(view?.mode === "sequence" ? null :
          { mode: "sequence", axis: "auto", amount: 1, plan }), view?.mode === "sequence");
      } else button("Sequence · " + plan.status, () => {
        update(null);
        note.hidden = false;
        note.style.display = "block";
        note.textContent = plan.message;
      });
    }
    if (!view) return;
    if (view.mode === "tool") return toolAccess(view);
    if (view.mode === "sequence") return sequence(view);
    const axes = document.createElement("select");
    axes.setAttribute("aria-label", "View axis");
    axes.style.cssText = "font:inherit;height:26px;background:var(--control-bg,#efece3);color:inherit;border:1px solid var(--border,#aea897)";
    if (view.mode === "explode") axes.add(new Option("Auto", "auto"));
    ["X", "Y", "Z"].forEach((axis, i) => axes.add(new Option(axis, String(i))));
    axes.value = String(view.axis);
    axes.onchange = () => {
      if (!view || view.mode === "sequence" || view.mode === "tool") return;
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
    note.textContent = "View only · " + (view.mode === "section" ? "Gold shows closed cuts" : "Illustrative layout · paths unchecked");
  }
  render();
  return () => { cancelAnimationFrame(frame); host.replaceChildren(); };
}
