# Firmament argument provenance

Feature applications report their authored arguments, overrides, defaults, and
typed record Pattern rows. Defaults and local bindings retain the inputs that
feed them. A delegated call carries those origins into its terminal
construction. Static captures are reported against their lexical declarations.
Template specialization records enclosing parameter captures when it substitutes
them into a Feature.

Feature and family binding diagnostics highlight the offending input when its
authored span is available. A family requirement reports the relevant inputs,
including inputs reached through defaults. The support-span footprint
diagnostic identifies the failing instance and the recipe fields contributing
to its center, extent, and support. The CLI and browser language responses
carry the application identity and input list.

The regression witnesses cover a typed override, a derived family failing
`Require`, scoped captures and shadowing, and a keyed row passed through a
delegated recipe. Successful recipe and family rewrites still compare their
emitted STEP with an explicit application.

The CLI and the built WebAssembly runtime both located the invalid `31deg`
override in the `heavy` application. The CLI's family report located the
`-30mm` width override and retained the existing requirement error code.
The focused compiler suite passed 136 tests, and the SDK suite passed 21 tests.
The full Release lane passed with 7236 tests passed, 2 skipped, and zero failures.
