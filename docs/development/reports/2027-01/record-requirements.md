# Rules that belong to data

A `Require` in a Record now holds for every value of it. Before, a Record with one was not read as a Record at all, and each part
that used a catalog had to state the catalog's rules again.

[Public documentation](../../../public/reference/language/data-and-choices.md#rules-of-a-record)

## Where it came from

One table of motor faces was read by the CAD compiler and by an experimental C# generator that uses the same grammar. The data was
shared and the rule was not. The same experiment generated the walk and the rewriter of the syntax tree from its C# records, and
comparing those with the hand-written ones over the fixtures showed three places where the hand-written code leaves a child out.

## What changed

- `FirmamentRecordRequirements` checks named values, `with`, Table rows, Set entries and array elements where the data catalog is read, which
  every document kind does. The condition has the evaluator of a Template's `Require`. Types are checked once per Record with sample values.
- An enum case compares as `Enum.Case`. Template conditions still have no enum comparison.
- An assembly document checks its own data, also when no part uses it.
- `FirmamentSyntaxTraversal` visits both sides of `A meets B`. `FirmamentSyntaxRewriter`, `FirmamentSyntaxWriter` and the data binding keep
  a parameter's `within a..b`. No build was found that the omissions made wrong: ranges are lowered to requirements before they are bound.

## How it was checked

A rule that is always false was put into every Record with a Length field in the fixtures that build, one at a time: 88 of 88 were refused.
The first run let three through, an assembly's release data twice and an array with a tolerance in a Length field; both are fixed.

## Open

- A condition cannot call a `Function`, in a Record or a Template.
- A file's `include` errors are still located at the including file.
- Input bounds in the editor come from a Template's conditions only.
