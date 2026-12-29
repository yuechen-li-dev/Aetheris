"""One-shot Fusion exchange with local archives and no cloud upload or startup hook."""
import hashlib
import json
import math
from pathlib import Path
import traceback

import adsk
import adsk.core as core
import adsk.fusion as fusion


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def stats(body):
    if not body.isSolid:
        raise ValueError('A closed solid is required. Sew open sheets in the source CAD system.')
    p = body.getPhysicalProperties(fusion.CalculationAccuracy.VeryHighCalculationAccuracy)
    if not (p.volume > 0 and p.area > 0):
        raise ValueError('The attached solid returned invalid mass properties.')
    box = body.preciseBoundingBox
    return dict(volume=p.volume * 1000, area=p.area * 100,
                bounds=[v * 10 for pt in (box.minPoint, box.maxPoint) for v in pt.asArray()],
                centroid=[v * 10 for v in p.centerOfMass.asArray()], faces=body.faces.count)


def sample(manager):
    # Fusion's internal lengths are centimetres. Asymmetric placement exposes frame errors.
    point, vector = core.Point3D.create, core.Vector3D.create
    box = core.OrientedBoundingBox3D.create(point(0, 0, 0), vector(1, 0, 0), vector(0, 1, 0), 4, 2.6, .8)
    plate = manager.createBox(box)
    drill = manager.createCylinderOrCone(point(.6, .3, -1), .3, point(.6, .3, 1), .3)
    if not manager.booleanOperation(plate, drill, fusion.BooleanTypes.DifferenceBooleanType):
        raise ValueError('Fusion could not construct the sample bore.')
    return plate


def unit_mm(source):
    # SAT and SMT text headers store millimetres per model unit on line three.
    with source.open('rb') as stream:
        for _ in range(3):
            line = stream.readline(65537)
            if not line.endswith(b'\n') or len(line) > 65536:
                raise ValueError('Expected a three-line text SAT or SMT header.')
    try:
        scale = float(line.split()[0])
    except (ValueError, IndexError):
        scale = None
    if not scale or not math.isfinite(scale) or scale <= 0:
        raise ValueError('No positive mm per unit in the header. Specify units in the source CAD and re-export.')
    return scale


def translate(app, manager, folder, item, index, example):
    ext = item['format']
    if ext not in ('sat', 'smt'):
        raise ValueError('Expected a SAT or SMT input.')
    source = folder / f'{index}.{ext}'
    step = folder / f'{index}.step'

    if example:
        body = sample(manager)

        if source.exists() or not manager.exportToFile([body], str(source)):
            raise ValueError('Could not write the Fusion specimen. Prepare a new job.')
    sha = digest(source)
    if not example and sha != item['sha256']:
        raise ValueError('The input changed. Prepare a new job.')
    mm = unit_mm(source)
    bodies = manager.createFromFile(str(source))
    if bodies is None or bodies.count != 1:
        raise ValueError('Expected one body. Export a single SAT v7 or SMT solid.')
    body = bodies.item(0)
    # createFromFile exposes raw coordinates as centimetres even for SAT in mm.
    if mm != 10:
        matrix = core.Matrix3D.create()
        for axis in range(3):
            matrix.setCell(axis, axis, mm / 10)
        if not manager.transform(body, matrix):
            raise ValueError('Fusion could not apply the file unit scale.')

    if digest(source) != sha:
        raise ValueError('The input changed during translation.')
    if step.exists():
        raise ValueError('STEP already exists. Prepare a new job.')
    doc = app.documents.add(core.DocumentTypes.FusionDesignDocumentType)
    try:
        design = fusion.Design.cast(doc.products.itemByProductType('DesignProductType'))
        design.designType = fusion.DesignTypes.DirectDesignType
        attached = design.rootComponent.bRepBodies.add(body)
        if not attached:
            raise ValueError('Unable to transfer solid into the temporary design.')
        # Transient bodies can return zero mass properties even for closed solids.
        measured = stats(attached)
        writer = design.exportManager
        options = writer.createSTEPExportOptions(str(step), design.rootComponent)
        if not writer.execute(options) or not step.is_file():
            raise ValueError('Fusion STEP export failed. Check export availability in this edition.')
    finally:
        doc.close(False)
    return dict(index=index, sha256=sha, stepSha256=digest(step), mmPerUnit=mm, measured=measured)


