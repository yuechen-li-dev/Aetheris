const $ = (id) => document.getElementById(id), fail = (m) => { $("wait").hidden = false; $("bar").hidden = true; $("note").textContent = m; };
const both = (n, v) => ({ [n + "_L"]: v, [n + "_R"]: v });
const FACES = {
  Neutral: {}, Smile: { Smile_L: .42, Smile_R: .36, Squint: .12 }, Grin: { Smile_L: .55, Smile_R: .5, UpperLipUp: .32, LowerLipDown: .2, JawOpen: .05, Squint: .2 },
  Smirk: { Smile_L: .55, Smile_R: .02, BrowOuterUp: .18, Squint: .15 }, Surprise: { BrowInnerUp: .7, BrowOuterUp: .6, EyesWide: .6, JawOpen: .25 },
  Anger: { BrowDown: .6, Sneer: .4, UpperLipUp: .28, LowerLipDown: .28, Squint: .2, JawOpen: .05 }, Sad: { BrowInnerUp: .6, Frown: .7, ChinRaise: .3, ...both("Blink", .18) } };
const SOUNDS = { rest: {}, ah: { JawOpen: .3, LowerLipDown: .12 }, ee: { Stretch: .3, ...both("Smile", .12), UpperLipUp: .16, LowerLipDown: .35, JawOpen: .06 }, oo: { Pucker: .42, Funnel: .35, JawOpen: .08 }, mm: { Press: .7, LipSuck: .1 }, eh: { JawOpen: .17, Stretch: .15, LowerLipDown: .2 }, ff: { LipSuck: .22, UpperLipUp: .2, JawOpen: .04 } };
const LINE = "mm ah rest ee eh oo rest ff ah mm eh rest oo ee ah mm rest".split(" ");

// Body sliders: each moves one or more joint angles on top of the chosen pose.
const side = (s, n) => ({ [`Raise ${n} arm`]: [-.4, 1.4, { [s + "uparm_ry"]: 1, [s + "uparm_rz"]: .75, [s + "clavicle_ry"]: .2 }], [`Swing ${n} arm`]: [-.8, 1.2, { [s + "uparm_rz"]: 1, [s + "uparm_ry"]: -.8 }], [`Bend ${n} elbow`]: [0, 1.7, { [s + "elbow_bend"]: 1 }], [`Lift ${n} leg`]: [-.5, 1.6, { [s + "upleg_rz"]: -1 }], [`${n === "left" ? "Left" : "Right"} leg out`]: [-.2, .8, { [s + "upleg_ry"]: -1 }], [`Bend ${n} knee`]: [0, 1.8, { [s + "knee_bend"]: 1 }] });
const JOINTS = { "Twist waist": [-.5, .5, { spine_twist0: 1, spine_twist1: 1 }], "Bend forward": [-.35, .8, { spine_bend0: 1, spine_bend1: .7 }], "Lean sideways": [-.4, .4, { spine_lean0: 1, spine_lean1: .6 }], ...side("l_", "left"), ...side("r_", "right") };

// The backdrop is the host's; the light entries only matter to models placed beside her.
const STUDIO = { id: "mara", backdrop: { kind: "studio", base: [.125, .135, .15], accent: [.50, .58, .68], intensity: 1, vignette: 1.1 },
  lighting: { ambient: .02, exposure: .8, sky: [.8, .9, 1], ground: [.35, .3, .27], hemisphere: .6, key: [-.55, .62, .63], keyColor: [1, .86, .73], keyIntensity: 3.2, fill: [.7, -.05, .5], fillColor: [.7, .8, 1], fillIntensity: .5, rim: [.7, .85, 1], rimIntensity: .6, selection: [1, .6, .1] },
  grid: { minor: [.4, .4, .4], major: [.6, .6, .6], minorOpacity: .1, majorOpacity: .2, majorStep: 5, targetCells: 12, maxLines: 20, extentScale: 1, offset: 0 } };

