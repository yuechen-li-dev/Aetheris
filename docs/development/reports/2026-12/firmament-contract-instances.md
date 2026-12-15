# Named contract instances and field variants

A bare `Struct` already defines reusable construction. A named
`Instance` supplies a structural Concept or a domain contract. Open layouts
keep `Concept Struct` and existing typed declarations still compile.
The [language guide](../../../public/reference/language/requirements.md#contract-instances)
explains which form to choose.

The parser gives the new spelling the same declaration shape and keeps
the original token span. The data binder resolves same-scope variants,
retains expressions in field order and applies named overrides before
normal specialization and contract checking. Template family variants
continue to override Template arguments. Inherited expressions run in the
derived instance, so changing the tool recalculates a pass based on its
diameter. Whole-field overrides and chains of up to 64 declarations are
supported. No inheritance or runtime mutation is involved.

## Checks

- The [variant plate](../../../../fixtures/Canonical/Concepts/instance-variant.firmament)
  starts with 60 mm wide bounds. The family supplies 80 mm. CLI measurement
  returned X limits of −40 and +40 mm. Both spellings emitted the same
  STEP text as the [direct design](../../../../fixtures/Canonical/Templates/generic-mounting-plate.firmament).
- A plate job changed the projection to 26 mm and then changed the slot
  to 5. Its controller output selected T5. Changing the pass from a 6 mm
  tool to a 4 mm tool gave a 1 mm step-down and 1.2 mm step-over.
  An angular projection was rejected at the authored override.
- The [bearing mount study](../../../../fixtures/Canonical/CNC/bore-capabilities.firmament)
  derives an assembly from the consuming job and a second capability from
  the first. Compared with the earlier explicit declarations, the setup,
  removal, inspection, capability decision, verification and controller
  records all matched. The controller file was byte-identical with SHA-256
  `da5a641cd6ffd11f5df80926c1c89079e96812035857e86cca9d56a0d57f9ce9`.
- The tests reject a wrong member type even on an unused variant, duplicate
  and unknown fields, an unrelated contract, cycles, missing sources,
  untyped instances and confusion between a Record and a contract.