def outbound(app, folder, item):
    source = folder / '0.input.step'
    native = folder / '0.f3d'
    step = folder / '0.step'
    sha = digest(source)
    if item['format'] != 'ap242' or sha != item['sha256']:
        raise ValueError('The staged AP242 changed. Prepare a new job.')
    if native.exists() or step.exists():
        raise ValueError('Outputs already exist. Prepare a fresh job.')

    def transfer(options, output, archive):
        doc = app.importManager.importToNewDocument(options)
        if not doc:
            raise ValueError('Fusion could not import the local file into a new document.')
        try:
            design = fusion.Design.cast(doc.products.itemByProductType('DesignProductType'))
            root = design.rootComponent
            bodies = list(root.bRepBodies)
            for occurrence in root.allOccurrences:
                bodies.extend(occurrence.bRepBodies)
            if len(bodies) != 1:
                raise ValueError('Expected exactly one solid. Export a single part.')
            measured = stats(bodies[0])
            writer = design.exportManager
            export = (writer.createFusionArchiveExportOptions(str(output)) if archive
                      else writer.createSTEPExportOptions(str(output), root))
            if output.exists() or not writer.execute(export) or not output.is_file() or not output.stat().st_size:
                raise ValueError(f'Fusion could not export {output.name}. Check local export availability.')
            return measured
        finally:
            doc.close(False)

    transfer(app.importManager.createSTEPImportOptions(str(source)), native, True)
    native_sha = digest(native)
    measured = transfer(app.importManager.createFusionArchiveImportOptions(str(native)), step, False)
    if digest(source) != sha or digest(native) != native_sha:
        raise ValueError('A file changed during translation.')
    return dict(index=0, sha256=sha, nativeSha256=native_sha, stepSha256=digest(step), mmPerUnit=10,
                measured=measured)


