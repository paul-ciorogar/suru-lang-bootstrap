# The spec file

This is a **contributor document**, not a language one. Nothing here is written in a `.suru`
file. It describes `price.spec`, the file beside `price.suru` that holds the saved tests of its
functions. If you are looking for `#mock`, `#view` and `#assert`, see [Testing](testing.md). For
how saved tests are run, see the design record, [Phase D](RD/todo_test.md#phase-d--tests-are-functions-test-data-is-a-spec).

You will still read this file, even though you never write it by hand: it is committed next to
the source and shows up in review. That is why its layout is pinned down exactly, so a change
to one saved value is a change to one line.

> **Status.** `SpecFile` reads and writes this format and `SpecMatch` places a test on the code
> (D.3), but no run calls either yet, so no `.spec` is read or saved. `#save`/`#load`/`#spec`
> parse and are checked, but no run saves or loads yet.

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

```
fn price {
  spec bulk {
    mock qty: 10
    mock unitCost(): 5
    assert(total, 50)
    mock tax() pass
  }

  spec single {
    mock qty: 1
    mock unitCost(): 5
    assert(total, 5)
    mock tax(): 3
  }
}

fn tax {
  spec price::bulk {
    mock rate: 2
    assert(t * rate, 100)
  }
}
```

`price` has two saved tests. In `bulk`, `tax()` is `pass`, so `tax` runs live and takes its
own values from its `spec price::bulk` block. In `single`, `tax()` is mocked with `3`, so `tax`
never runs and needs no block for that test.

**A line of a spec is its directive's source line without the `#`.** The order is the same, and
so is the grammar: `mock tax() pass` and `mock tax(): 3` are told apart exactly as
`#mock tax() pass` and `#mock tax(): 3` are, by the parser and not by a convention about which
strings are reserved. `#save` and `#load` copy lines between the two files. They never translate
them.

## The shape

The file is lexed by the Suru lexer and read by a small grammar of its own:

```
file      = fnBlock*
fnBlock   = "fn" fnName "{" specBlock* "}"
fnName    = ident ( "." ident )*
specBlock = "spec" testRef "{" line* "}"
testRef   = test                          an own test:     spec bulk
          | fnName "::" test              a callee's row:  spec price::bulk
line      = "mock" ident ":" value
          | "mock" ident "(" ")" ( ":" value | "pass" | "skip" )
          | "assert" "(" expression "," value ")"
test      = ident
```

- **`fn <name>`** opens a function's saved tests. A function is named as codegen names it, so a
  nested function is `fn outer.helper`. That is the same name the selector takes
  (`price.suru::outer.helper`).
- **`spec <test>`** is a test of which this function is the function under test.
- **`spec <root>::<test>`** is this function's block in a test of *another* function, in which
  it runs live. The design record calls these the function's `calledFrom` rows. The key is the
  root test at every depth: a callee reached through two `pass`es is still `spec price::bulk`,
  never named after the function that passed into it. That is why a function has one live body.
  It is also the spelling of `#save price::bulk` in the callee's source.
- **A line** is one directive of the function's own body, in source order. Nested `fn` bodies
  are excluded, since they have blocks of their own. A mock's **name** is its target: the
  variable (`qty`), or the function followed by `()` (`unitCost()`). An assert's name is its
  *actual* expression, and the value after the comma is the expected one.
- **A name may repeat.** A function mock covers one call, so three calls take three mocks and
  their block holds three `mock unitCost()` lines. That is why a block is a list of lines and not
  a map: the order keeps repeated names apart, and the lines around them anchor them when the
  code changes (see [Matching](#matching)).
- **A test name is an identifier.** It is a token here, and in `#save`, `#load` and `#spec`, so
  it cannot hold spaces or `::`. `price::bulk` therefore reads the same in a directive, in the
  spec and on the command line.
- **`fn`, `spec`, `mock`, `assert`, `pass` and `skip`** are words of this grammar, not Suru
  keywords, just as `mock` and `pass` are contextual in the source.

Each function has at most one `fn` block, and each test at most one `spec` block within it.

A function with no saved tests, neither its own nor as a callee, has no `fn` block. A function
with no directives can still have tests: they are `spec bulk {}`, and such a test passes when the
run ends without crashing or stopping.

## Values

A value is **Suru syntax**, parsed by the Suru parser and type-checked against its directive by
the same rules as source. It must be **constant data**, the rule a file-level `let` already
follows: today that means a literal. `mock x: y + 1` is not a spec line, and `#save` refuses it.
That is what lets one binary hold every test of a file as data, and lets Phase B send a value
over the wire later.

| Directive | Line |
| --- | --- |
| variable mock | `mock qty: <literal of the variable's type>` |
| function mock, non-`void` | `mock f(): <literal of the return type>`, or `mock f() pass` |
| function mock, `void` | `mock f() skip`, or `mock f() pass` |
| assert | `assert(<actual>, <literal of the actual expression's type>)` |

- **A literal is kept as it was written in the source.** `#mock mask: 0xff` is saved as
  `mock mask: 0xff`, not `255`, because `#load` writes it back and the author's spelling should
  survive the round trip. `-1` is a literal, as it is in the source.
- **`1` is an `i64` and `1.0` an `f64`**, and neither stands in for the other, as in the source.
- **A string literal will be saved as it is written, quotes included** (`mock name: "pass"`).
  There is nothing to escape, and nothing it can be confused with: `pass` and `skip` are
  syntax, not values.

**Objects, later.** When Suru has them, the constant-data rule extends to object literals of
constants, and partial mocking comes in two forms, neither of which changes this grammar's
shape:

```
 replace: the value is an object literal     overlay: the name is a path
 ───────────────────────────────────────     ───────────────────────────────
 mock makePerson(): { age: 30 }              mock p.age: 30
 a field not listed is undefined,            a field not listed keeps its
 since the function never ran                real value
```

An assert's expected object would check only the fields it lists.

## Matching

A saved test outlives the code it was saved against. Its lines are matched to the function's
directives **by kind, name and order**, never by position alone, so editing the code never makes
a saved value land on the wrong directive.

A block is aligned with the directives the code has now, mocks and asserts together in source
order, the way a diff aligns two files. A line matches a directive of the same kind and the same
name, and the alignment keeps as many lines as possible without crossing. How a function mock is
resolved is not part of its name: `mock tax(): 3` and `mock tax() pass` both match
`#mock tax()`. An assert's actual expression is compared token by token, so `t*rate` matches
`t * rate`, but `(t * rate)` and `0xff` are names of their own, since every token counts. A
strict name costs little: an assert it no longer places only loses its value until the next
save, which writes the block anew, and a `#load` writes the saved line back over the source. Different names anchor the alignment, asserts included, which is what keeps
repeated names apart:

```
saved:  unitCost()=5   qty=10                 discount=2   unitCost()=7
code:   unitCost()     qty      unitCost()    discount     unitCost()
                                └ new: only one alignment fits, so only this one is unmatched
```

**A line is matched only if every best alignment matches it to the same directive.** When the
code alone cannot say which directive a value belongs to, nothing guesses:

```
saved:  unitCost()=5   unitCost()=7
code:   unitCost()     unitCost()     unitCost()
        the first, the middle or the last could be the new one: none of the three is matched
```

What the run does with each outcome:

| Outcome | In the run |
| --- | --- |
| matched | the saved line is used |
| a mock with no matched line | its value is **`undefined`**, as for an unmocked parameter. A function mock yields `undefined` if non-`void`, and is `skip` if `void`, never `pass` |
| an assert with no matched line | it fails: `fail, no saved expected value` |
| a line that matches nothing | ignored and reported, and kept until that test is saved again |
| a line whose names match but whose value no longer type-checks (`mock f(): 3` on a now-`void` `f`, `mock f() skip` on a now non-`void` one) | treated as unmatched |

`undefined` is never silent. A test that reads the missing value stops at an `if` or `while`
or writes `fail, got undefined` at an assert. A test that never reads it is genuinely
unaffected, and it passes. Either way, the test report names every unmatched directive and why
it is unmatched:
`'price::single' has no saved value for '#mock fee'` or
`'price::single' cannot tell which '#mock unitCost()' is new; their values are undefined`.

So a code change never makes the spec unreadable. It makes some saved values unavailable, says
which ones, and the old tests keep running. Saving a test writes its block in full, so
re-saving it brings it back in line.

**The one edit matching cannot see** is a swap of two directives with the *same* kind and name,
such as two `#mock unitCost()` lines exchanged. The names and their order are unchanged, so the
saved values stay in the old order. It is rare: a function mock covers the next call, so
swapping the lines usually means moving the calls too. Stable ids written into the source would
catch it, at the cost of noise in every directive line. That is left for later and stays
compatible with this format.

## Checks

Only a file that is not a spec is an error. Everything about the code having changed is handled
by matching, above. A file is malformed, and nothing runs, when:

- it does not follow the grammar, including a misspelt word (`spce`, `mokc`), so a typo cannot
  drop data silently;
- a function has two `fn` blocks, or a test two `spec` blocks within one function;
- a value is not constant data (`mock x: y + 1`). That is a different thing from a literal of the
  wrong type, which is matching's business.

A malformed file is reported at its position, as `price.spec(12,5): ...`, in the same form and
from the same lexer positions as source diagnostics.

A `fn` block for a function that no longer exists, and a `spec root::test` block for a function
or test that no longer exists, are not errors. A run ignores them and reports them, so they do
not pile up unnoticed. Only a hand edit removes them: a renamed function's tests are still there
to move across.

The reader takes any layout the grammar allows, so a hand-edited or reformatted file still
loads. A `//` comment is read and dropped: the writer does not keep it, so a spec is not the
place for notes. The writer always writes the layout below, so the next save normalizes the file.

## Layout

The writer's output is fixed, byte for byte, so a spec diffs cleanly:

- **UTF-8 without a BOM, `\n` line endings**, a final `\n`, and no trailing whitespace.
- **Two-space indent**, one line per `fn`, per `spec` and per directive. A change to one saved
  value is a change to one line.
- **A blank line between two `fn` blocks**, and between two `spec` blocks of one function.
- **An empty test is one line**: `spec bulk {}`. A function with no tests has no block.
- **A fixed order.** `fn` blocks are sorted **ordinally** by name (`StringComparer.Ordinal`),
  not in source order: moving a function in the source must not move its block. Within one,
  the function's own tests come first, sorted ordinally by test name, then its callee blocks,
  sorted by root, then test. A test saved later must not reorder the ones before it. Lines keep
  source order.
- **Spacing is the source's canonical spacing**: `mock qty: 10`, `mock tax() pass`,
  `assert(t * rate, 100)`. Values and an assert's actual expression are written as their source
  text, trimmed. An expression a hand edit broke across lines, or commented inside, is joined
  onto one line, each such gap becoming a single space.

## Writing

The spec is written **atomically**: to a temporary file in the same directory, then renamed over
`price.spec`. It is written **before** the source, so a crash between the two writes leaves a
`#save` that saves again, never a `#spec` naming a test that was never written. A save replaces
only the blocks it saves. Every other block is kept as it was read, including what a run
ignored, because a value the code cannot place today may still be placed by hand.

## Why not JSON

The first version of this page made the file JSON, read with `System.Text.Json`, with every value
a JSON string of Suru literal text. Two things undid it. A function mock's `"pass"` was told
apart from a literal only because no literal is spelled `pass`, a rule a later Suru (enum
variants, atoms) could break, and which a reader of the JSON could not see. And once values are
Suru syntax, which they must be to grow into objects, reading one needs the Suru parser anyway:
JSON then only adds a second syntax around the first, and escaping (`"\"a string\""`) to keep
them apart. Writing the file in the source's own directive syntax removes both, and makes a
saved test read like the lines it came from.
