# Templates: typed engineering specialization

Firmament Templates do not render text, documents, web pages, or source files. They specialize typed engineering models at compile time.

The useful mental model is generic engineering programming: one finite definition accepts typed parameters, checks admissibility, and becomes an ordinary concrete Firmament declaration before geometry or another domain artifact is materialized. Firmament borrows that mental category from C++ templates, but intentionally omits arbitrary recursive metaprogramming, macros, open-ended algorithms, and C++-style instantiation machinery.

## Canonical syntax

Angle brackets are mandatory in canonical V2 source. A product-family Template declares parameters before its output declaration:

```firmament
Template<Width: Length, Height: Length, Thickness: Length>
Struct MountingPlate {
    Require Positive => Width > 0mm && Height > 0mm && Thickness > 0mm
    Box Plate { Size: [Width, Height, Thickness] }
}

Struct StandardPlate = MountingPlate<Width: 80mm, Height: 50mm, Thickness: 8mm>
```

The complete build-qualified version is [`generic-mounting-plate.firmament`](../../../fixtures/Canonical/Templates/generic-mounting-plate.firmament).

The explicit output keyword is significant: current Templates specialize `Struct`, `Model`, `Concept Struct`, `Panel`, `SheetMetal`, `Profile`, `ProfileDelta`, or module-owned `Subassembly` declarations. It is not inferred from the body.

A typed Subassembly export is specialized through an Inventory occurrence:

```firmament
Template<config: CylinderConfig>
Subassembly CylinderUnit {
  // Local Concept layout, Parts, Interfaces, Mates and public ports.
}
```

