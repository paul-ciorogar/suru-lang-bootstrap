# Testing

Suru's tests live in the program they test. A line starting with `#` is a **test
directive**: `suru build` never sees it, and `suru test` builds the program with the
directives live, calls the function you name, and writes what they saw back into your source.

```suru
fn main() void {
  let width  i64: 3
  let height i64: 4
  #mock width: 10
  let area   i64: width * height
  #view area: 40
  #assert(area, 40): pass
  printLn(area)
}
```

```bash
suru build hello.suru         # ./build/hello prints 12
suru test  hello.suru::main   # prints 40, and annotates the file
```

The `: 40` and the `: pass` above were written by the compiler. You write the left-hand
side; **everything after a directive's colon belongs to the compiler**, up to the end of
the line. Running `suru test` again overwrites the same place, so a file that has not
changed is rewritten byte for byte.

A test run is about one function, here `main`; see [What a run tests](#what-a-run-tests).

## What `#` means

`#` runs to the end of the line, exactly like `//`.

In a **production build** it *is* a comment — the lexer skips the line and the rest of the
compiler is never told it was there. That means a directive cannot break `suru build`, no
matter what is written on it:

```suru
#anything at all, this is not even Suru
printLn(1)
```

```
1
```

It also means a mistake in a directive is only reported by `suru test`.

In a **test run** the line is code. It is lexed, typed and compiled like any other
statement, and it obeys every rule the rest of the language does.

`mock`, `view` and `assert` are test specific keywords, and so are `skip` and `pass` after a
[function mock](#mock-f--stub-a-call). `let view i64: 1` is still a legal binding.

A directive is a statement, so like every other statement it belongs in a
[function](functions.md). At file level it is an error, reported only by `suru test`, since
`suru build` never reads the line:

```suru
#view 1:

fn main() void { }
```

```
error: hello.suru(1,1): a directive can only appear inside a function
```

A directive must be written on one line. The rule that lets an expression continue onto the
next line does not apply to it:

```suru
fn main() void {
  #view 1
  + 1
}
```

```
error: hello.suru(3,5): a directive must be written on one line; '#' is on line 2
```

And a line carries one directive, because **a directive ends at its terminator and owns the
rest of the line**. The terminator is the `:` of a `#view` and the `)` of a `#assert`;
everything after it is discarded up to the newline, without even being read as Suru. So both
of these are one directive, and the trailing `#view b:` is text the next run overwrites:

```suru
#view a: #view b:
#assert(1, 1) #view b:
```

That is also what lets a run read back what a previous run wrote: `fail, got 2` is not an
expression, and a large `f64` prints as `1e+20`, which the number scanner would reject.
Neither is ever lexed.

`#mock` is the exception, because it has no annotation — it reports nothing, so nothing is
ever written into its line. Its colon is the assignment's, what follows is an expression, and
that expression ends the directive:

```suru
fn main() void {
  let x i64: 1
  #mock x: 1 #view b:
}
```

```
error: hello.suru(3,14): a directive ends at the end of its line
```

## What a run tests

`suru test` runs one function, named after the file with `::`:

```bash
suru test hello.suru::main
suru test shop.suru::price
suru test shop.suru::outer.helper   # a nested function, named through the functions around it
```

The run **calls that function directly**. It does not start at `main`, and `main` is just
another function that can be tested. The function under test is **live**: its directives run,
and its lines are annotated. A function it calls is **inert** unless the test says otherwise: it
runs exactly as a production build would, its directives are comments, and its lines are left
alone. [`#mock f() pass`](#pass) is how a test says otherwise.

A test has no caller to pass the function its arguments, so **a parameter is `undefined` until
a `#mock` gives it a value**. Mock the inputs the test is about and leave the rest:

```suru
fn area(width i64, height i64) i64 {
  #mock width: 2                       // height is not mocked
  #view width: 2
  #view width * height: undefined
  return width * height
}
```

`undefined` is not a number the compiler picked. It is "no value", and it **absorbs everything
it takes part in**:

- **An operation on it is `undefined`**, including a comparison. `height = 1` is not `false`.
  It is `undefined`, because the honest answer is "unknown".
- **`#view` writes it** as `undefined`, the same way it writes `42`.
- **`#assert` on it fails**, written `#assert(area, 6): fail, got undefined`, so an
  under-mocked test is never green. An assert that the run never *reached* is still the neutral
  `undefined`.
- **Production code is not run on it.** A call to an inert function, or to `printLn`, with an
  `undefined` argument evaluates the arguments and then skips the call, because production code
  has nowhere to hold "unknown". A call that returns a value yields `undefined`, and a `void` one
  is skipped silently, so nothing is printed.
- **`and`/`or` with an `undefined` left side is `undefined`**, and the right side does not run.
  Whether it would have run is exactly what is not known.
- **An `if` or `while` whose condition is `undefined` stops the run** there. Taking either arm
  would show a path the program may never take. Everything the run reported before the stop
  keeps its value, every other directive is written `undefined`, and the test fails:

  ```
  0 passed, 0 failed, 1 undefined, 1 view written to shop.suru::price
  error: shop.suru(4,3): 'price': the condition of this 'if' is undefined; mock 'qty' to run past it
  ```

  The names are the parameters of the function under test that are read before a `#mock`
  directly in its body (not inside a block) gives them a value.

Only the function under test starts with `undefined` parameters: a live callee is passed its
arguments by its caller.

Naming no function is an error for now
(`name the function to test: 'suru test hello.suru::<function>'`), and so is naming a folder.
See [Not yet supported](#not-yet-supported).

## `#mock` — stub a value

`#mock <name>: <value>` is the assignment `<name>: <value>`, compiled only into a test
build. It takes effect **where it is written**, so everything above it still ran with the
old value:

```suru
let seed i64: 7
printLn(seed)
#mock seed: 1
printLn(seed)
```

```
7
1
```

Being an ordinary assignment, it obeys ordinary scope — a block assigns the binding it can
see rather than making one of its own:

```suru
let seed i64: 7
{
  #mock seed: 1
}
printLn(seed)
```

```
1
```

And it obeys the ordinary type rule, because it is a store into an existing binding:

```suru
fn main() void {
  let seed i64: 7
  #mock seed: 1.5
}
```

```
error: hello.suru(3,15): cannot assign a value of type 'f64' to 'seed' of type 'i64'
```

Mocking a name that is not bound is the same error an assignment would give:

```suru
fn main() void {
  #mock seed: 1
}
```

```
error: hello.suru(2,9): unknown variable 'seed'
```

> `#mock` is the only directive that changes what the program computes. A test build can
> therefore pass on values production never produces. `#view` and `#assert` only look.

## `#mock f()` — stub a call

A test of one function often needs to stub what that function **calls**: a collaborator that
is slow, not written yet, or not what this case is about. `#mock f(): <value>` does that. The
next call to `f` yields `<value>`, and `f`'s body does not run:

```suru
fn unitCost() i64 {
  return 3
}

fn price(qty i64) i64 {
  #mock qty: 3
  #mock unitCost(): 5
  let total i64: qty * unitCost()
  #view total: 15
  return total + unitCost()
}
```

Run as `suru test hello.suru::price`, the view reads `15`, because the mock covered the first
call (`3 * 5`). The second call has no mock of its own, so it runs the real `unitCost`.

There are three forms:

| Form | The next call to `f` |
| --- | --- |
| `#mock f(): <value>` | evaluates its arguments, then yields `<value>` instead of running `f` |
| `#mock f() skip` | for a `void` `f`: evaluates its arguments, and does not run `f` |
| `#mock f() pass` | runs `f` live, its own directives included (see below) |

### One mock, one call

**A mock covers exactly one call: the next call to `f` written below it.** A function called
three times needs three mocks, one before each call. That keeps a test the same shape as the
code: one value per written call.

- **The call may be anywhere below the mock in its block**, including inside a nested block,
  an `if` arm or a `while` body. In `if c { f() } else { f() }` the mock covers the `then` call,
  and the `else` call, the next one written, stays uncovered.
- **A call in a loop is one written call**, so its mock covers every pass of the loop.
- **Several mocks of `f` are taken in the order they were written**, by calls in the order they
  are evaluated. That is source order, except that arguments are evaluated before the call
  they are passed to, so in `f(f())` the first mock covers the inner call. `f() + f()` needs
  two mocks above it.
- **A mock covers only a call written in its own function.** Mocking `unitCost` in `main`
  changes nothing inside a `price` that `main` calls. To stub `price`'s collaborator, the mock
  goes in `price`. A nested `fn` body is out of reach too, just as it cannot see an enclosing
  variable.

A mock with no call left to cover is an error, which is also what one mock too many reads:

```suru
fn unitCost() i64 {
  return 3
}

fn main() void {
  #mock unitCost(): 5
  #mock unitCost(): 7
  printLn(unitCost())
}
```

```
error: hello.suru(7,3): '#mock unitCost()' covers no call; nothing below it in this block calls 'unitCost'
```

A call with no mock is not an error. It runs `f` inert, as a production build would.

### What runs at a mocked call

**The value is evaluated once, where the mock is written**, like a `let`. So `#mock f(): x`
reads the `x` visible at the mock, not whichever `x` the call site sees.

**The arguments are still evaluated**, left to right, then discarded. An argument can hold
calls and directives of its own, and skipping them would make a mock change more than the one
function it names.

### `void` functions: `skip`

A `void` function has nothing to yield, so it is mocked with `skip`. Run as `::main`, only the
passed call reaches the `#view` in `log`. The skipped call does not run `log` at all, and the
uncovered one runs it inert:

```suru
fn log(n i64) void {
  #view n: 1
}

fn main() void {
  #mock log() pass
  log(1)
  #mock log() skip
  log(2)
  log(3)
}
```

Each form is checked against the function it names:

```suru
fn log(n i64) void {
  printLn(n)
}

fn main() void {
  #mock log(): 1
  log(2)
}
```

```
error: hello.suru(6,3): 'log' returns nothing; '#mock log() skip' mocks a void function
```

and `#mock unitCost() skip` on a function that returns a value reads
`'#mock unitCost() skip' is for a void function; 'unitCost' returns 'i64', so give it a value`.
A value must have the function's return type:

```suru
fn unitCost() i64 {
  return 3
}

fn main() void {
  #mock unitCost(): 1.5
  printLn(unitCost())
}
```

```
error: hello.suru(6,21): cannot mock 'unitCost' of return type 'i64' with a value of type 'f64'
```

### `pass`

`#mock f() pass` takes the next call like any other mock, and runs `f` **live**: its own
directives run, and its lines are annotated by this run. A call with no mock runs `f` inert, its
directives comments, and its lines are left as they were:

```suru
fn tax(total i64) i64 {
  let t i64: total / 10
  #view t: 5
  return t
}

fn price(qty i64) i64 {
  #mock qty: 10
  let total i64: qty * 5
  #mock tax() pass
  return total + tax(total)
}
```

`suru test hello.suru::price` writes `5` into `tax`'s line. Without the `pass`, `tax` would
still run and return 5, but its `#view` would be a comment. A live function reaches further
through its own `pass`es, so the live functions of a run are the function under test and every
function a chain of `pass`es reaches from it. A live callee's `#mock`s run too, so a `#mock` in
`tax` would replace what `price` passed it.

### What can be mocked

Any function the call could reach can be mocked, **builtins included**. A builtin is often
exactly what a test must keep out of a run. `printLn` is harmless, but a builtin that writes
to disk or opens a socket would not be. `printLn` is `void`, so it is mocked with `skip`, and
its argument still runs:

```suru
fn main() void {
  #mock printLn() skip
  printLn(1)
  printLn(2)
}
```

```
2
```

Anything that is not a function is rejected:

```suru
fn main() void {
  let x i64: 1
  #mock x(): 5
  #mock nope(): 1
}
```

```
error: hello.suru(3,9): 'x' is a variable; '#mock x' without '()' mocks it
error: hello.suru(4,9): unknown function 'nope'
```

`main` cannot be mocked either, since it cannot be called.

The parentheses must be empty, and a mock matches the next call whatever its arguments. They
are reserved for matching on arguments (`#mock f(1): 10`), which is not built:

```suru
fn unitCost() i64 {
  return 3
}

fn main() void {
  #mock unitCost(2): 5
  printLn(unitCost())
}
```

```
error: hello.suru(6,18): a function mock takes no arguments yet
```

## `#view` — see a value

`#view <expression>:` prints a value into its own source line.

The colon is required. It is the place the value is written, so a `#view` without one has
nowhere to report to:

```suru
fn main() void {
  #view 1
}
```

```
error: hello.suru(3,1): expected Colon, got RightBrace
```

Write the directive and leave the line there:

```suru
let a i64: 6
let b i64: 7
#view a * b:
```

Run `suru test`, and the file becomes:

```suru
let a i64: 6
let b i64: 7
#view a * b: 42
```

It takes a whole expression, not just a name. It shows a value the same way `printLn` does
and accepts the same types:

```suru
fn main() void {
  #view printLn(1):
}
```

```
error: hello.suru(2,9): '#view' cannot show a value of type 'void'; expected 'bool', 'i64', 'f64'
```

## `#assert` — pin a result

`#assert(<actual>, <expected>)` compares two values and records what happened, in the line
itself:

```suru
#assert(area, 40): pass
#assert(area, 12): fail, got 40
```

A failure is also reported on the terminal, positioned like every other Suru error, and
makes `suru test` exit non-zero:

```
error: hello.suru(7,3): assert failed: expected 12, got 40
4 passed, 1 failed, 0 undefined, 5 views written to hello.suru::main
```

Two places on purpose: the annotation is for reading the code, the error is for your editor
and for CI.

Both sides must be the same type, and that type must be one `#view` could show — the same
rule `=` follows:

```suru
fn main() void {
  #assert(1, true)
}
```

```
error: hello.suru(2,3): '#assert' cannot compare 'i64' with 'bool'
```

## Reading the output of a run

`suru test` prints what the program printed, then a summary:

```
40
4 passed, 1 failed, 0 undefined, 5 views written to hello.suru::main
```

The program's own output goes to stdout and the summary to stderr, so piping a test run
gives you the program's output alone. Viewed values are reported only as a count — they were
written into your source, which is where they are meant to be read.

How the running program tells the compiler what its directives saw is not something you write
or read yourself, but it is written down: see [the test protocol](test-protocol.md).

## When a run does not finish

A test run answers to two deadlines, because a program that never started reporting and a
program that never stopped are different failures with different causes:

| Flag | Default | How long the program has |
| --- | --- | --- |
| `--connect-timeout=<ms>` | 200 | to start reporting at all |
| `--timeout=<ms>` | 1000 | to finish, once it has started reporting |

```bash
suru test --timeout=5000 slow.suru::main
```

Both apply only to `suru test`. `suru build` rejects them, since nothing is run.

**A program that runs out of time is killed.** You see what it printed up to that point, then
one sentence saying which deadline it missed:

```suru
fn main() void {
  let x i64: 1
  #view x:
  printLn(x)
  while true { }
}
```

```
1
error: The program connected but did not finish within 1000ms, and was killed. Raise it with --timeout=<ms>.
```

There is no summary line, `suru test` exits non-zero, and **the source file is left exactly as
it was**. The `#view` above did report before the loop, and its line is still not written. A
run that broke has no results to trust, and writing part of them would make the file claim
more than the run knows. The same goes for every other way the harness can lose touch with the
program, such as one that exits before it starts reporting. Each has a sentence of its own,
always after whatever the program printed.

**A program that dies on the way is a crash**, and it is reported differently. It had started
reporting, so what it reported before it died is real and gets written. The directives it never
reached are **blanked**, not written `undefined`:

```suru
#view a: 7
#view b:
```

`undefined` means "the run finished and never got here", which is exactly what is not known
after a crash. A blank line says only that nothing is known, and it does not leave a stale
value from an earlier run looking confirmed. The summary is printed, followed by what went
wrong:

```
1 passed, 0 failed, 0 undefined, 1 view written to hello.suru::main
error: the run did not finish: the program stopped before 1 directive reported
error: the program exited with 137
```

(Illustrative: nothing in Suru can crash a program on purpose yet.)

On a machine with a crash reporter, such as apport on Ubuntu, a crash that dumps core can be held
open while the reporter looks at it, and on a slow day that is longer than the 1000 ms default.
Such a crash shows up as a timeout. If a run you expect to crash reports a timeout instead,
raise `--timeout` and run it again.

## Directives the run never reached

A directive inside an [`if`](control-flow.md) arm is an ordinary statement of that arm: it obeys
the arm's scope, and it only runs when the arm does.

A directive in a branch that is **not** taken reports nothing, so there is no value to write
back. What the compiler writes instead is `undefined`:

```suru
let x i64: 2

if x = 0 {
  #view x: undefined
  #assert(x, 0): undefined
}
```

```
0 passed, 0 failed, 2 undefined, 0 views written to hello.suru::main
```

An unreached `#assert` is deliberately **neither a pass nor a failure**. It is counted on its
own, produces no error on the terminal, and does not make `suru test` exit non-zero: an
assertion in a branch this run did not take is honest, not broken. Counting it as a pass would
be the dishonest option, which is why it has a figure of its own rather than being folded into
one of the other two.

## Directives inside a loop

A directive in a [`while`](control-flow.md) body runs on every pass, so it reports more than
once — but its line holds one answer, and it counts once in the summary however many times it
ran.

```suru
fn main() void {
  let i i64: 0
  while i < 3 {
    i: i + 1
    #view i: 3
    #assert(i, 1): fail, got 2
  }
}
```

```
error: hello.suru(6,5): assert failed: expected 1, got 2
0 passed, 1 failed, 0 undefined, 1 view written to hello.suru::main
```

The two directives answer differently on purpose:

- **`#view` shows the last value it saw.** A view shows *a* value, and after three passes the
  one the line ends up holding is the one from the third.
- **`#assert` is sticky: one that ever failed reads `fail`**, keeping the value from the pass
  that failed — the second here, the first pass having held. Taking the last pass instead would
  let an assertion that failed halfway through be erased by one that happened to hold at the
  end, and an assertion that did not hold is not one that held.

A loop whose condition is false on arrival runs its body no times, so the directives inside it
are `undefined` — the same answer, from the same mechanism, as a branch that was not taken.

One thing to know before putting a `#view` in a hot loop: the program reports *every* pass over
the channel, and all but the last is then discarded. Thousands of iterations cost thousands of
messages for one number.

## Directives inside a function

The function under test runs once, but a [function](functions.md) it passes runs once per call,
so a directive in a live callee raises the same two cases a loop does (reporting many times, or
not at all) and gets the same answers. A `#view` shows the value from the last call, and an
`#assert` that failed on any call reads `fail`:

```suru
fn square(n i64) i64 {
  let result i64: n * n
  #view result: 9
  #assert(result, 4): fail, got 9
  return result
}

fn main() void {
  #mock square() pass
  #mock square() pass
  printLn(square(2) + square(3))
}
```

```
13
error: hello.suru(4,3): assert failed: expected 4, got 9
0 passed, 1 failed, 0 undefined, 1 view written to hello.suru::main
```

Two calls take two `pass`es, one each. A live function that the run never calls reads
`undefined`, the same as a branch it never took. Without the `pass`es, `square` would run
inert: `main` would still print 13, and `square`'s lines would stay exactly as they were.

A parameter is a variable like any `let`, so in a live callee `#mock n: 7` as the body's first
line replaces whatever argument the caller passed.

## Saving a test

`#save <name>` as the first line of the function under test writes its working copy to the
spec beside the source, `price.spec` for `price.suru`, as the test `<name>`. The saved test
holds each `#mock` value and each `#assert` expected value as written (`0xff` stays `0xff`), so
every one of them has to be a literal:
`'#save' stores literals; '#mock x: y + 1' is an expression`. The file's layout is in
[spec-file.md](spec-file.md).

```
fn price(qty i64) i64 {
  #save bulk
  #mock qty: 10
  #assert(qty * 5, 60):
  return qty * 5
}
```

The save happens **before the build**, so how the run ends does not matter. A failing assert,
a stop on an undefined condition, a crash or a timeout is a verdict on the code, not on the
test, and a test written ahead of the code it checks is meant to fail. Only a file that does
not compile saves nothing. The run says what it saved:

```
saved 'bulk' of price to price.spec
```

The `#save` line then becomes `#spec bulk`, in the same write as the annotations, so the next
run does not save again. `#spec` names the saved test the working copy holds; change it back to
`#save` to save your edits. A run whose source is never written, such as one killed at its
deadline, leaves `#save` in place, and the next run writes the same test again. A save replaces
only the blocks it writes, and a `.spec` that does not parse is reported and left alone, with
nothing saved.

A function that runs live in the test (one `price` passes through with `#mock tax() pass`)
saves its own lines into that test with `#save price::bulk`. It is saved only when `price`'s
first line names the same test, `#save bulk` or `#spec bulk`. Otherwise the run warns:
`'#save price::bulk' in 'tax' was not saved: 'price' holds no test 'bulk'`.

## Not yet supported

A run tests **one function, named**. `suru test hello.suru` with no function, and
`suru test src/` on a folder, are rejected for now. A file run will test every function that
holds a directive, each on its own.

There is no way yet to name a set of values and switch between them, so a function carries one
set at a time, its working copy. A test can be [saved](#saving-a-test), but not yet loaded
back: `#load` parses and does nothing, and a saved test is not run. `suru test
hello.suru::price::bulk` already reads as a selector, but a test name is rejected with
`saved tests are not supported yet`.

**Mocking a [constant](bindings.md#constants)** is not supported. `#mock` on one is rejected
like an assignment: `'x' is a constant and cannot be assigned`. Constants are a program's
configuration (`let maxRetries i64: 3`), which makes them the values a test most wants to vary.
They still can't simply be assigned by `#mock`, because a mock takes effect *where it is
written*, and a constant has no "where". A `#mock rate: 20` inside one function would change
`rate` for every function that runs after it. In a test build that makes the constant a global
variable whose value depends on call order, and a value that outlives the run once one binary
serves many runs. The intended form is an **override per test case**: "for this case, `rate` is
20", set before the code under test starts and gone when the case ends. It waits on `#spec` above
for a case to scope it to. Still open:

- **How it is spelled.** It could be a file-level `#mock`, a form inside `#spec`, or a new
  directive.
- **How a test build stores it.** Every mockable constant could become a global, or only the ones
  some case overrides, so that the rest stay inline in both builds.
- **Its type rule.** Presumably the constant's declared type, with a literal value, matching what
  a constant's own value may be.

Until then, copy the constant into a local (`let r i64: rate`) and mock the local. That affects
only the one function, which is the scope the real feature needs.

A failing `#assert` does **not** stop the program. It records the failure and the run carries
on, so a loop whose assertion fails on its first pass still runs to the end. Fail-fast — an
assertion that stops the loop and the rest of the run — is the intended behaviour and is not
built yet; the sticky rule above is what it will agree with when it is, since under fail-fast
the first failure is the only one.

`#view-step-N <expression>:` — a `#view` that keeps a counter of its own and shows the value
from the Nth time execution reached it — is designed and not yet built. It is what the section
above is really missing: a loop's `#view` can show the last pass, and nothing else.

All of these are described in [RD/todo_test.md](RD/todo_test.md).
