// Compiled inside a scratch copy of SCX's test scorer module. Use its case
// loader and coincident-region sampler. Do not call its grader or read truth.
pub fn export(path: &std::path::Path, dest: &std::path::Path) {
    use std::io::Write;
    let case = crate::case::load(path).unwrap();
    assert!(!crate::case::YANG_DATA.contains(&case.id.as_str()));
    let [a,b] = &case.sides;
    let tol = Length::from_mm(TOL);
    let accuracy = Accuracy::new(tol).unwrap();
    let resolution = Resolution::new(tol).unwrap();
    let within = scx_num::units::coincident(resolution, accuracy, accuracy);
    let mut file = std::io::BufWriter::new(std::fs::File::create(dest).unwrap());
    let start = Instant::now();
    let answer = intersect(&a.surface, &a.extent, &b.surface, &b.extent, [accuracy; 2],
        resolution, within, &mut Budget::new(BUDGET), &Stop::new());
    let ms = start.elapsed().as_secs_f64() * 1000.;
    let answer = match answer {
        Ok(result) => result,
        Err(e) => {
            writeln!(file, r#"{{"status":-1,"status_name":{:?},"time_ms":{},"curves":[]}}"#, e.name(), ms).unwrap();
            return;
        }
    };

    let geometry = output_of(&answer, &case);
    const STEPS: usize = 4000;
    write!(file, r#"{{"status":1000,"time_ms":{},"points":{:?},"curves":["#, ms, geometry.points).unwrap();
    let mut comma = "";
    let mut emit = |xyz: Vec<P3>, branch: Option<&Branch>, kind: &str| {
        write!(file, r#"{}{{"xyz":{:?},"type":"{}""#, comma, xyz, kind).unwrap();
        comma = ",";
        // Closed forms return xyz only. Do not invent parameter traces for them.
        if let Some(b) = branch {
            for (i, side) in case.sides.iter().enumerate() {
                let mut uv = Vec::new();
                let mut lifted = Vec::new();
                let domain = b.curve.domain();
                for k in 0..=STEPS {
                    let t = if k == STEPS { domain.max() } else {
                        domain.min() + (domain.max() - domain.min()) * k as f64 / STEPS as f64
                    };
                    let p = b.pcurves[i].point(t);
                    let q = side.surface.point(p);
                    uv.push([p.x,p.y]);
                    lifted.push([q.x,q.y,q.z]);
                }
                write!(file, r#","uv{0}":{1:?},"s{0}_at_uv":{2:?}"#, i+1, uv, lifted).unwrap();
            }
        }
        write!(file, "}}").unwrap();
    };
    match &answer {
        Answer::Closed(Intersection::Pieces { curves, .. }) => {
            for c in curves {
                emit(sample_curve(&c.curve, c.span.min(), c.span.max(), STEPS), None, "SECTION");
            }
        }
        Answer::Traced(t) => {
            for b in &t.branches {
                let d = b.curve.domain();
                let curve = Curve::Nurbs(b.curve.clone());
                emit(sample_curve(&curve, d.min(), d.max(), STEPS), Some(b), "SECTION");
            }
        }
        _ => {}
    }
    for region in geometry.regions {
        emit(region, None, "REGION");
    }
    writeln!(file, "]}}").unwrap();
    file.flush().unwrap();
}