This is a definition fragment. Its consuming project supplies `CylinderConfig`
and instantiates `Units.cylinder<config: config>` through an Assembly occurrence;
see [Inventory](inventory.md). In the document that declares it, use it by name:
`<Assembly Left = CylinderUnit<config: config>>`. Units may contain other units, but
a unit cannot place itself. A unit can take
[any part that meets a contract](declared-parts.md#a-unit-for-any-part). The existing one-parameter legacy Assembly Template
form remains compatible. This pass does not broaden it into a new generic syntax.

Product Template names have lexical scope. A Model-local definition shadows a
document definition, sibling scopes remain private, and duplicate names in one
scope reject. Nested applications resolve where the Template was defined.
Host metadata and host invocation expose document-level product Templates, or
Templates in the single Model used as a module container by existing libraries.
They do not merge private definitions from sibling Models.
Record, Static and Table declarations now use the same lexical ownership. A local
Record shadows its enclosing name while retaining a distinct nominal type;
sibling-private data is invisible. Defaults resolve in the definition scope and
explicit arguments in the caller scope. The geometry operations remain unchanged.

A part built by another CAD tool can be a [family](declared-parts.md#families) too.

Use a [Feature recipe](../reference/language/reuse.md#feature-a-typed-recipe)
when a record Pattern produces one hole or slot per element. The
[four-hole Pattern](../../../fixtures/Canonical/Patterns/four-hole-pattern.firmament)
is a complete example.

Compatible hole and slot Patterns using the old feature-Template spelling
emit a migration warning. Run `aetheris migrate-feature-templates part.firmament`
to preview a mechanical part rewrite. Add `--write` to apply it after the command verifies
identical STEP output and Pattern identities.

`Template<>` is valid. It exists for uniform specialization and compatibility, but a declaration with no variable engineering input is usually clearer as an ordinary `Struct`.

## Parameters

`Options` and `Enum` define the same finite nominal choice type. Preferred
`match` selects one result; legacy `Match` remains accepted. Every Enum case,
or both Bool cases, must occur exactly once, and all arms must bind names and
produce the same type before selection. Unknown, duplicate and missing cases
reject even in an unselected arm. Only the selected value is evaluated.

A typed choice may travel through a scalar Static, a Record, a Template parameter
or default, and a Feature parameter or local. Record results must retain the same
nominal Record type; identical fields do not make unrelated Records interchangeable.
Arms may be separated by newlines or semicolons. Toleranced selections preserve
the selected requirement's allowance and provenance through the existing typed
transport; PMI still requires an explicit projection.

```firmament
Options PlateSize { Compact Standard }
Template<size: PlateSize = Standard,
         width: Length = match size { Compact => 40mm; Standard => 80mm }>
Struct PlateFamily {
    Box stock { size: [width, 20mm, 5mm] }
}
Struct Plate = PlateFamily<size: Compact>
```

`Set<T>` contains all entries at once for Pattern; it does not replace choices.
See the working
[`table-driven-mounting-plate.firmament`](../../../fixtures/Canonical/Templates/table-driven-mounting-plate.firmament)
for enum-valued Record data, and [Writing Firmament](../reference/language/data-and-choices.md#choices-options-and-match)
for the expression contract and the bounded legacy numeric Pattern-source selector.
A match expression does not execute arbitrary declaration blocks or admit new
geometry capabilities. Static Enum values use an explicit nominal type annotation,
such as `Static size: PlateSize = Compact`.

Scalar `Static` bindings and typed Record fields can carry
[typed tolerances](pmi.md#project-a-compile-time-tolerance). Scalar or whole-Record
Template arguments preserve nominal value, dimensional type, allowance and
original-source provenance through nested specialization. Checked `with`
overrides replace individual requirements. Scalar defaults use the same typed
value binder. Features can accept either the scalar field or the whole typed
Record; direct local aliases retain the allowance. Arithmetic retains the
documented nominal-only policy and warns when it drops an allowance.
This does not grant arbitrary scalar environments to every material domain or
implement tolerance-stack arithmetic. See the complete
[Record/Template/Feature example](../reference/language/requirements.md#tolerances).

Value parameters use `Name: Type`. Defaults use `Name: Type = Value`.
Length and angle arguments accept scientific notation with units, such as
`1e-4mm` and `9e-5deg`. A real semantic/type parameter is explicit:

```text
Template<type TBody satisfies PrismaticBody, Width: Length, Variant: BracketVariant = Standard>
Struct BracketFamily {
    // existing construction
}
```

`type TBody satisfies PrismaticBody` is not an ordinary string-valued choice. The binder verifies that the supplied declaration satisfies the named language `Concept`. All other current parameters are typed compile-time values.

| Parameter kind | Preview 3 | Declaration | Checking and defaults | Forge.Host |
|---|---|---|---|---|
| `Length` | Supported | `Width: Length` | `mm`; defaults supported | dimension `length`, unit `mm` |
| `Angle` | Supported | `Draft: Angle` | `deg`; defaults supported | dimension `angle`, unit `deg` |
| integer | Supported | `Count: Int` | integer literal; defaults supported; lowercase alias accepted | JSON integer |
| number | Supported | `Ratio: Float` | finite numeric literal; defaults supported; lowercase alias accepted | JSON number |
| boolean | Supported | `Enabled: Bool` | `true` / `false`; defaults supported; lowercase alias accepted | JSON boolean |
| string | Supported | `Label: String` | quoted literal; defaults supported | JSON string |
| enum choice | Supported | `Variant: BracketVariant` | declared cases; defaults supported | allowed values listed |
| `Record` | Supported | `Spec: BracketSpec` | immutable `Static` value; nested fields checked | JSON object and field schema |
| `ImportedStep` | Supported at host seam | `Source: ImportedStep` | typed host resource token | transported as a host resource |
| `ProfilePath` | Supported in the profile-delta lane | `Owner: ProfilePath` | qualified semantic path | typed string boundary |
| semantic/type parameter | Supported | `type T satisfies Concept` | language Concept conformance; no default | category and constraint exposed |
| material reference | Not a distinct Template type | use a supported semantic material identity in the consuming domain | resolution stays in Firmament/Forge/C# | no catalog query surface |
| arrays/lists | Not a direct product-Template parameter | consume finite `Static` arrays through recipe Patterns | element Record checked | not exposed as a parameter |
| `Table` | Not a direct parameter | select a row into a `Static Record` first | key and row checked | selected Record can cross the host seam |
| `Force` and other quantities | Not supported by the generic binder | — | `Length` and `Angle` are the admitted dimensions | — |
| `Profile`, feature kind, or Template | Not supported as generic parameters | — | no higher-order Templates | — |

This matrix describes the compiler today. It is not a roadmap.

## Records, `with`, Static, Tables, and Patterns

`Record` defines grouped engineering-data shape. `Static` binds immutable compile-time data. `with` derives a new Record value by replacing checked fields; it is neither inheritance nor mutation. A keyed `Static Table` is finite engineering data, and a Table lookup produces a Record that can be passed to a Template. `Set<T>` is the source-ordered named form for finite immutable data; arrays remain the anonymous form. `Pattern ... Over` expands either compatible source through the existing finite semantic feature route.

```text
Record EnclosureSpec {
    Width: Length
    Height: Length
    WallThickness: Length
}

Static Desktop: EnclosureSpec = EnclosureSpec {
    Width: 180mm
    Height: 60mm
    WallThickness: 1.5mm
}

Static Rugged = Desktop with {
    WallThickness: 2mm
}
```

The coherent flow is: Records, Static values, and Tables define finite data; `with` derives configurations; a Template specializes from them; a `Require` in a Record rejects inadmissible data, and one in a Template inadmissible combinations; Pattern expands finite features; the resulting ordinary declaration follows the normal compiler and materializer path.

The [motor plate family](../../../fixtures/Canonical/Templates/motor-plate-family.firmament) keeps its
[rules with the data](../reference/language/data-and-choices.md#rules-of-a-record): a catalog row that
breaks one is refused at that row.

### Select a catalog row and retain overrides

In the [table-driven mounting plate](../../../fixtures/Canonical/Templates/table-driven-mounting-plate.firmament),
the `Standard` field chooses a width and height together. To use the larger
blank and keep the thickness independent, change the derived specification
and its application to the following.

```firmament
Static ThickLarge = BaseSpec with {
    Standard: PlateStandards[Large]
    Thickness: 10mm
}
Struct Plate = PlateTemplate<Spec: ThickLarge>
```

The same lookup works in a Record literal, a `with` field or a named
`Static`. The selected row must have the field's declared Record type.
Passing a Record to a Template still uses a named Static. Integer selectors
are zero-based row indices. String and enum keys select rows by value.

Run `aetheris inspect part.firmament --json` and find the instance in
`templateControls`. The language outline exposes the same controls per node.

- `presets` gives each selection's parameter path, owning Static node, current
  row, selector span and typed options. Each option lists the Table cells.
- `values` gives effective field values after overrides, their origins,
  numeric units and inferred bounds. An omitted computed default follows
  its driver. Only editable numeric literals appear in `inputs`.
- `issues` identifies violated bounds. The compiler also checks requirements
  that cannot be expressed as a range.

For a literal selector, send `setTablePreset` to the language edit service.
Use the preset's `owner` as `node`, its `path` as `field`, its `selectorSpan`
as `span` and the option's exact `selector` as `value`. The operation replaces
only the selector. **All consumers of that Static see the change.** To vary
one part independently, send `setInstancePreset` with the **instance ID**
as `node` and the same field, span and selector. For a named argument bound
to a local Static, the editor copies the declarations along the selected
path, keeps any `with` overrides and redirects only that argument. Try the
[two brackets](../../../fixtures/Regression/Reuse/preset-stack.firmament)
with `Stack/Stack/Lower`, field `Spec` and selector `Large`.
Computed selectors are read-only here. Rebuild the edited source before
applying it.

### Check what survives a preset change

Run `aetheris preset` on the [hinge](../../../fixtures/Regression/Reuse/preset-hinge.firmament)
to list selectable rows. The second command previews a wider bracket and
checks its machining operations with the [example shop](../../../fixtures/Canonical/CNC/shop.firmament).
Run these commands from the repository root.

```sh
aetheris preset fixtures/Regression/Reuse/preset-hinge.firmament
aetheris preset fixtures/Regression/Reuse/preset-hinge.firmament --owner Selected --field Spec --value Large --cam Hinge.Bracket --shop fixtures/Canonical/CNC/shop.firmament --json
```

Each choice names the owning Static, parameter path and exact selector.
Replace `Large` with `Loose` to see the press fit fail even though the same
hole, PMI and drill operation still exist. The report includes the assembly
compiler's fit diagnostic. Both commands leave the file untouched. On
success, `edit` is a replacement in the original source, measured in UTF-16
code units. Apply it only to the same revision. A refusal returns no edit.

In [the index plate](../../../fixtures/Regression/Reuse/preset-index-plate.firmament),
choosing `Three` removes two hole walls and two drill targets. Resolve their
consumers before adopting the smaller pattern. A preset preview conservatively
checks all published construction faces, even faces without a known consumer.

- `Preserved` means the same semantic target resolved. Its face number,
  dimensions or position can change. Face numbers are local to one built
  part. The occurrence path distinguishes repeated parts.
- `Added` records a new target. `Missing`, `Retargeted` and `Unresolved` block
  the edit. Check compiler diagnostics first if either build failed.
- Give both `--cam` and `--shop` to regenerate and bind a review setup for
  one occurrence, or use `--cam part` for a standalone model. Omit both
  to skip machining. A preserved operation still needs fresh toolpaths,
  stock verification and shop review before posting.

Replay covers local template selections, supported face-associated part
PMI and ordinary assembly parts, mates and measured contacts. It cannot
prove persistence for arbitrary imported or unnamed surfaces, edge-only
dimensions, manually edited CAM jobs or external template catalogs.

## Concepts and Require

A language `Concept` names a compile-time requirement. Structural Concepts specify
typed members and can compose other contracts. Predicate Concepts return Bool;
record-shaped requirement bundles label several predicates and require every
field to pass. A named [Instance](../reference/language/requirements.md#contract-instances)
supplies the members of a structural contract. The older typed spelling
`Concept Struct Name: Contract` remains valid. Forge runtime descriptors
are separate from these compile-time declarations.

Parameter types own structural and dimensional checking. Records own grouped data shape. Concepts own semantic conformance. `Require Name => BooleanExpression` owns specialization-specific admissibility. A failed `Require` stops specialization before geometry materialization and records the named check in specialization provenance.

Use `Require dimensions => PlateRequirements(width, height)` to apply a predicate
or bundle after argument binding. The same Boolean requirement syntax works in a
native mechanical Model. Comparisons, bounded Boolean combinations and dimensional
arithmetic use the shared AST; unapplied definitions are checked for type errors.
See the complete [requirement and bundle example](../reference/language/requirements.md#conditions-concept-and-require).
This is not a runtime script or a general constraint solver. Scalar inputs retain
their dimensional type; tolerances contribute nominal values rather than an
interval proof. Record fields can supply scalar arguments; whole Record and shape
predicate parameters are not admitted.

The established `Require Name { Actual: ... Expected: ... Tolerance: ... }` is a
different, domain-owned dimensional constraint used by projected PMI. It retains
its existing checking and projection path; it is not reinterpreted as a predicate
bundle. See [PMI](pmi.md).

### Read a limit from a Concept

The [spur gear family](../../../fixtures/Regression/Reuse/gear-constraints.firmament)
requires `bore + 2 * wall <= moduleSize * (teeth - 2.5)` and limits the tooth
count to 17 through 80. With a 2 mm module and a 3 mm wall, 18 teeth allow
a 25 mm bore under this rule. A 26 mm bore requires at least 19 teeth if
the other inputs stay fixed. This relationship belongs to this family.

The outline holds the other independent inputs fixed, recomputes dependent
defaults and isolates one input at a time. It follows named Concept calls,
conjunctions, addition, subtraction, multiplication by a known factor and
division by a known nonzero value. Strict inequalities retain open endpoints.
Integer suggestions round inward. Disjunctions, products of two expressions
that both vary with the input, and divisors that depend on it do not yield
slider bounds. Parameter limits describe individual checks. They cannot
guarantee that the resulting solid builds or that a design is manufacturable.

## DFM policy families

Use a `Record` for the input data a product family accepts. Bind defaults with `Static` and derive alternatives with `with`. Inside the product Template, publish the values the manufacturing checks need as an `Instance` of the policy Concept. The examples below use the equivalent typed `Concept Struct` spelling.

Canonical policy contracts are `CncManufacturingPolicy`, `FdmManufacturingPolicy`, `AdditiveManufacturingPolicy`, and `SheetMetalManufacturingPolicy`. The CNC and additive contracts are consumed by the existing DFM enforcement paths. CNC Pocket policy precedence is explicit: a Pocket-local `MinimumFloorThickness` wins, then the canonical CNC policy's floor value, then its wall value. FDM and sheet-metal policy structs are typed portable family data for their consuming domains.

Copy-ready, CLI-validated ports of the historical policy examples are:

- [`cnc-dfm-policy.firmament`](../../../fixtures/Canonical/Templates/cnc-dfm-policy.firmament)
- [`fdm-dfm-policy.firmament`](../../../fixtures/Canonical/Templates/fdm-dfm-policy.firmament)
- [`sheet-metal-dfm-policy.firmament`](../../../fixtures/Canonical/Templates/sheet-metal-dfm-policy.firmament)

### Checks on the built part

Two policy members are checked on the finished body, after every feature and finish has been applied. A policy that does not declare a member is not checked against it.

- `MinimumFeatureSize: Length` (any policy contract): every face must be at least this wide, measured as twice its area over its perimeter (a strip's width, a disk's radius), and every edge at least this long. A violation fails the build with `firmament-v2-dfm-feature-below-process-resolution`, naming the face or the faces an edge joins.
- `MinimumToolRadius: Length` (`CncManufacturingPolicy`): besides holes, every concave cylinder, sphere and torus face (a bore, a pocket's inside round, a concave fillet) must have a radius at least this large. A torus is judged by its tube radius. A violation fails with `firmament-v2-dfm-concave-radius-below-tool-radius`.

A `Model` document publishes a policy as a top-level `Concept Struct` that claims the contract:

```firmament
Concept CncManufacturingPolicy {
    MinimumToolRadius: Length
    MinimumFeatureSize: Length
}

Concept Struct Shop: CncManufacturingPolicy {
    MinimumToolRadius: 0.5mm
    MinimumFeatureSize: 0.05mm
}

Model Part { ... }
```

These checks matter near a finish's limits. A round traced close to the largest radius its faces allow is exact and smooth, but it can leave a sliver of the original face only microns wide. That is correct geometry, but CAM toolpaths, meshing and inspection probes cannot use it. Without a policy the sliver builds, which suits geometry studies and kernel benchmarks. With a policy it is rejected, which is what a part needs. When a finish would leave such a sliver, model the intended shape directly: for example, trace a hemisphere instead of a sphere cap rounded almost away.

Persisted lowercase `template<CNC>`, `template<FDM>`, `template<Additive>`, and `template<SheetMetal>` sources remain compatibility inputs. When a canonical typed policy is present it is authoritative; new source should not emit the lowercase form.

## Termination and composition

Templates may not recursively specialize themselves, directly or through a cycle. Nested specialization is only useful when it is acyclic and lowers to the admitted concrete declarations; Templates are not first-class values, cannot be passed as parameters, and have no higher-order or recursive programming surface.

The practical complexity ceiling is deliberate:

- Use Firmament for finite declarative product families, typed configuration, dimensional checks, bounded semantic choice, and deterministic repetition.
- Use C# or Forge for algorithms, external I/O, material-database queries, joins/grouping, large search or optimization, and open-ended computation.

Firmament has no `Select`, `Where`, `GroupBy`, joins, query comprehensions, SQL surface, or arbitrary source generation. C# stays C#.

## Output boundary

The modern generic specializer admits `Struct`, `Model`, `Concept Struct`, `Panel`, `SheetMetal`, `Profile`, and `ProfileDelta` output declarations. Persisted finite feature Templates still admit their existing outputs. Author new record Patterns with a Feature recipe for hole and capsule-slot results. Templates can thereby influence existing geometry, Sheet Metal, semantic PMI inputs, and an Analysis contained in an admitted concrete model, but Preview 3 has no separate generic FEA or Drawing output contract and no new PMI feature kinds.

`Struct`, `Compose`, and `Modify` keep their ordinary meanings after specialization: `Struct` owns construction intent, `Compose` creates an admitted profile-based body, and `Modify` applies admitted post-construction semantic features. Template is not a geometry subsystem.

## Forge.Host

Protocol v1 keeps stable IDs such as `Standard.SheetMetal.ElectronicsEnclosure` separate from display signatures such as `ElectronicsEnclosure<Spec: EnclosureSpec>`. `ListTemplates` discovers stable IDs. `DescribeTemplate` exposes the signature, output kind, parameter category, units/dimensions, required/default state, enum cases, nested Record fields, named `Require` constraints, documentation, and artifacts. `InvokeTemplate` binds language-neutral values and returns deterministic artifacts and specialization identity; it never exposes compiler AST nodes.

Syntax cleanup therefore does not rename a public Template. See [Template engineering examples](template-examples.md) and the [Forge Host guide](../forge/interop.md).

Generic Profile output and bounded Point3 parameters are demonstrated in [source-owned guitar authoring](source-owned-guitar-authoring.md). Local guide names are specialization-owned; semantic Loop spans are preserved. Profiles are not higher-order Template arguments.