def constrain(root, uses, joints):
    # Occurrence attributes survive archive reload and distinguish repeated parts.
    driven = {j['child'] for j in joints}
    for name, occ in uses.items():
        occ.attributes.add('Aetheris', 'usage', name)
        if occ.isGroundToParent:
            occ.isGroundToParent = False
        occ.isGrounded = name not in driven
    for j in joints:
        a, b = uses[j['parent']], uses[j['child']]
        kind = j['kind']
        geometry = None
        if kind != 'Fixed':
            # Attach the axis to the parent so it follows an upstream moving joint.
            inv = a.transform2.copy()
            if not inv.invert():
                raise ValueError('Singular frame on ' + j['name'])
            frame = j['frame']
            sketch = a.component.sketches.add(a.component.xYConstructionPlane)
            sketch.name = j['name'] + ' axis'
            def point(t):
                p = core.Point3D.create(*[frame[i+12] / 10 + t * frame[i+8] for i in range(3)])
                p.transformBy(inv)
                return sketch.modelToSketchSpace(p)
            line = sketch.sketchCurves.sketchLines.addByTwoPoints(point(0), point(1))
            axis = line.createForAssemblyContext(a)
            geometry = fusion.JointGeometry.createByCurve(axis, fusion.JointKeyPointTypes.StartKeyPoint)
            sketch.isLightBulbOn = False
        spec = root.asBuiltJoints.createInput(b, a, geometry)
        along = fusion.JointDirections.ZAxisJointDirection
        if kind in ('Revolute', 'Wrist'):
            ok = spec.setAsRevoluteJointMotion(along)
        elif kind == 'Prismatic':
            ok = spec.setAsSliderJointMotion(along)
        elif kind == 'Fixed':
            ok = spec.setAsRigidJointMotion()
        else:
            raise ValueError('Unsupported joint ' + kind)
        if not ok:
            raise ValueError('Could not define ' + j['name'])
        joint = root.asBuiltJoints.add(spec)
        joint.name = j['name']
    native = {j.name: j for j in root.asBuiltJoints}
    for j in joints:
        ratio = j.get('ratio')
        if not ratio:
            continue
        spec = root.motionLinks.createInput(native[ratio['driver']], native[j['name']])
        # Fusion couples joint coordinates, including the moving planet spindle.
        # Keep the ratio exact when Fusion rounds persisted parameter expressions.
        divisor = math.gcd(abs(ratio['relative']), ratio['denominator'])
        spec.valueOne = core.ValueInput.createByReal(ratio['denominator'] // divisor)
        spec.valueTwo = core.ValueInput.createByReal(abs(ratio['relative']) // divisor)
        spec.isReversed = ratio['relative'] < 0
        link = root.motionLinks.add(spec)
        link.name = 'Drive_' + j['name']


def drive(root, joints, local):
    uses = {o.attributes.itemByName('Aetheris', 'usage').value: o for o in root.occurrences}
    native = {j.name: j for j in root.asBuiltJoints}
    if len(native) != len(joints):
        raise ValueError('Reopened joint count changed')
    links = {link.name: link for link in root.motionLinks}
    for j in joints:
        ratio = j.get('ratio')
        if not ratio:
            continue
        link = links['Drive_' + j['name']]
        if (link.isSuppressed or link.jointOne != native[ratio['driver']] or link.jointTwo != native[j['name']]
                or link.isReversed != (ratio['relative'] < 0)
                or abs(link.valueTwo.value / link.valueOne.value - abs(ratio['relative']) / ratio['denominator']) > 1e-8):
            raise ValueError(f"Motion link changed for {j['name']}: {link.jointOne.name} to {link.jointTwo.name}, "
                             f"values {link.valueOne.value}, {link.valueTwo.value}, reversed={link.isReversed}, "
                             f"suppressed={link.isSuppressed}, status={link.errorOrWarningMessage}")
    driven = {j['child'] for j in joints}
    if any(o.isGrounded != (name not in driven) for name, o in uses.items()):
        raise ValueError('Grounded occurrences changed')
    evidence = []
    for j in joints:
        joint = native[j['name']]
        motion = joint.jointMotion
        kind = j['kind']
        if (joint.occurrenceOne != uses[j['child']] or joint.occurrenceTwo != uses[j['parent']]
                or joint.isSuppressed or not {'Fixed': fusion.RigidJointMotion, 'Revolute': fusion.RevoluteJointMotion,
                                              'Wrist': fusion.RevoluteJointMotion,
                                              'Prismatic': fusion.SliderJointMotion}[kind].cast(motion)):
            raise ValueError('Reopened joint changed: ' + j['name'])
        observed = None
        if j['expected'] is not None:
            rotary = kind == 'Revolute'
            field = 'rotationValue' if rotary else 'slideValue'
            start = getattr(motion, field)
            goal = start + (math.radians(j['delta']) if rotary else j['delta'] / 10)
            setattr(motion, field, goal)
            adsk.doEvents()
            core.Application.get().activeViewport.refresh()
            if abs(getattr(motion, field) - goal) > 1e-8:
                raise ValueError(f"{j['name']} failed to drive: {getattr(motion, field)} vs {goal}, "
                                 f"parent ground {joint.occurrenceOne.isGroundToParent}, "
                                 f"rigid groups {joint.occurrenceOne.rigidGroups.count}, "
                                 f"motion {motion.objectType}")
            observed = {name: local(o.transform2) for name, o in uses.items()}
            setattr(motion, field, start)
            adsk.doEvents()
        evidence.append(dict(name=j['name'], kind=kind, observed=observed))
    return evidence


def assembly(app, path, request, data):
    import re
    folder = path.parent
    archive, receipt = folder / 'assembly.f3d', folder / 'fusion.json'
    defs = request['definitions']
    if (request['provider'] != 'fusion' or path.name != 'request.json' or not 2 <= len(defs) <= 256
            or digest(folder / 'assembly.step') != request['sourceSha256']):
        raise ValueError('Choose a staged Fusion assembly job.')
    if archive.exists() or receipt.exists():
        raise ValueError('Already translated. Prepare a fresh job.')
    counts = []
    for i, d in enumerate(defs):
        if not re.fullmatch(f'D{i:03}_' + r'[a-zA-Z0-9_]{0,60}', d['name']):
            raise ValueError('Invalid component name.')
        count = 1
        for child in d['children']:
            if not 0 <= child['definition'] < i:
                raise ValueError('Expected children before parents.')
            count += counts[child['definition']]
        if count > 4097 or bool(d['sha256']) == bool(d['children']):
            raise ValueError('Expected a part or a bounded group of components.')
        counts.append(count)

    def transform(values):
        # Firmament uses row vectors and mm. Fusion uses column vectors and cm.
        matrix = core.Matrix3D.create()
        for r in range(4):
            for c in range(4):
                matrix.setCell(r, c, values[c * 4 + r] / (10 if c == 3 and r < 3 else 1))
        return matrix

    def local(matrix):
        return [matrix.getCell(c, r) * (10 if r == 3 and c < 3 else 1)
                for r in range(4) for c in range(4)]

    def design(doc):
        return fusion.Design.cast(doc.products.itemByProductType('DesignProductType'))

    manager = app.importManager
    temp = fusion.TemporaryBRepManager.get()
    def solid(d):
        source = folder / (d['name'] + '.step')
        if digest(source) != d['sha256']:
            raise ValueError('Staged part changed: ' + d['name'])
        doc = manager.importToNewDocument(manager.createSTEPImportOptions(str(source)))
        if not doc:
            raise ValueError('Cannot import ' + d['name'])
        try:
            root = design(doc).rootComponent
            bodies = list(root.bRepBodies)
            for occ in root.allOccurrences:
                bodies.extend(occ.bRepBodies)
            if len(bodies) != 1 or not bodies[0].isSolid:
                raise ValueError('Expected a single closed solid in ' + d['name'])
            return temp.copy(bodies[0])
        finally:
            doc.close(False)

    uses = {}
    def populate(parent, d, parent_world):
        if d['sha256']:
            if not parent.bRepBodies.add(bodies[d['name']]):
                raise ValueError('Failed to place ' + d['name'])
        for use in d['children']:
            i = use['definition']
            placement = transform(use['local'])
            world = placement.copy()
            world.transformBy(parent_world)
            if i in shared:
                # Fusion applies the delta to the first occurrence in root space,
                # even when this instance belongs to another, rotated parent.
                component, original = shared[i]
                delta = original.copy()
                if not delta.invert() or not delta.transformBy(world):
                    raise ValueError('Invalid insertion transform for ' + defs[i]['name'])
                instance = parent.occurrences.addExistingComponent(component, delta)
                if not instance:
                    raise ValueError('Cannot reuse ' + defs[i]['name'])
            else:
                instance = parent.occurrences.addNewComponent(placement)
                comp = instance.component
                comp.name = defs[i]['name']
                shared[i] = (comp, world)
                populate(comp, defs[i], world)
            if d is defs[-1]:
                uses[use['name']] = instance
            if not instance.transform2.isEqualTo(placement):
                raise ValueError('Fusion misplaced ' + use['name'] + ': ' + str(local(instance.transform2)))

    observed = [None] * len(defs)
    def inspect(comp, i):
        if observed[i] is not None:
            if seen[i] != comp:
                raise ValueError('Duplicate definition: ' + comp.name)
            return
        seen[i] = comp
        children = []
        if comp.bRepBodies.count != int(bool(defs[i]['sha256'])):
            raise ValueError('Unexpected body count in ' + comp.name)
        measured = stats(comp.bRepBodies.item(0)) if comp.bRepBodies.count else None
        observed[i] = dict(name=defs[i]['name'], measured=measured, children=children)
        for occ in comp.occurrences:
            j = indices[occ.component.name]
            children.append(dict(name=occ.name, definition=j, local=local(occ.transform2)))
            inspect(occ.component, j)

    previous = app.activeDocument
    try:
        bodies = {d['name']: solid(d) for d in defs if d['sha256']}
        shared, seen = {}, {}
        indices = {d['name']: i for i, d in enumerate(defs)}
        doc = app.documents.add(core.DocumentTypes.FusionDesignDocumentType)
        try:
            product = design(doc)
            product.designType = fusion.DesignTypes.DirectDesignType
            populate(product.rootComponent, defs[-1], core.Matrix3D.create())
            if request['schema'] in ('aetheris.assembly/2', 'aetheris.assembly/3'):
                product.designType = fusion.DesignTypes.ParametricDesignType
                constrain(product.rootComponent, uses, request['joints'])
            app.activeViewport.fit()
            writer = product.exportManager
            if archive.exists() or not writer.execute(writer.createFusionArchiveExportOptions(str(archive))):
                raise ValueError('Fusion archive export failed.')
        finally:
            doc.close(False)
        sha = digest(archive)
        doc = manager.importToNewDocument(manager.createFusionArchiveImportOptions(str(archive)))
        if not doc:
            raise ValueError('Cannot reopen Fusion assembly.')
        try:
            inspect(design(doc).rootComponent, len(defs) - 1)
            evidence = drive(design(doc).rootComponent, request['joints'], local) if request.get('joints') else None
        finally:
            doc.close(False)
        if None in observed or sha != digest(archive):
            raise ValueError('Missing definitions or changed archive.')
        with receipt.open('x', encoding='utf-8') as stream:
            json.dump(dict(schema=request['schema'], requestSha256=hashlib.sha256(data).hexdigest(),
                           version=app.version, nativeSha256=sha, definitions=observed, joints=evidence),
                      stream, indent=2, allow_nan=False)
        return 1, 1
    finally:
        if previous and previous.isValid:
            previous.activate()


def process(app, path):
    data = path.read_bytes()
    request = json.loads(data.decode('utf-8-sig'))
    if request.get('schema') in ('aetheris.assembly/1', 'aetheris.assembly/2', 'aetheris.assembly/3'):
        return assembly(app, path, request, data)
    sending = request.get('direction') == 'out' and request.get('schema') == 'aetheris.exchange/2'
    incoming = request.get('direction', 'in') == 'in' and request.get('schema') == 'aetheris.exchange/1'
    if not (sending or incoming) or request.get('provider') != 'fusion' or path.name != 'request.json':
        raise ValueError('Choose request.json from an Aetheris Fusion job.')
    items = request['items']
    if sending and (len(items) != 1 or request['sample']):
        raise ValueError('Choose an outbound job for one AP242 part.')
    if not 1 <= len(items) <= 64:
        raise ValueError('Expected between 1 and 64 inputs.')
    folder = path.parent
    receipt = folder / 'fusion.json'
    if receipt.exists():
        raise ValueError('This job has already run. Qualify it or prepare a new job.')
    manager = fusion.TemporaryBRepManager.get()
    report = dict(schema='aetheris.fusion/2' if sending else 'aetheris.fusion/1',
                  requestSha256=hashlib.sha256(data).hexdigest(), version=app.version,
                  capabilities=dict(read=hasattr(manager, 'createFromFile'),
                                    sample=hasattr(manager, 'exportToFile'),
                                    step=hasattr(fusion.ExportManager, 'createSTEPExportOptions')), items=[])
    previous = app.activeDocument
    try:
        for i, item in enumerate(items):
            try:
                result = (outbound(app, folder, item) if sending
                          else translate(app, manager, folder, item, i, request['sample']))
            except Exception:
                result = dict(index=i, error=traceback.format_exc())
            report['items'].append(result)
    finally:
        if previous and previous.isValid:
            previous.activate()
    with receipt.open('x', encoding='utf-8') as stream:
        json.dump(report, stream, indent=2, allow_nan=False)
    return sum('error' not in item for item in report['items']), len(items)


def run(context):
    app = core.Application.get()
    try:
        picker = app.userInterface.createFileDialog()
        picker.title = 'Choose an Aetheris exchange request'
        picker.filter = 'Aetheris exchange (request.json);;All files (*.*)'
        if picker.showOpen() != core.DialogResults.DialogOK:
            return
        path = Path(picker.filename)
        good, total = process(app, path)
        app.log(f'Aetheris Exchange: {good}/{total} translated. See {path.parent / "fusion.json"}')
        if good != total:
            app.userInterface.messageBox(f'{good}/{total} translated. See fusion.json in the job folder for details.')
    except Exception:
        app.userInterface.messageBox(traceback.format_exc(), 'Aetheris Exchange')