async function main() {
  if (!navigator.gpu) return fail("This needs WebGPU, which this browser doesn't offer. Try a current Chrome, Edge or Safari.");
  let Character, TelosHost, attachNavigation;
  try { [{ Character }, { TelosHost }, { attachNavigation }] = await Promise.all([import("./character.js"), import("./telos/host.js"), import("./telos/navigation.js")]); } catch (e) { return fail("The page's code didn't load: " + e.message); }
  const canvas = $("view"), stage = $("stage"); let mara, host;
  try { host = await TelosHost.create(canvas, (m) => { console.error(m); fail("The graphics card stopped the page: " + m); }); host.setPresentation(STUDIO); mara = await Character.join(host, (p) => { $("bar").value = p; if (p >= 1) $("note").textContent = "Setting up the graphics card"; }); }
  catch (e) { console.error(e); return fail(String(e.message).includes("adapter") ? "WebGPU is here, but it found no graphics card it can use." : "Mara couldn't load: " + e.message); }
  const names = mara.meta.names, camera = host.camera; camera.fov = 24; camera.near = 5; camera.far = 1400;
  const front = () => { const tall = stage.clientHeight > stage.clientWidth * 1.15; const long = document.querySelector("#styles [aria-pressed=true]").dataset.style === "long"; camera.target.set(0, long ? 155.2 : 159.3, 2); camera.up.set(0, 1, 0); camera.position.set(tall ? 6 : 16, long ? 157 : 160, (tall ? 94 : 74) * (long ? 1.22 : 1)); camera.update(); };
  const whole = () => { const a = stage.clientWidth / stage.clientHeight, d = Math.max(178, 104 / a) / (2 * Math.tan(camera.fov * Math.PI / 360)); camera.target.set(0, 98, 0); camera.up.set(0, 1, 0); camera.position.set(d * .34, 112, d * .94); camera.update(); };
  whole(); attachNavigation(canvas, camera, () => {}); $("front").onclick = front; $("whole").onclick = whole;

  // expression state: chosen face + speech + hand-set sliders, eased toward each frame
  const now = new Float32Array(names.length), manual = {}; let face = "Neutral", speech = -1, blinkAt = 1.5, pointer = [0, 0], glance = [0, 0], nextGlance = 0;
  const bar = $("faces"), pick = (n) => { face = n; for (const k in manual) delete manual[k]; names.forEach((s) => { $("s-" + s).value = FACES[n][s] ?? 0; }); [...bar.children].forEach((b) => b.dataset.face && b.setAttribute("aria-pressed", b.dataset.face === n)); };
  for (const n in FACES) { const b = document.createElement("button"); b.textContent = n; b.dataset.face = n; b.onclick = () => pick(n); bar.append(b); }
  const talk = document.createElement("button"); talk.textContent = "Talk"; talk.id = "talk"; talk.onclick = () => { speech = performance.now() / 1000; }; bar.append(talk);
  const label = (s) => s.replace(/_L$/, " left").replace(/_R$/, " right").replace(/([a-z])([A-Z])/g, "$1 $2").toLowerCase().replace(/^./, (c) => c.toUpperCase());
  for (const s of names) { const l = document.createElement("label"), i = document.createElement("input"); l.htmlFor = i.id = "s-" + s; l.textContent = label(s); Object.assign(i, { type: "range", min: 0, max: 1, step: .01, value: 0 }); i.oninput = () => { manual[s] = +i.value; }; l.append(i); $("sliders").append(l); }
  pick("Neutral");
  const calm = matchMedia("(prefers-reduced-motion:reduce)").matches;
  // pose state: how much of each pose is mixed in, plus the sliders
  const B = mara.meta.body, poseNames = Object.keys(B.poses), mix = Object.fromEntries(poseNames.map((n) => [n, n === "Relaxed" ? 1 : 0])), bend = {}, angles = new Float32Array(B.params.length), at = (p) => B.params.indexOf(p); let pose = "Relaxed";
  const takePose = (n) => { pose = n; for (const k in JOINTS) { bend[k] = 0; $("j-" + k).value = 0; } [...$("poses").children].forEach((b) => b.setAttribute("aria-pressed", b.textContent === n)); };
  for (const n of poseNames) { const b = document.createElement("button"); b.textContent = n; b.onclick = () => takePose(n); $("poses").append(b); }
  for (const [n, [min, max]] of Object.entries(JOINTS)) { const l = document.createElement("label"), i = document.createElement("input"); l.htmlFor = i.id = "j-" + n; l.textContent = n; Object.assign(i, { type: "range", min, max, step: .01, value: 0 }); i.value = 0; i.oninput = () => { bend[n] = +i.value; }; l.append(i); $("joints").append(l); }
  takePose("Relaxed"); const eased = {};
  const poseNow = (dt, t) => {
    let sum = 0; for (const n of poseNames) { mix[n] += ((n === pose ? 1 : 0) - mix[n]) * (1 - Math.exp(-dt * 4.5)); if (mix[n] < 5e-4) mix[n] = 0; if (mix[n] > .9995) mix[n] = 1; sum += mix[n]; }
    angles.fill(0); for (const n of poseNames) { const w = mix[n] / sum; if (w) B.poses[n].forEach((v, i) => { angles[i] += w * v; }); }
    for (const [n, [, , parts]] of Object.entries(JOINTS)) { eased[n] = (eased[n] ?? 0) + ((bend[n] ?? 0) - (eased[n] ?? 0)) * (1 - Math.exp(-dt * 9)); if (Math.abs(eased[n]) > 1e-4) for (const [p, k] of Object.entries(parts)) angles[at(p)] += eased[n] * k; }
    if (!calm) { const breath = Math.sin(t * 1.55); angles[at("spine_bend1")] -= .007 * breath; for (const s of ["l_", "r_"]) angles[at(s + "clavicle_ry")] += .006 * breath; angles[at("spine_lean0")] += .006 * Math.sin(t * .41); angles[at("r_elbow_bend")] += mix.Wave * .20 * Math.sin(t * 6.2); }
    return angles;
  };
  for (const b of document.querySelectorAll("#styles button")) b.onclick = () => { document.querySelectorAll("#styles button").forEach((o) => o.setAttribute("aria-pressed", o === b)); $("windrow").hidden = b.dataset.style !== "long"; };
  stage.addEventListener("pointermove", (e) => { const r = stage.getBoundingClientRect(); pointer = [(e.clientX - r.left) / r.width * 2 - 1, (e.clientY - r.top) / r.height * 2 - 1]; });

  const st = { yaw: 0, pitch: 0, roll: 0, gaze: [0, 0], light: 0, hair: 1, pose: new Float32Array(B.params.length), mix, sit: 0, width: 1, clump: .62, mouth: 0, fill: true }; let last = performance.now(), frames = 0, since = last, shown = 0, rate = 0;
  const query = new URLSearchParams(location.search), jaw = names.indexOf("JawOpen"), low = names.indexOf("LowerLipDown"), upr = names.indexOf("UpperLipUp");
  if (innerWidth < 700) $("hair").value = .5;
  function step(ms) {
    const dt = Math.min(.05, (ms - last) / 1000), t = ms / 1000; last = ms; const want = { ...FACES[face], ...manual };
    if (speech > 0) { const u = (t - speech) / .115, i = Math.floor(u); if (i >= LINE.length) speech = -1; else for (const [k, v] of Object.entries(SOUNDS[LINE[i]])) want[k] = Math.max(want[k] ?? 0, v); }
    if (!calm && t > blinkAt) { const u = (t - blinkAt) / .17, b = u < 1 ? Math.sin(u * Math.PI) ** .7 : 0; for (const s of ["Blink_L", "Blink_R"]) want[s] = Math.max(want[s] ?? 0, b); if (u >= 1) blinkAt = t + 1.6 + Math.random() * 3.6; }
    // lids travel with the eyeball: up with a raised gaze, down with a lowered one
    const up = Math.max(0, -st.gaze[1]), down = Math.max(0, st.gaze[1]); want.EyesWide = Math.min(1.2, (want.EyesWide ?? 0) + up * 2.6); for (const s of ["Blink_L", "Blink_R"]) want[s] = Math.max(want[s] ?? 0, down * 1.15);
    names.forEach((n, i) => { const k = n.startsWith("Blink") ? 45 : speech > 0 ? 20 : 9; now[i] += ((want[n] ?? 0) - now[i]) * (1 - Math.exp(-dt * k)); });
    // where the camera is around her head, and where the pointer is on top of that
    st.pose = poseNow(dt, t); st.sit = mix.Sit > .02 ? Math.min(1, mix.Sit * 1.02) ** 2 : 0;
    const S = st.seat ?? { d: [1, 0, 0, 0, 1, 0, 0, 0, 1], t: [0, 0, 0] }, p = camera.position, e = [0, 1, 2].map((r) => S.d[r * 3 + 1] * 162 + S.d[r * 3 + 2] * 6 + S.t[r]), to = [p.x - e[0], p.y - e[1], p.z - e[2]], [lx, ly, lz] = [0, 1, 2].map((c) => S.d[c] * to[0] + S.d[c + 3] * to[1] + S.d[c + 6] * to[2]), cy = Math.atan2(lx, lz), cp = Math.atan2(ly, Math.hypot(lx, lz)), follow = $("look").checked;
    if (t > nextGlance) { glance = [(Math.random() - .5) * .05, (Math.random() - .5) * .03]; nextGlance = t + .5 + Math.random() * 1.6; }
    const clamp = (x, m) => Math.max(-m, Math.min(m, x)), aim = follow ? [cy + pointer[0] * .30, -cp + pointer[1] * .20] : [0, 0], idle = calm ? [0, 0] : [Math.sin(t * .43) * .022 + Math.sin(t * .29) * .015, Math.sin(t * .51) * .012];
    const ease = (a, b, k) => a + (b - a) * (1 - Math.exp(-dt * k)); st.yaw = ease(st.yaw, clamp(aim[0] * .38, .34) + idle[0], 3); st.pitch = ease(st.pitch, clamp(aim[1] * .35, .14) + idle[1] + now[jaw] * .02, 3); st.roll = ease(st.roll, calm ? 0 : Math.sin(t * .37) * .012, 3);
    st.gaze = [ease(st.gaze[0], clamp(aim[0] - st.yaw + glance[0], .5), 22), ease(st.gaze[1], clamp(aim[1] - st.pitch + glance[1], .3), 22)];
    st.light = +$("light").value; st.hair = +$("hair").value; st.lofts = $("lofts").checked; st.wind = +$("wind").value; st.style = document.querySelector("#styles [aria-pressed=true]").dataset.style; st.mouth = now[jaw] + .5 * now[low] + .4 * now[upr];
    const w = stage.clientWidth, h = stage.clientHeight; host.resize(w, h, Math.min(devicePixelRatio || 1, 2, Math.sqrt(4.2e6 / Math.max(1, w * h)))); shown = mara.render(now, st, t);
    frames++; if (ms - since > 700) { rate = Math.max(1, frames * 1000 / (ms - since)); $("stats").textContent = `${Math.round(frames * 1000 / (ms - since))} frames a second, ${st.lofts ? (st.style === "long" ? mara.meta.long : mara.meta.hair).locks + " Aetheris lofts" : shown.toLocaleString("en-US") + " hairs"}`; frames = 0; since = ms; }
  }
  // Never queue more than two frames, and grow fewer hairs if the graphics card can't keep up.
  let waiting = 0, slow = 0, touched = false; $("hair").addEventListener("input", () => { touched = true; });
  const loop = (ms) => {
    if (mara.owner.stopped) return; requestAnimationFrame(loop); if (waiting >= 2) return;
    waiting++; step(ms); mara.owner.device.queue.onSubmittedWorkDone().then(() => { waiting--; });
    if (rate && !touched) { slow = rate < 28 ? slow + 1 : 0; rate = 0; if (slow >= 3) { slow = 0; $("hair").value = Math.max(.15, $("hair").value * .6); } }
  };
  $("wait").hidden = true; window.mara = { mara, host, camera, st, now, step, pick, names, takePose, front, whole, bend, eased, mix }; if (!query.has("still")) requestAnimationFrame(loop);
}
main();
