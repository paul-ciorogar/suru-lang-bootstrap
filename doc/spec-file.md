# The spec file

This is a **contributor document**, not a language one. Nothing here is written in a `.suru`
file. It describes `price.spec`, the file beside `price.suru` that holds the saved tests of its
functions. If you are looking for `#mock`, `#view` and `#assert`, see [Testing](testing.md). For
how saved tests are run, see the design record, [Phase D](RD/todo_test.md#phase-d--tests-are-functions-test-data-is-a-spec).

You will still read this file, even though you never write it by hand: it is committed next to
the source and shows up in review. That is why its layout is pinned down exactly, so a change
to one test is a change to one line.

> **Status.** Designed, not built. No part of the compiler reads or writes a `.spec` yet. This
> page is what `SpecFile` (D.3) is written from.

## An example

```suru
fn price(qty i64) i64 {
  #spec bulk
  #mock qty: 10
  #mock unitCost(): 5
  let total i64: qty * unitCost()
  #assert(total, 50)
  #mock tax() pass
  return total + tax(total)
}

fn tax(t i64) i64 {
  #spec price::bulk
  let rate i64: 1
  #mock rate: 2
  #assert(t * rate, 100)
  return t * rate
}

fn unitCost() i64 {
  return 7
}
```

```json
{
  "price": {
    "ownTests": {
      "bulk": { "mocks": [{ "qty": "10" }, { "unitCost()": "5" }, { "tax()": "pass" }], "asserts": [{ "total": "50" }] },
      "single": { "mocks": [{ "qty": "1" }, { "unitCost()": "5" }, { "tax()": "3" }], "asserts": [{ "total": "5" }] }
    }
  },
  "tax": {
    "calledFrom": {
      "price": {
        "bulk": { "mocks": [{ "rate": "2" }], "asserts": [{ "t * rate": "100" }] }
      }
    }
  }
}
```

`price` has two saved tests. In `bulk`, `tax()` holds `pass`, so `tax` runs live and takes its
own values from `calledFrom.price.bulk`. In `single`, `tax()` holds `3`, so `tax` never runs,
and it needs no row for that test.

## The shape

The file is strict JSON: one object, **keyed by function**.

```
file       = { <function>: entry, ... }
entry      = { "ownTests"?: tests, "calledFrom"?: roots }
tests      = { <test>: row, ... }
roots      = { <function under test>: tests, ... }
row        = { "mocks": [ pair, ... ], "asserts": [ pair, ... ] }
pair       = { <name>: <value> }
```

- **A function** is named as codegen names it, so a nested function is `outer.helper`. That is
  the same name the selector takes (`price.suru::outer.helper`).
- **`ownTests`** holds the tests in which this function is the function under test, keyed by
  test name.
- **`calledFrom`** holds this function's rows for tests of *other* functions in which it runs
  live. It is keyed by the function under test, then by that function's test name. The key is
  the root test at every depth: a callee reached through two `pass`es is still under
  `calledFrom.price.bulk`, never under the function that passed into it. That is why a function
  has one live body.
- **A row** holds one pair per directive of the function's own body, in source order. Nested
  `fn` bodies are excluded, since they have their own entries.
- **A pair** is a one-key object: the directive's name, then its value. A mock's name is its
  target: a variable mock is the variable (`qty`), and a function mock is the function followed
  by `()` (`unitCost()`), whatever its arguments are. An assert's name is its *actual*
  expression as its source text, trimmed (`t * rate`).
- **A name may repeat.** A function mock covers one call, so three calls take three mocks, and
  their row holds three `unitCost()` pairs. That is why a row is a list of pairs and not an
  object: the order keeps repeated names apart, and the other names around them anchor them
  when the code changes (see [Matching](#matching)).
- **A test name** is non-empty and holds no `::`, because `::` is the selector's separator and
  the `#save price::bulk` form's. It may hold spaces and any other character.

Every level above a row is an object, so a function, a test or a root cannot appear twice, and
no key is a compound string that has to be split.

A function with no saved rows, either its own or in `calledFrom`, has no entry. A function with
no directives can still have rows: they are `{ "mocks": [], "asserts": [] }`, and such a test
passes when the run ends without crashing or stopping.

## Values

Every value is a JSON **string holding Suru literal text**, never a JSON number or boolean:

| Directive | May hold |
| --- | --- |
| variable mock | a literal of the variable's type |
| function mock, non-`void` | a literal of the function's return type, or `"pass"` |
| function mock, `void` | `"skip"` or `"pass"` |
| assert | the expected value: a literal of the actual expression's type |

- **A literal is stored as it was written in the source.** `#mock mask: 0xff` stores `"0xff"`,
  not `"255"`, because `#load` writes it back into the source and the author's spelling should
  survive the round trip. `-1` is a literal, as it is in the source.
- **A value is re-read by the Suru literal scanner** and type-checked against its directive, by
  the same rules as source: `"1"` is an `i64` and `"1.0"` an `f64`, and neither stands in for the
  other.
- **Why not JSON numbers.** JSON cannot tell `1` from `1.0`, many readers lose `i64` precision
  past 2^53, and a number will not stretch to strings when Suru has them.
- **`pass` and `skip` cannot collide with a literal.** No `i64`, `f64` or `bool` literal is
  spelled that way, and a future string literal will be stored with its quotes (`"\"pass\""`).

Only literals can be saved: `#save` refuses `#mock x: y + 1`. That is the rule that lets one
binary hold every test of a file as data.

## Matching

A saved test outlives the code it was saved against. Its pairs are matched to the function's
directives **by name and order**, never by position alone, so editing the code never makes a
saved value land on the wrong directive.

Mocks and asserts are matched separately. Each saved list is aligned with the directives the
code has now, the way a diff aligns two files: a pair matches a directive with the same name,
and the alignment keeps as many pairs as possible without crossing. Different names anchor the
alignment, which is what keeps repeated names apart:

```
saved:  unitCost()=5   qty=10                 discount=2   unitCost()=7
code:   unitCost()     qty      unitCost()    discount     unitCost()
                                └ new: only one alignment fits, so only this one is unmatched
```

**A pair is matched only if every best alignment matches it to the same directive.** When the
code alone cannot say which directive a value belongs to, nothing guesses:

```
saved:  unitCost()=5   unitCost()=7
code:   unitCost()     unitCost()     unitCost()
        the first, the middle or the last could be the new one: none of the three is matched
```

What the run does with each outcome:

| Outcome | In the run |
| --- | --- |
| matched | the saved value is used |
| a mock with no matched pair | its value is **`undefined`**, as for an unmocked parameter. A function mock yields `undefined` if non-`void`, and is `skip` if `void`, never `pass` |
| an assert with no matched pair | it fails: `fail, no saved expected value` |
| a pair that matches nothing | ignored and reported, and kept until that test is saved again |
| a value that no longer type-checks | treated as unmatched, so `undefined` |

`undefined` is never silent. A test that reads the missing value stops at an `if` or `while`
or writes `fail, got undefined` at an assert. A test that never reads it is genuinely
unaffected, and it passes. Either way, the test report names every unmatched directive and why
it is unmatched:
`'price::single' has no saved value for '#mock fee'` or
`'price::single' cannot tell which '#mock unitCost()' is new; their values are undefined`.

So a code change never makes the spec unreadable. It makes some saved values unavailable, says
which ones, and the old tests keep running. Saving a test writes its current list in full, so
re-saving it brings it back in line.

**The one edit matching cannot see** is a swap of two directives with the *same* name, such as
two `#mock unitCost()` lines exchanged. The names and their order are unchanged, so the saved
values stay in the old order. It is rare: a function mock covers the next call, so swapping the
lines usually means moving the calls too. Stable ids written into the source would catch it, at
the cost of noise in every directive line. That is left for later and stays compatible with this
format.

## Checks

Only a file that is not a spec is an error. Everything about the code having changed is handled
by matching, above. A file is malformed, and nothing runs, when it is:

- not JSON, or a key that appears twice in one object;
- a key that is not part of the shape (`ownTest`, `mock`), so a typo cannot drop data silently;
- a value that is not a string, or a pair that is not a one-key object;
- a value that is not a literal at all (`"1x"`), as opposed to a literal of the wrong type.

An entry for a function that no longer exists, and a `calledFrom` row for a function or test
that no longer exists, are not errors. A run ignores them and reports them, so they do not pile
up unnoticed. Only a hand edit removes them: a renamed function's tests are still there to move
across.

The reader accepts any JSON with this shape, however it is laid out, so a hand-edited or
reformatted file still loads. The writer always writes the layout below, so the next save
normalizes it.

## Layout

The writer's output is fixed, byte for byte, so a spec diffs cleanly:

- **UTF-8 without a BOM, `\n` line endings**, and a final `\n`.
- **Two-space indent.** One key per line at every level above a row.
- **A row is written on one line**, whatever its width:
  `{ "mocks": [{ "qty": "10" }, { "unitCost()": "5" }], "asserts": [{ "total": "50" }] }`. List
  elements are separated by `, `, a pair is `{ "<name>": "<value>" }`, and an empty list is
  `[]`. A change to one test is then a change to one line.
- **Keys in a fixed order.** In an entry: `ownTests`, `calledFrom`. In a row: `mocks`, `asserts`.
  Function names, root names and test names are sorted **ordinally**
  (`StringComparer.Ordinal`), not in source order: moving a function in the source must not move
  its entry, and a test saved later must not reorder the ones before it. Pairs keep source order.
- **Empty `ownTests` and `calledFrom` are omitted**, never written `{}`. `mocks` and `asserts`
  are always written, even when empty.
- **No alignment.** `"bulk": {` is followed by one space, whatever the length of its sibling
  names, so adding a longer test name does not rewrite every line beside it.
- **Strings escape only what JSON requires**: `"`, `\`, and the control characters U+0000 to
  U+001F, as `\n`, `\r`, `\t`, `\b`, `\f`, or else `\u00XX` in lowercase hex. Everything else,
  including `<`, `'`, `+` and non-ASCII, is written as itself. `System.Text.Json`'s default
  encoder escapes more than this, so the writer cannot use it as configured by default.

## Writing

The spec is written **atomically**: to a temporary file in the same directory, then renamed over
`price.spec`. It is written **before** the source, so a crash between the two writes leaves a
`#save` that saves again, never a `#spec` naming a row that was never written. A save replaces
only the rows it saves. Every other row is kept as it was read, including what a run ignored,
because a value the code cannot place today may still be placed by hand.
