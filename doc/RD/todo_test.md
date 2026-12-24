# Reactive tests: design and plan

This is the one design record for Suru's test feature: what is built, what is decided, and the
work that remains, in the order it should be built. Two earlier notes were folded into it:
`todo.md`, the directive design, and `rd_test.md`, the transport survey. Their decisions are kept
here, and the parts that had been superseded are gone.

Two other documents stay separate because they describe what is **built**, for a reader who
uses it rather than builds it: [doc/testing.md](../testing.md) (the directives as a user meets
them) and [doc/test-protocol.md](../test-protocol.md) (the wire, byte for byte). When an item
below lands, those are where its behaviour gets written down.

## Where things stand

| Part | State | Section |
|---|---|---|
| `#mock` / `#view` / `#assert`, test mode, annotation | built | [The directives](#the-directives) |
| Records over a unix socket, framed protocol, crash vs `undefined` | built | [Phase A](#phase-a--one-shot-over-the-socket) |
| `#mock f()`: mocking a function call | built (`pass` runs live since D.1) | [Phase C](#phase-c--mocking-a-function-call) |
| The function under test, live and inert bodies (D.1) | built | [Phase D](#d1-the-function-under-test-working-copy-only) |
| `undefined` as a value (D.2) | built | [Phase D](#d2-the-undefined-value) |
| The spec file, saved tests (D.3–D.6) | decided, not built | [Phase D](#phase-d--tests-are-functions-test-data-is-a-spec) |
| One binary serving many runs (the LSP loop) | planned, after D | [Phase B](#phase-b--one-binary-many-runs) |
| Fail-fast asserts, `#view-step-N` | decided, not built | [Later](#later-designed-not-scheduled) |
| Mocking a constant | decided, not built | [Later](#later-designed-not-scheduled) |

**Build order: A → C → D → B**, then the "Later" items as they are needed.

- **Phase A** moved the records off stdout onto a socket, so a program's output is its own and
  a crashed run can be told from a branch that was not taken.
- **Phase C**, mocking a function call, does not need the channel. It is a front-end and codegen
  feature.
- **Phase D**, **tests on functions with named, saved test data**, is the feature the others
  serve. It needs Phase C, because a function mock is a value of test data and `pass` is what
  lets a callee take part in a test. It does **not** need Phase B (see the note at the top of
  Phase B).
- **Phase B** is what a socket that **reads as well as writes** buys: one linked binary driven
  through many runs with no `cc` between them. After D, its remaining payoff is the LSP's
  edit-and-re-run loop.

---

## The directives

*Built.* This is the design rationale. The user-facing description is
[doc/testing.md](../testing.md).

Suru wants programming in it to feel interactive: poke a value, see what it becomes, pin the
result, without leaving the file you are editing and without a test harness that lives somewhere
else. The mechanism is a family of directives introduced by `#`. **A production build never sees
them. A test build executes them.**

```suru
fn main() void {
  let width  i64: 3
  let height i64: 4
  #mock width: 10                  // test builds only: width is 10 from here on
  let area   i64: width * height
  #view area: 40                   // ': 40' was written by the compiler
  #assert(area, 40): pass          // ': pass' was written by the compiler
  printLn(area)
}
```

| Directive | Reads | Writes |
| --- | --- | --- |
| `#mock <name>: <expr>` | an expression | the binding, at the point it is written |
| `#mock f(): <expr>` / `skip` / `pass` | an expression, or nothing | the next call to `f` (see [Phase C](#phase-c--mocking-a-function-call)) |
| `#view <expr>:` | an expression | its own source line, after the `:` |
| `#assert(<expr>, <expr>):` | two expressions | its own source line, **and** the terminal on failure |

The decisions behind it:

- **`#` runs to the end of the line, like `//`, and `BuildMode` is decided in the lexer.** In a
  production build the lexer skips a `#` line the way it skips a comment, so a directive written
  in syntax this compiler does not understand still cannot break a release build. The price is
  that a typo in a directive is only reported by `suru test`, which is the right trade for
  something that must never cost anything shipped.
- **In a test build a directive obeys every rule the language has.** `#mock` reuses the
  assignment rule, so its diagnostics are an assignment's. `#view` reuses `printLn`'s
  printable-type rule, and `#assert` reuses the operand rule of `=`.
- **`view`, `mock`, `assert` and `pass` are not keywords.** They are identifiers the parser
  recognises after a `#`, so `let view i64: 1` stays legal.
- **`#mock` is the one directive that changes what the program computes.** It is an assignment
  emitted only in test builds, taking effect from its line, so scope and type rules come free.
  A test build can pass on values production never produces. That is the point of it and the
  hazard of it.
- **`#assert` reports on two channels on purpose.** The annotation is for reading the code. The
  positioned diagnostic and the non-zero exit code are for the editor and CI, which should not
  have to diff the source to learn that a test failed.
- **The colon and everything after it belong to the compiler, and the tail is discarded, not
  parsed.** `#view x: 1e+20` and `#assert(x, 1): fail, got 2` must parse again on the next run,
  and neither tail is even lexable (`printf("%g")` writes `1e+20`, which the literal scanner
  rejects). The parser stops on the `:` with nothing buffered ahead and discards the rest of the
  line. A second run on an unchanged file is byte-identical. *Rejected:* spelling the output
  `#view x => 42` so the lexer could own the raw tail. `:` is the right symbol, because Suru
  already reads `name: value` as "this name gets this value".
- **A directive the run never reached annotates `undefined`.** An unreached `#assert` is a third
  outcome: counted on its own, with no diagnostic, and the exit code unaffected. Every collected
  directive starts out `undefined` and a frame overwrites it, so the mechanism needs no knowledge
  of branches.
- **In a loop, a `#view` shows the last pass and an `#assert` is sticky.** An assert that ever
  failed reads `fail` with the value from the first failing pass. Last-hit-wins would let a pass
  on iteration 10 erase a failure on iteration 3, and sticky is what fail-fast will agree with
  (see [Later](#later-designed-not-scheduled)).
- **Directives sit only inside a function**, the unit Phase D tests.

## The transport, and why

*Decided and built in Phase A.* Records travel from the running program to the harness through
**a C runtime shim linked into test builds only, over a unix socket**, as **length-framed
fields, not JSON**. The first version printed `\x1e`-prefixed lines to stdout, sieved back out of
the program's own output. That worked only because Suru has no strings, so no `printLn` could
forge a record, and that guarantee expires the day string literals land.

Transport and protocol were chosen separately, because they are independent:

| Transport | Why not / why |
|---|---|
| stdout (the first version) | the program's output is not its own; forgeable once strings exist; nothing is seen until exit |
| stderr (`fprintf(stderr, …)`) | clean stdout and cheap, but still forgeable, still one-way, and `stderr` is not a portable symbol. Not taken |
| **C shim over a socket** | **taken.** No language feature needed; a Suru program cannot name the channel, so it cannot forge a record even after strings; and the socket can carry requests back (Phase B). The cost is that the compiler now owns a runtime |
| socket opened from Suru code | blocked behind the whole FFI (`extern`, pointers, `usize`, structs, strings). The same wire as the shim, so it is a later proof of the FFI, not a route to a socket |
| run in-process through LLVM's JIT | no process, no `cc`, the lowest latency an LSP could have, but a faulting program takes the host down and there is no timeout. Kept in mind for the LSP, as a second execution mode beside the linked one, never instead of it |

| Protocol | Why not / why |
|---|---|
| id-keyed lines (the first version) | needs the AST that built the binary; cannot tell "unreached" from "crashed" |
| position-tagged lines | self-describing, but still newline-framed and still cannot tell a crash |
| **framed messages with events** | **taken.** A value may contain anything, a `run-finished` event separates `undefined` from a crash, and it supports a reply |

Two points from the survey still apply:

- **Directive nodes need an end position before an editor can apply a record.** `Annotate`
  finds the colon by scanning, which works because no expression can contain one. An LSP
  `TextEdit` needs a range. This is a prerequisite of the LSP under any transport.
- **The choice that matters for the LSP is about processes, not channels:** a process that
  talks (the shim, Phase B), or no process at all (the JIT). That is isolation against latency,
  and it is decided when the LSP is designed, not here.

### Channel decisions

**Portability: POSIX only, and said out loud.** `AF_UNIX` on both sides. `suru build` is
unaffected — the shim exists only in test builds — so the only claim being narrowed is that
`suru test` needs a POSIX host with a `cc`, which it already needed for the `cc`. The driver
keeps the endpoint behind a seam so a TCP-on-loopback path can be added without touching the
protocol, but no such path is written now, and a bare `AF_UNIX` shim is ~80 lines rather than two
wire paths to keep honest.

**Two deadlines, not one.** "The binary never connected" and "the program hung" are different
failures with different causes — a shim that failed to link versus a loop that never ended — and
collapsing them into one timeout means every diagnostic has to hedge. So:

| | default | flag | means |
|---|---|---|---|
| connect deadline | 200 ms | `--connect-timeout=<ms>` | the child started but never reached the channel |
| run deadline | 1000 ms | `--timeout=<ms>` | the child connected and then did not finish |

The run deadline is generous on purpose and configurable because an integration test is allowed
to take a second or several. In Phase B the run deadline becomes **per request** rather than per
process, with the same flag and the same default — one slow case does not spend the budget of
the case after it.

**One directive per line: a directive owns the rest of its line.** *(Revised: the first version
of this decision made a second `#` on the line a parse error. That is no longer what is built.)*
A directive ends at its terminator, which is the `:` of a `#view` or the `)` of a `#assert`, and
everything after it up to the newline is discarded without being lexed. So `#view a: #view b:`
is one directive, and `#view b:` is text the next run overwrites. That keeps
`doc/testing.md`'s central promise literally true: *the colon and everything after it belong to
the compiler*. The alternative was ending an annotation at the next `#`, which makes `#` a
character the compiler must never emit in a value. That is fine while every value is a number or
`true`/`false`, and it becomes a trap the day string literals land. `#mock` is the exception,
because it has no annotation. Its value expression ends it, and anything after that on the line
is an error (`a directive ends at the end of its line`). A record's destination is still exactly
a line.

**Records stop riding on stdout entirely.** No fallback path. A binary with no
`SURU_TEST_CHANNEL` in its environment drops its records, and the driver — which always sets it —
treats a missing connection as a run failure. Two writers that both work is two writers that
drift.

### The wire format

The full specification is [doc/test-protocol.md](../test-protocol.md). In short, a frame is an LSP-shaped header block followed by a body of length-prefixed fields:

```
Content-Length: 33\r\n
\r\n
kind:4:view
id:1:0
value:2:42
```

Each field is

```
<key> ":" <byte-length> ":" <bytes> "\n"
```

- `key` matches `[a-z][a-z0-9-]*`.
- `byte-length` is ASCII decimal, counting **bytes**, not characters.
- The trailing `\n` is a **checkable delimiter, not a separator**. A reader that has consumed
  `byte-length` bytes and does not then find a `\n` knows the length was wrong, and says so. The
  alternative — a format where a bad length silently reinterprets the rest of the frame — is the
  failure mode framing exists to prevent.
- `kind` is always the first field of a frame.

**Why not JSON.** Values ship as raw bytes, so `1e+20`, embedded newlines, and eventually string
literals need no escaping and no quoting rules. More to the point, nothing has to write JSON *in
C*: `suru_field` is `vsnprintf` into a buffer and three `memcpy`s. A JSON writer in the shim is
real C to maintain forever, and buys the least of anything here.

**Why `Content-Length` on top of already-measured fields.** It is not redundant for the reader:
it lets the driver take an entire frame off the socket before parsing any of it, which is what
makes a partial read at a buffer boundary a non-event, and it lets a reader skip a frame whose
`kind` it does not recognise — which is how the event set grows without a flag day.

#### Events, program → harness

| `kind` | fields | |
|---|---|---|
| `run-started` | `run` | one per execution of the program body |
| `view` | `id`, `value` | what a `#view` saw |
| `assert` | `id`, `outcome` (`pass`/`fail`), `actual`, `expected` | outcome computed in the emitted code, not by comparing text |
| `run-finished` | `run`, `exit` | the body ran to the end |
| `overflow` | `key` | a field did not fit the shim's buffer; the payload was dropped |
| `stopped` | `line`, `column`, `reason` | *Not built (D.2):* the run ended on purpose at the condition or assert at that position. `reason` is `undefined-condition` (D.2) or `assert-failed` (fail-fast) |

`run-finished` is the point of the exercise on the reading side. Before it, `undefined` was
inferred from the *absence* of a record, which cannot tell "the branch was not taken" from "the
process died before it got there". With a run-finished event, absence-after-finish is
`undefined` and absence-without-finish is a crash, and they stop sharing an annotation.

Harness → program is Phase B. Nothing in Phase A ever writes to the socket.

---

## Phase A — one-shot over the socket

Ends at exact parity with the stdout behaviour it replaced, on the new transport and the new
protocol.

### 0. Seams first — no behaviour change

Doing these first is what makes every later task a
small diff; doing them later means doing them inside a diff that is already large.

- [x] **Split `WriteRecord` from `Printf`** *(~1h)* —
      [CodeGenerator.cs](src/Suru.Compiler/Codegen/CodeGenerator.cs). `EmitView` and `EmitAssert`
      call `WriteRecord`; `EmitPrintLn` keeps `Printf`. *Done:* and since grown into
      `WriteFrame(kind, (key, format, argument)…)` by §3; `Printf`'s only caller is now
      `EmitPrintLn`.

- [x] **Split `TestRun.Report` in two** *(~2h)* —
      [TestRun.cs](src/Suru.Compiler/Testing/TestRun.cs). One half turns bytes into a sequence of
      records, the other turns records into annotations and diagnostics. *Done:* the split held,
      and the stdout half (`RecordReader`, `TestRecord`, `RecordProtocol`) has since been
      **replaced** by `FrameReader`, `Frame` and `FrameProtocol` from §1. Nothing in `src/`
      spells `\x1e` any more.

- [x] ~~**Re-key `annotations` on `SourcePosition`**~~ — *superseded by the one-directive-per-line
      rule.* The `SourcePosition` key stays: it costs nothing, and it is the right key once a
      record carries its own position.

- [x] **One directive per line** *(~2h)* — [Parser.cs](src/Suru.Compiler/Parse/Parser.cs).
      *Done, then revised* (see Decisions). The first version rejected a second `#` on the line.
      What is built now is that `#view` and `#assert` call `Tokens.DiscardRestOfLine()` at their
      terminator, so a second `#` is never lexed. `#mock`, which has nothing to discard, calls
      `Parser.RequireNothingElseOnTheLine` and rejects trailing content with
      `a directive ends at the end of its line`. The cases live in `DirectiveTests`.

- [x] **Take the shared-line evidence back out** *(~1h)* — `tests/fixtures/shared-line/` and
      `SharedLineTests.cs` are gone.

- [x] **Thread `BuildMode` into `CodeGenerator.Generate`** *(~1h)* — it is the one thing codegen
      is told about its mode.

### 1. The protocol, both sides, before any socket

Provable entirely in unit tests: no LLVM, no `cc`, no process.

- [x] **Write the spec** *(~1h)* — [doc/test-protocol.md](../test-protocol.md), listed under
      "Elsewhere in this repository" in `doc/README.md`, with a pointer from `doc/testing.md`.

- [x] **`FrameWriter` and `FrameReader`** *(~2h)* — `src/Suru.Compiler/Testing/`, plus `Frame`,
      `FrameProtocol` and `FrameException`. `AtFrameBoundary` tells a clean end of stream from a
      truncated one. Public: a format with three implementations is a contract, and Phase B hands
      it to an LSP.

- [x] **Frame reader tests** *(~1.5h)* —
      [FrameTests.cs](tests/Suru.Tests/Compiler/Testing/FrameTests.cs): one chunk, one byte at a
      time, two frames per chunk, a value containing `\n`, a short length, a missing header, an
      unknown `kind` (yielded intact, skipped by the consumer).

### 2. The shim

- [x] **Write `runtime/suru_rt.c`** *(~2h)* — constructor connects from `SURU_TEST_CHANNEL`,
      destructor closes, `suru_frame_begin` / `suru_field` / `suru_frame_end`. Overflow is the
      fifth `kind`, `overflow`. `SIGPIPE` is ignored so a harness that went away cannot kill the
      child with something the driver reads as a crash. Tested directly by §5's C children.

- [x] **Ship and locate the shim** *(~1h)* — `RuntimeShim.Locate` / `RuntimeShim.MissingMessage`;
      `RuntimeShimTests` proves the content item copies through a project reference.

### 3. Codegen and link

- [x] **Declare and call the shim** *(~2h)* — test mode only. `run-started` and `run-finished`
      sit in the C `main` wrapper around `call void @suru.main()` (see
      [architecture.md](../architecture.md)). A test module's only `printf` call is
      `printLn`'s; a production module declares none of the three shim functions.

- [x] **Link the runtime on test builds** *(~1h)* — `Build` locates the shim and raises
      `RuntimeShim.MissingMessage` before the link step; `Link` takes its path.

### 4. The driver

- [x] **Listen, hand over the path, accept** *(~2h)* — [TestChannel](src/Suru.Compiler/Testing/TestChannel.cs).
      The connect deadline is armed after `Process.Start`; the socket path is checked against
      `sun_path`'s 108 bytes up front, because the shim's over-length guard is a silent return.

- [x] **Drain both channels concurrently** *(~2h)* — one `Task.WhenAll` over the socket, stdout
      and `WaitForExitAsync`. Tested by §5's flooding child, which hangs to the deadline when
      the drain is made sequential.

- [x] **Name every failure** *(~1.5h)* — `TestChannelException`, nine sentences, passed through
      verbatim. A run that throws one leaves the source **unwritten**. `--timeout` and
      `--connect-timeout` are in the CLI and rejected on `suru build`.

- [x] **Consume `run-started` / `run-finished`** *(~1.5h)* — `TestResult.Crashed` and
      `Unreported`, kept apart from `Undefined`. A crashed run's unanswered lines are blanked.
      Tested by §5's crashing child.

### 5. Tests and docs

- [x] **Prove the seams held** *(~1.5h)* — `TestModeTests` and the `directives` fixture passed
      with no edits on the new transport.

- [x] **A hang fixture in Suru** *(~0.5h)* — split out of the item below because it no longer
      needs C. `while` landed, so `fn main() void { while true { } }` never ends.
      `tests/fixtures/hang/main.suru` with one `#view` before the loop. *Done:*
      [TestChannelTests](tests/Suru.Tests/Compiler/Testing/TestChannelTests.cs) runs it under a
      200 ms `--timeout` through `CompiledFixtures.GetFailedTestRun`, not `GetTestRun`, which
      expects a run that succeeds. It asserts the run-deadline sentence whole and checks that the
      copy is byte-identical to the fixture. The C children below add their cases to the same
      class.

- [x] **C children for the failures Suru cannot produce** *(~2h)* — nothing in the language
      exits mid-run (divide by zero traps on x86 and yields 0 on ARM64, so a fixture built on it
      passes on only one of those machines), and nothing can send a garbage frame or flood stdout
      on purpose. Small C programs compiled at test time against `runtime/suru_rt.c` (which
      `RuntimeShim.Locate` already finds) and driven against `TestChannel` directly. The cases: never
      connects; connects then stalls; exits mid-run (crash reported, earlier directives still
      annotated); sends garbage; and **floods stdout while framing**, which is the only test that
      can catch the two-pipe deadlock. These are also the first direct tests of the shim.
      *Done:* [CChildren](tests/Suru.Tests/CChildren.cs) compiles inline C programs, with or
      without the shim, and
      [TestChannelTests](tests/Suru.Tests/Compiler/Testing/TestChannelTests.cs) asserts each
      sentence whole: exits without connecting, never connects, stalls, connects and never
      begins, crashes (via `TestRun.Report`, now public), garbage, a frame cut short, and the
      flood. Two findings. First, a frame error used to leave the child running, because only
      the run deadline killed it, and `Drain` now kills it on any failure. Second, the crashing
      child dies by `SIGKILL`, not `abort()`, because a core-dumping signal hands the process
      to the host's crash reporter (apport on Ubuntu), which held it open for about 1.2 s.
      That is past the default 1000 ms deadline, so a real crash on such a host reads as a
      timeout.

- [x] **Documentation** *(~1h)* — `CHANGELOG.md`, `CLAUDE.md`, `doc/test-protocol.md`, and
      `doc/testing.md`, which no longer describes the `\x1e` stdout channel. *Done:*
      `doc/testing.md`'s "When a run does not finish" covers both deadlines, a killed run and a
      crashed run, and the apport caveat. Writing it turned up two losses, both fixed. First, a
      channel failure threw away the program's stdout, so a run that hung showed nothing of how
      far it got. `TestChannelException` now carries `Output`, and `suru test` prints it before
      the error. Second, a stdout that is a pipe is fully buffered, so a killed program lost its
      last lines anyway. The shim now line-buffers stdout in test builds.

      (The other two stale documents, `todo.md`'s stdout section and `rd_test.md`'s unticked
      list, were resolved by folding both notes into this one.)

---

## Phase C — mocking a function call

*Built.* `pass` has run its callee live since D.1. The user-facing description is
[doc/testing.md](../testing.md#mock-f--stub-a-call).

Plain `#mock` stubs a **variable**. A test of one function also needs to stub what that function
**calls**: a collaborator that is slow, not written yet, or simply not what this case is about.

```suru
fn price(qty i64) i64 {
  #mock unitCost(): 5              // the next call to unitCost returns 5; its body does not run
  let total i64: qty * unitCost()
  #view total: 15
  #mock unitCost() pass            // the next call runs the real unitCost, live
  #view qty * unitCost():
  return total + unitCost()        // no mock before it: the real unitCost runs, inert
}
```

**A mock covers exactly one call: the next call to `f` written after it.** A function called
three times in the source needs three mocks, one before each call. A mock belongs in the function
whose calls it replaces, so **a block can only mock a function it calls directly.** Mocking
`unitCost` from `main` to change what `price` computes is not possible, by design.

Three forms, each a single line like every other directive:

| Form | Means |
|---|---|
| `#mock f(): <expr>` | the next call to `f` evaluates its arguments and then yields `<expr>` instead of running `f` |
| `#mock f() skip` | for a `void` `f`: the next call evaluates its arguments and does **not** run `f` |
| `#mock f() pass` | the next call to `f` runs `f` **live** (Phase D) |

### Decisions

- **What `pass` is for.** *(Revised by Phase D.)* Under a test, a call is one of three things.
  It can be **mocked** (`#mock f(): v`), in which case `f` does not run. It can be **passed**
  (`#mock f() pass`), in which case `f` runs **live**, with its own directives executing and
  taking their values from the test's `calledFrom` data. Or it can be **uncovered**, in which
  case `f` runs **inert**: it runs exactly as production would, and its directives are comments.
  That answers the TODO at the top of
  [directives-in-function/main.suru](tests/fixtures/directives-in-function/main.suru).
  Since D.1, live and inert are built, with the source's own values standing in for
  `calledFrom` until D.5.
- **One mock, one call.** *(Revised: the first version let a mock cover every call written
  below it, up to the end of its block, and let `pass` cancel it inside a nested block.)* A mock
  is **pending** from its line until the next call to `f` takes it. Later calls need mocks of
  their own. Calling a function three times in the source therefore takes three mocks, and each
  one is a separate value in a test's row (Phase D): one value per written call. Inserting a new
  call, or reordering two, moves which mock covers which call, which is why the spec matches
  saved values to mocks by name and order (Phase D, Change 3).
  - **Matching order.** Several pending mocks of `f` are taken in the order they were written,
    by calls in the order they are evaluated. That is source order, except that a call's
    arguments are evaluated before the call itself, so in `f(f())` the first mock covers the
    inner call. `f() + f()` on one line needs two mocks above it.
  - **Where the call may be.** It may be on any line below the mock, up to the end of the mock's
    block, including inside a nested block, a `while` body or an `if` arm. In
    `if c { f() } else { f() }`, one mock covers the `then` call and the `else` call is
    uncovered. A call in a loop is one written call: its mock covers every pass of the loop.
  - **What a mock never covers.** A call made from inside another function, even one called from
    that region, and anything inside a nested `fn` body, which sees no enclosing variable and no
    enclosing mock either. *Rejected:* dynamic scope, where a mock covers every call to `f` made
    while it is in effect, however deep. It lets a test reach into functions it never calls, and
    it needs a test-only global per mocked function, restored on every block exit. That is the
    same "global whose value depends on call order" problem that mocking a constant has to
    answer (see Later).
  - This works with the unit design rather than against it. To stub `price`'s collaborator, the
    mock goes in `price`, and once a test case is a function (`#spec`), `price`'s directives are
    live only when `price` is the function under test.
  - It is all compile time: the analyzer resolves each call to the mock or to the function, so
    codegen needs no globals, no branch and no restore on block exit, and Phase B has nothing
    to reset.
- **A mock that covers no call is an error**, and a stale mock is caught statically:
  `'#mock unitCost()' covers no call; nothing below it in this block calls 'unitCost'`. That is
  also the error when there are more mocks than calls. A mock in a block that does not call `f`
  could only have been meant for a call it cannot reach. A `pass` is checked the same way. An
  *uncovered* call is not an error: it runs inert.
- **The value is evaluated once, where the mock is written**, into a slot, the way a `let` is.
  Evaluating it at each call site would make `#mock f(): x` read whichever `x` the call site
  sees, which is a different variable as soon as anything shadows it.
- **Arguments are still evaluated** at a mocked call, left to right, then discarded. A call's
  arguments can hold calls and directives of their own, and skipping them would make a mock
  change more than the one function it names.
- **A `void` function is mocked with `skip`** (*decided*). It has nothing to yield, so
  `#mock log(): <expr>` is an error, and so is `skip` on a function that returns a value. A word
  of its own says what happens to the call, and it keeps `:` meaning "this is the value".
  *Rejected:* `#mock log():` with an empty value, which reads like a value someone forgot to
  write. `pass` works for a `void` function as for any other.
- **A builtin is mocked like any function** (*revised: the first version rejected `printLn`*).
  A builtin is often what a test most needs to keep out of a run: `printLn` is harmless, but a
  builtin that writes to disk or opens a socket would not be. Its mocks queue under one shared
  `FunctionBinding`, so it matches calls exactly as a declared function does. `printLn` is
  `void`, so `#mock printLn() skip` is its value-free form, and its argument still runs.
- **`()` is empty, and it matches the next call whatever its arguments.** Arguments inside the
  parentheses are rejected for now (`a function mock takes no arguments yet`). That leaves room for argument matching
  (`#mock f(1): 10`) without having to give the parentheses a second meaning later.

### Work items

- [x] **Parse** *(~1.5h)* — `ParseMock` looks for `(` after the name. If it finds one, the result
      is a new `MockCallDirective(position, name, namePosition, kind, value?)`, where `kind` is
      `Value`, `Skip` or `Pass` and only `Value` has a value. After `)` comes either `:` plus an
      expression, or the identifier `skip`, or the identifier `pass`. Like `view` and `mock`,
      `skip` and `pass` are contextual, not keywords. Anything else is
      `expected ':', 'skip' or 'pass' after '#mock f()'`. Trailing content goes through the
      existing `RequireNothingElseOnTheLine`. `AstPrinter` renders the new node. *Done when:*
      `DirectiveTests` holds whole-dump cases for all three forms and whole-string cases for each
      diagnostic, and a production lex of all three lines is still empty.
      *Done:* `MockCallDirective` with `MockKind { Value, Skip, Pass }`, parsed by
      `Parser.ParseMockCall` and printed as `MockCallDirective (1,1) f() skip`. Arguments are
      rejected **in the parser** (`a function mock takes no arguments yet`, at the first
      argument), so the node never carries any. Until the Analyze item lands, the analyzer reports
      `'#mock f()' is parsed but function mocks are not analyzed yet`, pinned by
      `DirectiveTests.AFunctionMockIsNotAnalyzedYet`, which the Analyze item replaces.

- [x] **Analyze** *(~2h)* — the name must resolve through `LookupFunction` to a `FunctionBinding`.
      The diagnostics, each asserted whole in `SemanticTests`:
      - `unknown function 'f'` (the same wording as a call)
      - `'x' is a variable; '#mock x' without '()' mocks it`
      - ~~`'printLn' is a builtin and cannot be mocked`~~ — *revised: a builtin is mockable,
        see the decision above*
      - `'main' cannot be mocked`
      - `cannot mock 'f' of return type 'i64' with a value of type 'f64'`
      - `'log' returns nothing; '#mock log() skip' mocks a void function`
      - `'#mock f() skip' is for a void function; 'f' returns 'i64', so give it a value`
      - `'#mock f()' covers no call; nothing below it in this block calls 'f'`

      The mock is **not** declared through `ScopeStack.Declare`, because `f` usually lives in the
      same scope and would collide. Instead, each scope holds a **queue of pending mocks per
      function name**, which a call consults before `LookupFunction` and which does **not**
      survive the function barrier. That is what keeps a nested `fn` body out of reach. A call
      takes the oldest pending mock of its name from the innermost scope that has one, after its
      arguments have been analyzed. Each `CallExpression` records what it resolved to (a value
      mock, a `skip`, a `pass`, or uncovered), so codegen does not repeat the lookup. A scope that exits with a
      mock still pending raises "covers no call".

      *Done:* each analyzer scope carries a `PendingMocks`, and a call reaches the scopes of its
      own function through `ScopeStack.WithinFunction`. A mock is keyed by the `FunctionBinding`
      it resolved to, not by name, so a nested `fn f` shadowing the mocked `f` does not take it.
      A covered call records its mock in `CallExpression.Mock`, shown in the typed dump as
      `<- #mock (3,3) value`. A constant named with `()` reads `'x' is not a function`, the
      wording a call uses, since the list above has none for it. A mock whose kind or value is
      wrong is still left pending, so its call does not also report "covers no call". The cases
      are in `MockCallSemanticTests`.

- [x] **Codegen** *(~1.5h)* — test mode only, since production never lexes the line. A
      `: <expr>` mock is emitted at its line as an `alloca` in `entry` plus a `store` of the
      value, exactly like a `let`. A call resolved to it emits its arguments, then a load of
      that slot, and no call instruction. A call resolved to a `skip` emits its arguments and
      nothing else. A call resolved to a `pass` mock, or uncovered, emits
      as today, until Phase D splits it into the live and inert bodies. No globals, no branches,
      nothing to restore on block exit.

      *Done when:* `--dump-llvm` of a production build of the fixture is byte-identical with and
      without the mock lines, and `TryVerify` passes in test mode.
      *Done:* `FunctionEmitter.EmitMockCall` stores the value into an `f.mock` slot, which is
      recorded in the emitter's `_mockSlots`, keyed by the directive. The emitter is per
      function, and so is a mock's reach. `EmitCall` switches on `CallExpression.Mock` after the
      arguments. The byte-identity check is
      `DumpIntegrationTests.FunctionMocksLeaveAProductionBuildUntouched`, and `TryVerify` in test
      mode is the fixture's test run.

- [x] **Fixture** *(~1.5h)* — `tests/fixtures/mock-function/main.suru` with:
      - the example above: a mocked call, a `pass` call and an uncovered call to the same
        function
      - two mocks above `f() + f()`, and two above `f(f())`, showing the matching order
      - a mock covering a call inside a `while` body (every pass yields the mock) and one
        covering the `then` call of an `if` whose `else` call stays uncovered
      - **the boundary**: a mocked `f` in `main`, also called from a function `main` calls,
        where the inner call runs the real `f` (`#view` shows both results)
      - argument side effects still happening at a mocked call (a `#view` inside an argument's
        callee)
      - a recursive function mocked inside its own body (the recursive call is replaced)
      - a `void` function with a `#view` in its body, called once under `skip` and once
        uncovered, where only the uncovered call's `#view` reports

      The rejections, including "covers no call" for one mock too many and for a mock whose
      only call is after its block ends, are `SemanticTests` cases, not fixtures.

      Run through `GetTestRun` twice; the second run re-parses what the first wrote.
      *Done:* every case above is in the fixture, with values chosen so that a mocked call and a
      real call differ. In the matching-order case, `f() - f()` stands in for `f() + f()`,
      because a sum reads the same in either order. `MockFunctionTests` checks both builds'
      stdout, each `#view`, and that annotating twice gives the same source.

- [x] **Docs** *(~1h)* — a `#mock` subsection in `doc/testing.md` for function mocks, and the
      directive table in [The directives](#the-directives), `CHANGELOG.md`, and `CLAUDE.md`'s mention of
      `#mock`.
      *Done:* `doc/testing.md` has a "`#mock f()` — stub a call" section: the three forms, one
      mock per call and where that call may be, what still runs at a mocked call, `skip`, what
      `pass` means until Phase D, and every diagnostic, each compiled against the current build.
      The directive table has a row for the function forms, and the table at the top marks
      Phase C built.

### Open questions

- **Argument matching.** `#mock f(1): 10`, or `#mock f(n): n * 2` with the parameters bound. Both
  fit inside the parentheses reserved above. Neither is needed for the first version.
- **A mock that is written but not reached at run time.** "Covers no call" is checked
  statically. A call that exists but sits in a branch the run did not take is a different case,
  and it is the same as any unreached directive. It is probably fine to say nothing, since
  `#mock` has no annotation to write `undefined` into.
- **Per-test values (Phase D, then B).** Once a test supplies the value, a function mock's value
  comes from a spec row (Phase D) or over the wire (Phase B), not from its line. The slot the mock
  is stored into is where that value lands, so the lexical shape carries over. A row may also
  hold `pass` (or, for a `void` function, `skip`) for the mock (Phase D, Change 8), so in a
  saved-test build the covered call chooses per test between loading the slot, doing nothing,
  and calling the live body.

---

## Phase D — tests are functions, test data is a spec

### The model

```
   price.suru  (the working copy)                 price.spec  (saved tests)
  ┌─────────────────────────────────────┐       ┌──────────────────────────────┐
  │ fn price(qty i64) i64 {             │       │ fn price {                   │
  │   #save bulk     (→ #spec bulk)     │ run   │   spec bulk {                │
  │   #mock qty: 10              m0 ────┼─ ok ─▶│     mock qty: 10             │
  │   #mock unitCost(): 5        m1     │ then  │     mock unitCost(): 5       │
  │   let total i64: qty * unitCost()   │ save  │     assert(total, 50)        │
  │   #assert(total, 50)         a0     │       │     mock tax() pass          │
  │   #mock tax() pass   ───────────────┼──┐    │   }                          │
  │   return total + tax(total)         │  │    │   spec single { ... }        │
  │ }                                   │  │    │ }                            │
  │                                     │  │    │                              │
  │ fn tax(t i64) i64 {        live     │◀─┘    │ fn tax {                     │
  │   #save price::bulk    (→ #spec …)  │       │   spec price::bulk {         │
  │   #mock rate: 2              m0 ────┼──────▶│     mock rate: 2             │
  │   ...                               │       │     ...                      │
  └─────────────────────────────────────┘       └──────────────────────────────┘
```

Terms used below:

- **Function under test**: the one function a run is about. The run **calls it directly**. It
  does not start at `main`, and `main` is just another function that can be tested.
- **Test**: a named row in a function's table. It holds one value per `#mock` and one expected
  value per `#assert`, in source order, each paired with the directive's name (`qty`,
  `unitCost()`, or an assert's actual expression). A function mock covers one call (Phase C), so
  a function called three times contributes three `unitCost()` pairs. A row saved before the
  code changed is matched to the new code by name and order (Change 3).
- **Working copy**: the values written in the source. It is the row you are editing, and it is
  what runs when you select a function without naming a test. It is also what a file run uses
  for a function that has no saved tests. Editing it is how you experiment: nothing reaches the
  spec until you `#save`. Later, the LSP re-runs the working copy as you type and updates its
  views and asserts without saving.
- **`#save` / `#spec` / `#load`**: three directives that move a row between the working copy and
  the spec, each followed by a test name (`bulk`, or `price::bulk` in a callee):

  | You write | On a run | Then the line becomes |
  |---|---|---|
  | `#save <name>` | after analysis, before the build, the working copy is written to the spec as `<name>`, whatever the run then does | `#spec <name>` |
  | `#load <name>` | before the build, the row `<name>` is written into the source's mock and assert values | `#spec <name>` |
  | `#spec <name>` | nothing; it records which test the working copy was last saved as or loaded from | unchanged |

  So `#spec` always says which test is in the source. To save edits back, you change `#spec` to
  `#save`. To switch tests, you change it to `#load` with another name. **A `#load` overwrites
  the working copy, and edits that were not saved are lost.** That is decided for now: the
  undo history is the safety net, and the LSP will give a gentler loop. A `#spec` whose values
  have since been edited raises no warning either. The line records where the values came from,
  not that they are unchanged. `#save` and `#load`
  rewrite themselves, so two runs of the same file are not the same operation. Neither waits
  for the run's outcome, because neither reads anything the run computes: `#load` writes the
  row into the source before the build, and `#save` writes the source's literals to the row
  before it. A run whose source is never rewritten (a build that failed, a channel failure)
  leaves the line as `#save` or `#load`, and the next run does it again.
- **Live / inert**: a live function's directives run in this run. An inert function runs its
  production body, and its directives are comments.

Rules:

1. **A run has exactly one function under test**, and that function is live.
2. **A live function's calls are resolved by the mock covering them** (Phase C). A mock yields
   its value. A `pass` runs the callee live. A call with no mock runs the callee inert. Phase C's
   scope is lexical, so the analyzer decides at compile time which mock covers each call. A
   function mock's saved value may be a literal or `pass`, so whether that mock yields a value or
   runs the callee live is part of the test's row (*decided*, Change 8). The set of live
   functions in a test is the closure of `pass` edges from the function under test, so it is
   **static per test**: fixed by the row, known before the run, and never changed during it. The
   passed callee may have directives of its own or none.
3. **A live function other than the one under test takes its values from `calledFrom`**: its
   block named after the function under test, then the test, `fn tax { spec price::bulk { ... } }`.
   A function has one `fn` block and a test one `spec` block in it, so neither can appear twice
   (Change 1). The path is the same at every depth: a callee
   reached through two `pass`es is keyed by the root test, not by the chain (*decided*).
   Because of this, a function has **one** live body, whose values depend on the test id and not
   on the path that reached it.
4. **Only a live function's directive lines are annotated.** An inert function's lines stay
   byte-identical. They are not written `undefined`, because `undefined` claims the line was
   considered and not reached. In a run of several functions (a file or folder run), each
   function's lines are written only by the run in which it is the function under test, so
   one line never has two writers.
5. **An unmocked parameter of the function under test is `undefined`.** A test has no caller to
   pass arguments, so mocking a parameter is how you give it one. A mocked parameter is saved
   like any other mock. Leaving a parameter unmocked is the user's choice, not an error: it
   brings in the `undefined` **value** (its rules are at the top of D.2, where it is built).
   That value absorbs every operation it takes part in, so `#view n * 2:` with `n` unmocked
   writes `undefined` rather than a number that looks like an answer. A parameter of a live
   *callee* has a real caller and is never `undefined` on that account.

### Feasibility

**What the language already gives this, at no cost:**

- **Functions capture nothing.** A body sees its parameters, function names and constants, and
  no enclosing variable. So every function, nested ones included, can be the entry point of a
  run with nothing to set up. This is the property that makes "tests are on functions" cheap,
  and it should be kept on purpose if closures are ever considered.
- **Phase C's lexical resolution** decides at compile time which mock covers each call site.
  Whether that mock is a value or `pass` comes from the test's row, which is a literal compiled
  into the binary, so nothing about it depends on what the program computes.
- **Directive ids** already map frames back to lines. A test id is the only new key.
- **Each file compiles alone**, and there are no imports, so a folder run is simply a loop over
  files. `calledFrom` can only name a function in the same file today, which is also what keeps
  the spec file self-contained.

**What it costs:**

- **Two bodies per function in a test build**: a live one and an inert one. The inert body is
  what production emits, so it is existing code with directives skipped. Code size doubles in
  test builds only, and production does not change by a byte.
- **One binary per file, one process per test.** All saved values are literals (see "Changes"),
  so every test's values compile into the binary. One global, the test id, is read once at entry
  and never written. Process isolation means there is nothing to reset between tests.
- **Matching saved values to changed code.** This is the hard part, and the one that cannot be
  skipped. A positional row applied after someone swaps two `i64` mocks type-checks and is
  silently wrong, which is worse than having no saved tests at all. Change 3 settles it by
  matching on names and order, with anything unplaceable made `undefined`.
- **Keeping the source and the spec in sync.** This is settled by `#save` / `#load` / `#spec`.
  `#load` is the one new kind of rewrite: until now the compiler only wrote after a directive's
  terminator, and `#load` also rewrites a mock's value and an assert's expected value.

- **The `undefined` value** (rule 5). This is the largest new piece. A live body carries a
  "defined" bit beside every value, so an `i64` becomes `{ i64, i1 }`, and every operator,
  comparison, `and`/`or`, call and directive has to respect that bit. It is test-only: inert
  bodies are production code and never see the tag, as required: a production layout must not
  gain a word for a feature production never sees. Where a tagged value meets untagged code, at a call
  from a live body into an inert one, the callee is not run (D.2).

**What it does not need:** Phase B, modules, or any new C in the shim beyond reading one
environment variable and D.2's `suru_stop`.

**Verdict: feasible, ~54.5 h, with no blocking unknowns.** The semantics that carried the risk
are decided (see "Decided"), including how `undefined` meets control flow. No question remains
open.

### Changes to the design as given, and why

1. **The file is written in the source's directive syntax**, not the single-quoted form in the
   sketch: `fn price { spec bulk { mock qty: 10 ... } }`, where each line is its directive's
   source line without the `#`. *(Revised: the first version was strict JSON, read with
   `System.Text.Json`, and told a function mock's `"pass"` from a literal only because no literal
   is spelled `pass`. A reader of the JSON could not see that rule, and a later Suru could break
   it. Once values are Suru syntax, reading one needs the Suru parser anyway, so JSON only added
   a second syntax and its escaping.)* It is read with the Suru lexer and a small grammar of its
   own. A function has one `fn` block and a test one `spec` block within it, so neither can
   appear twice. The writer's output is deterministic (fixed order, two-space indent, one line
   per directive) so a spec diffs cleanly in review. Only the C# side touches it.
2. **Values are Suru syntax**, kept as written (`10`, `0xff`, `1.5`, later `"a string"`), parsed
   by the Suru parser and type-checked against their directive. They will grow into object
   literals, for partial mocks, with no change to the file's shape. `pass` and `skip` are
   syntax, as in the source, never values.
3. **A test is a list of directive lines** in source order, not a positional list under a
   `columns` header. *(Revised: the first version stored a header and rejected the whole spec
   when it no longer matched the code, which left no way to keep the other saved tests when one
   was re-saved.)* A saved test is aligned with the code's directives by kind, name and order,
   mocks and asserts together, diff-style, with the other names anchoring repeated ones. A line
   is used only if every best alignment places it on the same directive. A directive left without a
   value is **`undefined`** (an assert without one fails), and the report names it and says why:
   `'price::single' has no saved value for '#mock fee'`. A line that matches nothing is ignored.
   So a code change never makes a spec unreadable or a value land on the wrong directive. The
   one edit matching cannot see is a swap of two directives with the same name. Stable ids in the
   source would catch that, and stay possible later. The rules are in
   [spec-file.md](../spec-file.md#matching).
4. **Saved values must be literals**, the same rule as a file-level constant. `#save` refuses
   `#mock x: y + 1`. That is what lets one binary hold every test as data, and later lets Phase B
   send a value over the wire. Text of an expression cannot travel without a compiler at the
   other end.
5. **A run of more than one test never rewrites a source file.** A `#view` line holds one value,
   and ten tests of `price` have ten. Only a working-copy run annotates. A saved-test run reports
   on the terminal and in the exit code, and leaves every source untouched. That also keeps
   `suru test <folder>` safe to point at a tree.
6. **A nested function is named `outer.helper`**, the same as its codegen symbol, both in the
   spec keys and in the selector.
7. **A function with no directives needs no row.** A live callee with no mocks and no asserts is
   just run, so `calledFrom` is only needed where there is data to put in it.
8. **A function mock is saved as a value or as `pass`.** One saved test can stub `unitCost`
   (`mock unitCost(): 5`) while another runs the real `unitCost` live (`mock unitCost() pass`),
   both from the same `#mock unitCost()` line. The line's name is `unitCost()` either way, so
   switching between a value and `pass` changes nothing about matching. A variable mock has no
   `pass` form, by grammar. A mock of a `void` function is `skip` or `pass`, never a value.

### Alternatives considered

- **`calledFrom` stored under the test, not the callee**:
  `fn price { spec bulk { ... through tax { ... } } }`. All of one
  test's data is then in one place. Deleting or renaming a test cannot leave orphans in other
  functions, and `#save price::bulk` in `tax` writes into `price`'s entry. The sketch's layout
  keeps data next to the function whose directives use it, which reads better when you open
  `tax`, but it needs an orphan check (D.5). Both cost the same to build. *Proposed:* keep the
  sketch's layout and add the orphan check, unless you would rather have no orphans at all.
- **Snapshot asserts**: `#save` stores the *actual* value each `#assert` saw, rather than the
  expected value written in the source. That is less typing and the usual "golden" workflow, but
  a wrong answer gets pinned as right. *Decided:* store the written expected value. Snapshotting
  could come later as an opt-in.
- **Recompile per test** instead of one binary per file. It is the simplest possible
  implementation (spec values replace the source literals before codegen), but it costs one
  `cc` per test, roughly a minute for a few hundred tests. Fine as a first slice of D.4 if the
  per-test-id codegen proves fiddly. It should not be the end state.
- **Cases written inline in the source** (`#case bulk: qty=10, ...`). No second file, but a
  function with twenty tests becomes mostly test data. The separate file is the right call.

### Work items

#### D.1 The function under test, working copy only

Ends with `suru test price.suru::price` running `price` directly with its source values, with
callees live or inert by rule 2. No spec file yet. This alone resolves the TODO in
`directives-in-function`.

*Built.* Two decisions were made while building it. First, **`suru test file.suru` with no
`::function` is an error** (`name the function to test: …`) until D.4's discovery gives a file
run something to do. So every run annotates exactly its live set, and rule 4's "own lines only"
for file runs waits for D.4 too. Second, **the parameter rule** that stands in for D.2: a
parameter of the function under test must be mocked by a `#mock` directly in the body, outside
any nested block, before the first statement that reads it.

- [x] **Selector** *(~2h)* — `<path>[::<function>[::<test>]]`, read by the CLI into a
      `Result<TestSelector, ArgsError>`. `<path>` is a folder or a `.suru` file. `<function>` is
      a dotted name. `<test>` is the rest of the argument, so it may hold `::` and `/`. `suru test`
      with no argument means the current folder. Asserted whole in the CLI tests.
      *Done:* [TestSelector](../../src/Suru.CLI/TestSelector.cs) parses the whole grammar, and
      `Spec` rejects what is not built yet: no function, and a test name
      (`saved tests are not supported yet ('::bulk')`). `TestCommand` rejects a folder, since
      that check needs the filesystem. The cases are in `TestSelectorTests` and `SpecTests`.
- [x] **Test entry** *(~1.5h)* — in test mode, the C `main` wrapper calls the selected function's
      live body instead of `suru.main`, passing every parameter as `undefined` (D.2). Until D.2
      lands, the entry rejects a function under test that reads an unmocked parameter, so the
      first slice never computes with a placeholder. `run-started`/`run-finished` are unchanged.
      *Done:* [TestEntry](../../src/Suru.Compiler/Semantic/TestEntry.cs) resolves the name
      (`no function 'x' in …`, and `'outer.h' names more than one function in …` for two blocks
      each declaring `h`) and checks the parameters. The read is reported at its position:
      `'price' is under test and reads its parameter 'qty' before mocking it; add '#mock qty: <value>' above it`.
      The wrapper passes zeros, which the rule guarantees are never read. (D.2's **Turn it on**
      has since removed the rule: an unmocked parameter is `undefined`.) A function declared in
      unreachable code is now emitted too, so it can be selected. D.2's **Turn it on** removes
      the rule.
- [x] **Live and inert bodies** *(~4h)* — each function is emitted twice in test mode,
      `price.live` and `price`. Inert is the production emission with directives skipped (and a
      mocked constant loaded from its global, see "Mocking a constant" under Later). In a
      live body, a `pass` call targets `callee.live`, an uncovered call targets `callee`, and a
      mocked call reads its slot. In an inert body every call is a production call. *Done when:*
      production `--dump-llvm` is byte-identical to before, and test mode passes `TryVerify` with
      a function that is reached both live and inert in one run.
      *Done:* only the live set gets a `.live` body, since it is known before codegen. The
      functions declared inside a body that is emitted twice are emitted once and rebound the
      second time. `mock-function::logs` calls `log.live` and `log` in one run, and
      `DumpIntegrationTests.AProductionBuildHasOneBodyPerFunction` checks the production side.
- [x] **Annotate the live set only** *(~1.5h)* — each directive records its owning function, and
      the analyzer computes the live set from the function under test. `TestRun` starts only
      those directives at `undefined` and leaves every other line untouched.
      *Done:* no node records its owner. [FunctionBody](../../src/Suru.Compiler/Parse/Ast/FunctionBody.cs)
      walks one function's own code, nested `fn` bodies excluded, and `TestRun.Report` collects
      the live functions' directives through it. Each call records the declaration it resolved
      to (`CallExpression.Target`), which is what the live set follows.
- [x] **Migrate the fixtures** *(~2h)* — every fixture that tests through `main` runs as
      `::main`. `directives-in-function` becomes the showcase: `square` is tested directly, and
      `main` calling it with no `pass` leaves `square`'s lines alone. Update the file's TODO.
      *Done:* `CompiledFixtures.GetTestRun(name, function)` copies a fixture once per function.
      `mock-function` is tested one case function at a time. Its annotations start bare, so each
      check proves that the run wrote the value. The TODO in `directives-in-function` is gone.

#### D.2 The `undefined` value

`undefined` is a **test-mode-only value that absorbs every operation it takes part in**. It
exists because a test build is allowed to be partial: you mock the inputs you care about, and the
ones you did not have no value to speak of. The alternatives are worse. Refusing to run until
every input is mocked kills the interactive loop (poke one value, look at the result), and
defaulting the rest to zero produces a number that looks like an answer and is not one.

```suru
fn area(width i64, height i64) i64 {
  #mock width: 2                       // height was not mocked
  #view width * height: undefined
  return width * height
}
```

The rules:

- **Poisoning is total.** `undefined + 1`, `undefined = 1` and `-undefined` are all `undefined`.
  A comparison against `undefined` is *not* `false`: treating it as a `bool` is the mistake this
  design exists to prevent. It inhabits every type, so it never causes a type error of its own.
- **It never reaches production.** It cannot be spelled in source, and it comes only from
  test-mode constructs, so `suru build` has nothing to represent. The tag that carries it is a
  codegen-mode decision, not a type-system one.
- **It comes from one place first:** unmocked parameters of the function under test, and nowhere
  else yet. The rules are exercised on that one narrow case before anything else can produce the
  value. (`#view-step-N`'s step that never happened is a different thing: an unreached
  directive, which already annotates `undefined` with no value involved.)
- **`#view` writes it as `undefined`**, the same way it writes `42`.
- **`#assert` on it is a failure**, written `fail, got undefined`. Counting it as a pass would
  make an under-mocked test silently green, the one outcome worse than a red one.
- **An undefined `if` or `while` condition stops the run** (below).
- **`and`/`or` with an undefined left side is undefined, and the right side is not evaluated**
  (*decided*). The right side's calls might not run in a real run, so running them would show
  effects that may never happen.
- **A call that production code would have to take an undefined argument does not run**
  (*decided*). That means a call from a live body to an inert body, or to `printLn`, with any
  undefined argument. Its arguments are still evaluated. A non-`void` call yields undefined, and
  a `void` one is skipped **silently**: reporting it would need a runtime event and call-site
  ids, and that is not worth building yet.

The tasks are ordered so that `undefined` can occur only once everything that consumes it
handles it. Until **Turn it on**, the D.1 parameter rule stays in place and the wrapper passes
defined zeros, so each task before it lands with no change to any run's results.

- [x] **Representation and operators** *(~4h)* — in a live body only, a value is `{ T, i1 }`.
      Live bodies take their parameters and return their result tagged, and `let`, assignment,
      `return` and mock slots carry the tag. Every unary and binary operator yields undefined if
      any operand is undefined, and this includes `=`, which yields an undefined `bool`, not
      `false`. `and`/`or` with a defined left side that decides the result do not look at the
      right side, exactly as today. With an undefined left side the result is undefined and the
      right side is not evaluated. Constants and literals are always defined. An assignment or
      `#mock` of a defined value makes a slot defined again, and of an undefined one makes it
      undefined. *Done when:* production `--dump-llvm` is byte-identical, and a live body that
      never meets an undefined value computes the same results as its inert twin across the
      existing fixtures.
      *Done:* an expression yields a value and its defined bit, and the bit is the struct
      `{ T, i1 }` only at a slot, a parameter, a result and a mock slot. So a live body takes and
      returns tagged values (`price.live({ i64, i1 } %qty)`), the inert twin keeps the production
      signature, and a `pass` call packs its arguments and unpacks its result. That part of
      **Calls** was done here, since the IR is invalid without it. A constant `true` bit is dropped
      rather than ANDed. An integer `/` or `%` divides by 1 when its divisor is undefined, so a
      value that is not there cannot trap. The wrapper passes defined zeros until **Turn it on**.
      `if`/`while` conditions, `printLn`, inert-call arguments and `#view`/`#assert` still read
      the bare value, each until its own task below. `LiveBodyTests` runs eight fixtures'
      `main` live and compares the output with production, and
      `DumpIntegrationTests.ALiveBodyTakesAndReturnsTaggedValues` checks the signatures.
- [x] **Calls** *(~1h)* — (a `pass` call's tagged arguments and result came with the
      representation.) A call to an inert body or to `printLn` with any undefined
      argument evaluates its arguments and then **does not run the callee**, because production
      code cannot hold the tag. A non-`void` call yields undefined. A `void` call is skipped
      silently.
      *Done:* `RunIfDefined` branches around the call on the AND of its arguments' bits, into
      `square.run` / `square.end` (`printLn.run` for the builtin). A non-`void` result is a phi
      whose skipped edge carries a zero that is never read, since its bit is the same AND. When
      every bit is the constant `true`, as for literals and constants, there is no branch at all.
      The `live-calls` fixture calls an inert function on a variable from a live `main`.
      `LiveBodyTests` checks it prints what production prints, and
      `DumpIntegrationTests.ALiveBodyRunsAnInertCallOnlyOnDefinedArguments` checks the guard.
- [x] **Frames and annotations** *(~1.5h)* — a `view` frame can carry the value `undefined`, and
      `#view` writes it. An `#assert` with an undefined side is a **failure** (an under-mocked
      test must never be silently green), and is written
      `#assert(total, 50): fail, got undefined` (*decided*). An *unreached* assert keeps its plain
      `undefined`, which is neutral, so the two never share a spelling. `doc/test-protocol.md`
      gains the `undefined` value.
      *Done:* the value is the word `undefined` in the field itself (`Frame.Undefined`), not a
      field of its own, since no `i64`, `f64` or `bool` rendering can spell it. The emitted code
      selects the field's format at runtime between the value's own and the word, and still
      passes the raw value, which `printf` drops when the format has no conversion. A constant
      `true` bit selects nothing, so a frame of defined values is unchanged. An assert's outcome
      is `pass` only when it is equal **and** both sides are defined. `TestRun` needed no change:
      `fail, got undefined` falls out of the existing failure text. Nothing produces the value
      yet, so `TestChannelTests.AnUndefinedValueIsViewedAndFailsItsAssert` drives the harness
      with a C child sending exactly what the emitted code would, and
      `DumpIntegrationTests.ALiveBodyReportsAnUndefinedValueAsSuch` checks the IR.
- [x] **Control flow on `undefined`** *(~2.5h)* — an `if` or `while` whose condition is undefined
      **stops the run** there (*decided*). The emitted code calls the shim's `suru_stop(line,
      column, reason)`, which sends a `stopped` event with the condition's position and the
      reason `undefined-condition`, then ends the process with `exit(1)`, so `run-finished` is
      never sent. The event carries a position rather than an id because only directives have
      ids, and the `if` line is never annotated, so a position is all the diagnostic needs.
      `stopped` is the one way a run ends on purpose before its end, and fail-fast reuses it with
      the reason `assert-failed` (see Later). `doc/test-protocol.md` gains the event. The harness
      reports `main.suru(4,3): 'price': the condition of this 'if' is undefined; mock 'n' to run past it`,
      naming the parameters of the function under test that are read before any `#mock` directly
      in its body. That is what D.1's `TestEntry.CheckParameters` computes today, returned as names
      instead of errors. They are the only source of `undefined` yet. `TestRun` gets a
      third ending besides finished and crashed: in a **stopped** run, every directive
      that sent no frame is written `undefined`, as after `run-finished`, and every one that
      did send a frame keeps its value. Unlike a crash, the source **is** annotated, because
      everything up to the stop is known. `TestResult` records the stop. A stopped run counts as a
      **failed** test without counting as crashed, so an under-mocked test is never green, and it
      saves nothing. *Rejected:* running neither arm, which makes a `while` loop vanish, and
      running both, which is meaningless once the arms assign.
      *Done:* `Decided` guards a live condition whose bit is not a constant `true`. It branches into
      `if.go` or `while.go`, or else into `if.stop` / `while.stop`, which calls `suru_stop` and then
      `unreachable`. The position is the `if`/`while` keyword's, which is the statement's, and
      `TestRun` finds the statement by it among the live functions' code to name the keyword.
      `TestEntry` returns the unmocked names beside its errors as `TestEntryPoint.Unmocked`, so
      `TestRun.Report` now takes the whole entry. A reason other than `undefined-condition`, or a
      position with no `if`/`while`, is a channel error. The CLI prints the stop in place of
      `the program exited with 1`. Nothing produces the value yet, so
      `TestChannelTests.ARunStoppedOnAnUndefinedConditionKeepsWhatItReported` calls the real
      `suru_stop` from a C child, and `DumpIntegrationTests.ALiveBodyStopsOnAnUndefinedCondition`
      checks the IR.
- [x] **Turn it on** *(~2h)* — the wrapper passes every parameter of the function under test as
      undefined, `{ 0, false }`, and the D.1 parameter rule is removed. `CheckParameters` survives
      only as the source of the names in the stop diagnostic, and `TestEntryTests` changes to
      match. A fixture, `tests/fixtures/undefined/`, run through `GetTestRun` twice: a parameter
      left unmocked and viewed through an operator, an assert written `fail, got undefined`, an
      inert call that is not run, `and` with an undefined left side, and a run stopped at an
      `if`. Docs: `doc/testing.md` (the parameter rule becomes the `undefined` value, and the
      stopped run), `CLAUDE.md` (the test-mode paragraph's parameter sentence and the
      `TestEntry` wording), `CHANGELOG.md`.
      *Done:* `TestEntry.Prepare` no longer fails on a parameter. `UnmockedParameters` gives
      names only, and they become `TestEntryPoint.Unmocked`. LLVM prints the wrapper's
      `{ i64 0, i1 false }` as `zeroinitializer`. The fixture has one function per case, plus a
      mocked parameter for contrast and a stop at a `while` that names two parameters.
      `UndefinedTests` checks each case's lines, its output and its counts, and that a rerun
      reproduces them.

#### D.3 The spec file and `#save`

- [x] **Spec the format** *(~1h)* — `doc/spec-file.md`: `fn` blocks, `spec <test>` and
      `spec <root>::<test>` blocks, directive lines in source order, values as Suru syntax,
      matching, and the deterministic layout.
      *Done:* [spec-file.md](../spec-file.md). It also fixes the rules the other items assumed:
      only a file that is not a spec is an error (off the grammar, a block twice, a value that is
      not constant data), a literal is stored as written (`0xff` stays `0xff`), names are sorted
      ordinally, and a save replaces only the blocks it saves. *Revised* from a JSON format, so
      that `pass` is syntax rather than a reserved string (Change 1).
- [x] **`SpecFile` read and write** *(~4h)* — `src/Suru.Compiler/Testing/`, the Suru lexer and a
      recursive-descent reader for the spec grammar, values parsed by the expression parser,
      `Result<SpecFile, SpecError>` on read with the error's position. *Naming:* `Spec` is already the CLI's command-line
      reader, so this is `SpecFile` and `TestSpec*`, never a bare `Spec`. Unit tests round-trip a
      file byte for byte.
      *Done:* `SpecFile` holds `TestSpecFunction` → `TestSpec` (with `Root` set for a callee
      block) → `TestSpecMock` / `TestSpecMockCall` / `TestSpecAssert` lines. Each value is a
      `TestSpecValue` that keeps its text as written beside its parsed expression. `SpecReader`
      reads in test mode, so a `#` line is an error rather than a dropped comment, and
      `SpecWriter` writes the layout. Three supporting changes were needed. The lexer gained
      `Dot` and `ColonColon`, which the `#save` grammar will reuse. A `Token` carries its source
      offsets, so a value's text is a slice of the file. `LexException`/`ParseException` carry
      their position apart from their message, so an error inside a value becomes a
      `SpecError` without parsing the position back out of a string. Errors use the
      compiler's `path(line,col)` form, and spec-file.md now says so. `SpecFileTests` covers the
      round trip, normalization, and every rejection.
- [x] **Matching** *(~3h)* — each function's directive names, mocks and asserts in source order
      with nested `fn` bodies excluded, aligned with a saved test as in
      [spec-file.md](../spec-file.md#matching), on kind and name: longest alignment, a line kept only when every
      longest alignment agrees on it, unmatched mocks `undefined` (a `void` function mock
      `skip`), unmatched asserts failing, and a value that no longer type-checks unmatched. The
      result names each unmatched directive and why. A pure function over two name lists,
      unit-tested on its own: an insert, a removal, a swap, a rename, and the ambiguous run of
      repeated names.
      *Done:* `Alignment.Of` is the pure part, over two key lists. It never enumerates the
      alignments: a pair is in some longest one when the prefix and suffix LCS tables add up
      around it, and a line is left out by some longest one when they add up around a split of
      the code. A line is matched only when it is never left out and has one possible partner.
      Otherwise it is ambiguous if it has a partner at all, and missing if not. `SpecMatch.Of`
      takes an analyzed function and one `TestSpec`. It aligns the function's own mocks and
      asserts (`#view` has no saved value), then type-checks each matched pair, so a stale value
      does not move the anchors. A function mock's type is read from the call its directive covers.
      An assert is named token by token, as spec-file.md says: spacing does not count, while
      parentheses and a literal's spelling do. The parser keeps the actual expression as written
      in `AssertDirective.ActualText` for this, since the tree drops both. The result is `Matched`, `Unmatched` (`Missing`,
      `Ambiguous` or `WrongType`) and `Ignored` lines, each with a `Describe(test)` sentence. What
      a run does with an unmatched directive is left to the run. `AlignmentTests` and
      `SpecMatchTests` cover it.
- [x] **Parse `#save`, `#load`, `#spec`** *(~2h)* — each is followed by `<name>` or
      `<function>::<name>`, one shared grammar. A test name is an identifier, as it is in the
      spec file, so it holds no space and no `::`, the selector's separator, and `price::bulk`
      reads the same in a directive, in the spec and on the command line. `TestSelector` still lets `<test>` hold `::` (D.1);
      it is tightened to match here. A function has at most one of the three. In the `::` form,
      the named function must exist, and the function holding the directive must be in the live
      set of its working copy (the one `#save` runs from):
      `'#save price::bulk': 'tax' is not passed through from 'price', so its directives never run in price's tests`.
      `#spec` is otherwise inert: it changes nothing a run computes, and a saved-test run
      ignores all three.
      *Done:* the three are one `TestRefDirective` with a `TestRefKind`. *Decided:* it must be
      the **first line of the function's own body**, since it names the test the whole
      function's directives belong to, and one inside a block or an arm would read as
      conditional. That rule also makes "at most one" fall out: a second one is not first. A
      callee's root must name exactly one function and not the holder itself. The live-set check
      reuses `TestEntry.LiveSet`, and runs only on a file with no other error, since it follows
      the `pass` mocks that analysis resolves. Codegen emits nothing for any of the three.
      `TestSelector` rejects a test name that is not an identifier. `DirectiveTests`,
      `TestRefSemanticTests` and `TestSelectorTests` cover it, and the `mock-function` fixture
      checks that a run leaves a `#spec` line, and its callee's, as written.
- [x] **Literal rule** *(~1h)* — a function with a `#save` must have literal mock values and
      literal assert expected values:
      `'#save' stores literals; '#mock x: y + 1' is an expression`. A `#mock f() pass` line
      is saved as `mock f() pass`, and a `#mock f() skip` line as `mock f() skip` (Change 8).
      *Done:* `Expression.IsLiteral` is the one constant-data rule, shared by a file-level `let`,
      `SpecReader` and this check. The analyzer runs it after a body whose first line is `#save`,
      over the function's own directives only (`FunctionBody`), so a nested `fn` is checked only
      under its own `#save`. A callee's `#save price::bulk` is checked the same way. `pass` and
      `skip` are syntax and always pass, and `#load` and `#spec` are not checked. The parser now
      keeps each value as written (`MockDirective.ValueText`, `MockCallDirective.ValueText`,
      `AssertDirective.ExpectedText`) beside the existing `ActualText`, which the message quotes
      and Save will store. `TestRefSemanticTests` and `DirectiveTests` cover it.
- [x] **Save** *(~2h)* — a working-copy run of one function writes its row, and the rows of
      every live callee that has a `#save` naming this test, replacing only those rows. The save
      happens **after analysis and before the build**, so it does not depend on how the run
      ends (*decided*): a failed assert, a crash, a stop or a timeout says something about the
      code, not about the test, and a test written ahead of the code it checks is meant to fail.
      A code change can also make a test that passed hang, so even a timeout is no reason to
      refuse it. A saved test that fails keeps failing in saved-test runs until the code is
      fixed, with no second save. Only a file that does not analyze saves nothing, since the
      literal rule and the live-set check are what make a row storable. Each of those `#save`
      lines then becomes `#spec`, in the same source write as the annotations. The spec is
      written atomically (temp file + rename), and **before** the source, so a crash between the
      two leaves a `#save` that saves again rather than a `#spec` naming a row that was never
      written. A run that never writes the source (a channel failure) leaves `#save`, and the
      next run writes the same row again. The CLI says what it saved, e.g. `saved 'bulk'`.
      *Decided:* a callee's `#save price::bulk` is saved only when `price`'s own first line is
      `#save bulk` or `#spec bulk`, so one run never writes blocks of two tests. Otherwise the
      run warns `'#save price::bulk' in 'tax' was not saved: 'price' holds no test 'bulk'`. A
      `.spec` that does not parse fails the run and is left as it is.
      *Done:* `Compiler.Build` is split into `Analyze` and `Emit`, and `Test` runs `SpecSave.Save`
      between them. `SpecSave.Plan` is the pure part: it builds each row from the holder's own
      mocks and asserts, kept as written, and replaces only that block. `Save` reads the spec
      only when there is something to save, and renames a temporary file over it. `TestRun.Report`
      takes the saved `#save`s and rewrites each to `#spec` in the annotation write. `TestResult`
      carries `Saved` and `Unsaved` on every path, a failed run's included, and `suru test`
      prints `saved 'bulk' of price, tax to main.spec`. `SpecSaveTests` covers the rows and the
      merge, and `SaveTests` runs the `save` fixture: a failing assert, a stop and a killed run
      all save.
- [ ] **Load** *(~2h)* — a `#load <name>` is resolved **before the build**: the row is read and
      matched to the code exactly as for a saved test, each matched mock's value and assert's
      expected value in the source is replaced by the row's literal, and the line becomes
      `#spec <name>`. A directive the row has no value for keeps its source value, since the
      source cannot spell `undefined`, and the run names it:
      `'#load single': no saved value for '#mock fee'; it keeps its value in the source`. A
      function mock's line takes the saved line's form as well, so `mock f() pass` makes it
      `#mock f() pass` and `mock f(): 3` makes it `#mock f(): 3`. The run then proceeds on the rewritten source, so you see the loaded
      test's views at once. A row that does not exist is an error, and the source is left
      untouched: `'#load bulk': 'price' has no saved test 'bulk'`. A `#load price::bulk` in a
      callee loads its `calledFrom` row the same way.

#### D.4 Running saved tests

- [ ] **One binary per file** *(~5h)* — the wrapper reads `SURU_TEST_CASE` once and switches to
      that test's function under test. Each live mock's value is a `switch` over the test id,
      whose cases are literals. A call covered by a function mock is a `switch` too, and each
      case either loads that test's literal or calls `f.live` (Change 8). So a function gets a
      live body if any test passes into it. That one global, the test id, is never written
      after entry.
- [ ] **One process per test** *(~2h)* — the driver runs each selected test in its own process
      over its own channel and keeps the results apart. A crash or timeout fails that test only.
      Saved-test runs never rewrite a source (Change 5).
- [ ] **Discovery** *(~2.5h)* — a folder means every `.suru` below it, recursively, skipping
      `build/`. For each function in a selected file, the run takes its saved tests, or, if it
      has none, its **working copy** whenever the function holds any directive. A function with
      saved tests runs its working copy only when it is selected by name (*decided*), so a CI
      run never depends on what happens to be in the source. A file with no
      `price.spec` is not an error: it runs every function's working copy, reports which
      asserts held and which failed, and annotates each function's lines from its own run
      (rule 4). Saved-test runs annotate nothing (Change 5).
- [ ] **Reporting** *(~1.5h)* — one line per test (`price.suru::price::bulk  pass`). Diagnostics
      are positioned at the directive and tagged with the test name. The summary counts tests as
      well as asserts. The exit code is non-zero if any test failed.

#### D.5 `calledFrom`

- [ ] **Callee rows** *(~3h)* — when the test id selects `price::bulk`, each live callee with
      directives takes its `spec price::bulk` block. Which callees are live depends on the test's
      row (Change 8), so a row is needed only for a test in which the callee is live. A missing
      row is matched like an empty one: every directive is unmatched, so `undefined`, and named in
      the report. It is never quietly filled with the source values.
- [ ] **Orphans** *(~1h)* — an entry for a function that no longer exists, and a `calledFrom` key
      that names a function or test that no longer exists, are ignored by a run and listed in its
      report. They are not errors, and a save keeps them: a renamed function's tests are still
      there to move across by hand.

#### D.6 Fixtures and docs

- [ ] **Fixtures** *(~3h)* — `tests/fixtures/spec/`: a function with two saved tests, a callee
      passed live with `calledFrom` rows, a callee left inert, one `#mock` line that is a value
      in one test and `pass` in another, a nested function tested directly, a file with no spec
      run on its working copies, and a spec saved before the code changed (a mock added, one
      removed, two swapped). The `undefined` cases are D.2's fixture. The
      rejections are `SemanticTests` cases, not fixtures. A fixture's `.spec` is copied into the
      temp root together with its source.
- [ ] **Docs** *(~1.5h)* — `doc/testing.md`: tests are functions, selection, `#save`, and the
      spec file (D.2 documents `undefined` itself). Remove those items from its "Not yet
      supported" section.
      `CHANGELOG.md`, and `CLAUDE.md`'s test-mode paragraph and commands.

### Decided

- **Selector:** `dir/file.suru::fn::test`. An all-slash form would be ambiguous whenever a folder
  is named like a function.
- **Source ⇄ spec:** `#save` → `#spec` whatever the run's outcome, `#load` → `#spec` before the build, and
  `#spec` names the test that is in the source (see "The model").
- **A saved assert stores the expected value** written in the source, not a snapshot.
- **An uncovered call runs the callee inert.**
- **`calledFrom` is keyed by the root test** at every depth, so each function has one live body.
- **An unmocked parameter of the function under test is `undefined`**, by the user's choice.
- **A `#load` overwrites unsaved edits**, and an edited `#spec` gets no warning. The LSP will later
  run the edited working copy live without saving.
- **One mock covers one call** (Phase C, revised). Three written calls take three mocks.
- **The spec file is `price.spec`** next to `price.suru`.
- **A saved row is matched to the code by name and order** (Change 3). Whatever cannot be placed
  is `undefined` and reported, never guessed, and never makes the spec unreadable.
- **A file with no spec runs its working copies** and reports which asserts held and which failed.
- **A function mock is saved as a value or as `pass`** (Change 8), so the live set is static
  per test, not per function. A passed callee may have directives of its own or none.
- **An undefined `if` or `while` condition stops the run**, and the stopped test fails. The
  `stopped` event carries the condition's position, not an id.
- **A call from a live body to an inert body or `printLn` with an undefined argument is not
  run.** A non-`void` one yields undefined, and a `void` one is skipped silently.
- **`and`/`or` with an undefined left side is undefined**, and the right side is not evaluated.
- **An assert on an undefined value is written `fail, got undefined`**. An unreached assert keeps
  its plain `undefined`.
- **In a file run, a function with saved tests runs only those.** Its working copy runs only
  when it is selected by name.

### Open questions

None. The one remaining *Proposed* item is the `calledFrom` layout under "Alternatives
considered".

---

## Phase B — one binary, many runs

> **Revisited after Phase D.** This phase was written as the payoff, back when "many runs" meant
> "a `cc` per test case". Phase D removes that cost another way. One binary per *file* holds every
> saved test of that file as literal data, and the driver starts **one process per test**, with
> the test chosen by an environment variable. A process start costs about a millisecond and gives
> each test a clean memory image for free, so Phase D needs no reset rule. What Phase B still
> buys is the **LSP loop**: you edit a mock value in the editor and the program re-runs with no
> `cc`, because the value travels over the wire rather than being compiled in. That loop only
> matters once an LSP exists, so this phase moves after D. If it is built, the run request
> carries the test id, and every per-test value Phase D compiles in arrives over the wire
> instead. Nothing else in D changes.

The reason for all of the above. The binary stops being a program that runs once and becomes a
server for its own body: the shim owns `main`, waits for a request frame, calls the body, reports,
and waits again. Recompiling per test case stops being a thing that happens.

Two new events, harness → program: `run` (execute the body) and `stop` (exit). Mocks travelling
the same way — the harness answering `#mock` per run rather than the value being baked in at
codegen — is the case after this one. Phase C's function mocks and Phase D's saved values are
baked in at codegen. When mocks move onto the wire, both kinds move together.

- [ ] **Rename the wrapper to `suru_run` and move its frames into the shim** *(~1h)* — the C
      `main` is already a wrapper that holds no user code (`run-started`, `call @suru.main`,
      `run-finished`, `ret`). In test mode it is emitted as `void suru_run(void)` with nothing but
      the call in it, and `run-started`/`run-finished` move into the shim's loop below. Production
      builds keep emitting `main` exactly as today.

- [ ] **The shim's `main` becomes a loop** *(~2h)* — `runtime/suru_rt.c` gains a frame *reader*
      and a `main` that connects, then loops: on `run`, emit `run-started`, call `suru_run()`,
      emit `run-finished`; on `stop` or EOF, return. `suru_stop` (D.2, fail-fast) can no longer
      `exit`, because the process outlives the run. The loop `setjmp`s before calling
      `suru_run()`, and `suru_stop` sends `stopped` and `longjmp`s back. That is sound because
      Suru frames own nothing but `alloca`s, so unwinding them needs no cleanup. Should stay
      under ~150 lines of C.

- [ ] **Reset state between runs** *(~1h)* — new. One process running the body twice is not the
      same as two processes. Anything a run leaves behind leaks into the next one. Today that is
      only the shim's own counters and buffer, because constants are inlined and there are no
      globals. Write the rule down anyway, before a constant override becomes a global (function
      mocks never do; see Phase C, and "Mocking a constant" under Later): **per-run state is reset by the
      shim at `run`, and codegen may not emit a mutable global without a reset for it.**

- [ ] **Per-request deadlines in the driver** *(~2h)* — the run deadline moves from "the process"
      to "this request". A request that times out kills the process and fails only the case it was
      running.

- [ ] **A session API** *(~2h)* — `Compiler.Test` gains a form that builds once, opens the
      channel, and runs the body N times, returning a result per run. This is the API an LSP
      calls, and the first place the compiler holds a live child across calls.

- [ ] **A fixture that proves it** *(~1.5h)* — one link, several runs, asserting that `cc` ran
      exactly once and that each run reported independently.

---

## Later: designed, not scheduled

These sit outside the A → C → D → B order. All three are decided and have work items. Fail-fast
can be built as soon as D.2 provides `suru_stop`, and `#view-step-N` and mocking a constant can
be built at any time.

### Fail-fast assertions

Today a failing `#assert` records its failure and the run carries on (the sticky rule, in
[The directives](#the-directives)). In a loop that means a broken assertion is re-tested on every
pass and the run finishes anyway. **Decided:** a failing `#assert` **stops the test**, the way a
failing assertion ends a case in most test frameworks. The first failure is then the only one,
and the annotation, the diagnostic and the summary all describe the same event. Sticky was the
interim because it is the answer fail-fast also gives, so switching changes no program's output.

- **The whole test stops, not just the loop.** Stopping only the loop would invent a notion of
  "the current case" that nothing else in the language has.
- **It reuses D.2's `stopped` event, with the reason `assert-failed`.** The assert's own frame is
  sent first, so its line reads `fail, got 40` as today. Then `suru_stop(line, column, assert-failed)` sends
  `stopped` and exits. Every directive that sent no frame is written `undefined`, and a crash is still the run
  with neither `stopped` nor `run-finished`.
- **An assert on an undefined value stops the test too**, since it is a failure.
- **The exit code is non-zero**, as for any failed assertion. The summary says the test stopped
  at the assert, which keeps it apart from a crash.
- **`#view` never stops**, because it cannot fail.

Work items:

- [ ] **Stop on failure** *(~1.5h)* — in codegen, a failing `#assert` sends its frame and then
      calls `suru_stop` with `assert-failed`. In `TestRun`, a `stopped` frame with that reason
      annotates the rest as `undefined` and reports
      `main.suru(6,1): assert failed: expected 12, got 40; the test stopped here`.
- [ ] **Fixture** *(~1h)* — a loop whose assert fails on its first pass, with a `#view` after the
      loop that is written `undefined`. Run through `GetTestRun` twice.
- [ ] **Docs** *(~0.5h)* — `doc/testing.md`'s loop section and "Not yet supported",
      `doc/test-protocol.md`'s `assert-failed` reason, `CHANGELOG.md`.

### `#view-step-N`

A `#view` in a loop shows the last pass. A value in a loop is one value per pass, and printing
all of them into a line is unreadable once the loop runs more than a few times.
`#view-step-N <expr>:` picks one:

```suru
let total i64: 0
while more {
  total: total + item
  #view-step-1 total: 3
  #view-step-2 total: 7
  #view-step-3 total: undefined      // the line was only reached twice
}
```

**`N` counts hits of the directive itself within one call of its function.** Each directive has
its own counter, and the hit where the counter equals `N` is the one written back. It needs no
notion of "the enclosing loop", so it works the same in a nested loop or in a branch that only
sometimes runs. `#view-step-1 x:` and `#view x:` mean the same thing on a line reached once. A
step that never happens is not an error: it annotates `undefined`, as any unreached directive
does.

Decided:

- **The counter is one `alloca` per directive**, in its function's `entry` block, set to 0 there,
  then incremented and compared on every hit. The frame is sent on the matching hit, under one
  branch, the way `#view` already emits. No value is stashed for later.
- **So the counter belongs to one call.** The frame is dropped when the function returns, and the
  next call, a recursive one included, starts again from 0. A step above 1 can only be reached
  by a line that repeats within one call, which means a line inside a `while`. If several calls
  each reach step `N`, the last call's value is written, the same last-hit rule as `#view`.
- *Proposed:* **a step above 1 outside any `while` in its function is an error**, because it can
  never fire: `'#view-step-2' is not inside a loop, so its line runs once per call`.
- **Reached zero times and reached fewer than `N` times both write `undefined`.** Probably fine.
  Confirm it against a real session before adding a second spelling for "never reached".

Work items:

- [ ] **Parse** *(~1.5h)* — `view-step-3` lexes as `view`, `-`, `step`, `-`, `3`. After a `#`,
      the parser accepts that exact sequence only when it has no spaces in it, into a
      `ViewDirective` with a step. `N` must be a positive integer literal. Whole-dump cases in
      `DirectiveTests`, including `#view - step-3` being rejected.
- [ ] **Analyze** *(~0.5h)* — the step-outside-a-loop error, asserted whole in `SemanticTests`.
- [ ] **Codegen** *(~1.5h)* — the counter `alloca`, the increment, the compare, and the branch
      around the frame. *Done when:* production `--dump-llvm` is byte-identical with and without
      the lines.
- [ ] **Fixture and docs** *(~1.5h)* — a loop with steps 1–3 where step 3 is never reached, a
      function called twice whose loop reaches step 2 both times, and a nested loop.
      `doc/testing.md`, `CHANGELOG.md`.

### Mocking a constant

`#mock` on a constant is rejected like an assignment: `'x' is a constant and cannot be
assigned`. Constants are a program's configuration (`let maxRetries i64: 3`), so they are the
values a test most wants to vary. They cannot simply be assigned by `#mock`, because a mock takes
effect where it is written and a constant has no "where": a `#mock rate: 20` in one function
would change `rate` for every function that runs after it. In a test build that makes the
constant a global whose value depends on call order, and one that outlives the run once a binary
serves many runs (Phase B).

Until it is built, copy the constant into a local (`let r i64: rate`) and mock the local.

**Direction (the user's):** in a test build, **a mocked constant becomes a global variable,
fresh for each test, and `#mock rate: 20` assigns it.** This is feasible, and cheap:

- **Only a constant that some `#mock` names becomes a global.** The analyzer knows that set. Every
  other constant stays an immediate in both builds, and a production build is unchanged to the
  byte, because it never lexes the `#mock`.
- **The global holds the constant's literal as its initializer.** Every use of the constant, in
  live and inert bodies alike, loads it in a test build. The inert body stays production code
  except for that one difference, so D.1's "inert is the production emission" gains the note
  "except that a mocked constant is loaded, not inlined". That is the point: an override must
  reach every function the test runs, not only the live ones.
- **"Per test" comes free from Phase D:** one process per test, so every test starts from the
  initializer. Under Phase B, one process serves many runs, and its reset rule (the shim restores
  every global at `run`) is exactly what this needs. This is the global that rule was written for.
- **The type rule** is the constant's declared type. The value must be a literal wherever a
  `#save` stores it, as for any mock.
- **A spec line** is named by the mock's target (`mock rate: 2`), the same as a variable mock.

**Where a write takes effect (*decided*): anywhere in a live function, from its line, for the
rest of the test.** This is what "mutable by `#mock`" means literally, and it is a deliberate
choice of flexibility over guard rails. Exploring a solution should not need ceremony, and a
constant mocked in a confusing place is the user's call to make. The consequences are known, so
they are documented rather than prevented:

- **Order matters.** `tax` called before the `#mock rate: 20` line sees 12, and called after it
  sees 20, in the same test.
- **A mock in a live callee outlives the call.** It stays in effect after the callee returns,
  into its caller's later lines. This is the one way a `#mock` reaches outside its function, and
  it is the reason constants are the exception to Phase C's lexical rule: a constant has no
  scope to be lexical in.
- **The value is any expression of the declared type**, like a variable mock. Only a function
  with a `#save` needs it to be a literal.
- *Rejected:* a constant mock only at the top of the function under test, applied before its body,
  so that a constant has one value per test. It is safer, but it rules out exploring "what if
  this changes halfway", and it adds a placement rule and a new diagnostic for a case the user
  can avoid simply by putting the mock first.

It needs nothing from Phase D. Today's one process per run already makes the global fresh for
each run, so it can be built at any time.

Work items:

- [ ] **Analyze** *(~1h)* — in test mode, `#mock` on a `ConstantBinding` is allowed and
      type-checked against the constant's declared type. A plain assignment to a constant is still
      `'x' is a constant and cannot be assigned`. The analyzer records the set of mocked
      constants for codegen.
- [ ] **Codegen** *(~2h)* — in test mode, each mocked constant is an internal global initialized
      to its literal. Every use loads it, in live and inert bodies alike, and the `#mock` is a
      `store` at its line. *Done when:* production `--dump-llvm` is byte-identical with and
      without the mock lines, and an unmocked constant is still an immediate in a test build.
- [ ] **Fixture** *(~1h)* — `tests/fixtures/mock-constant/`: a constant mocked midway through
      `main`, with a callee called before and after the mock (`#view` shows 12, then 20), and a
      callee that mocks the constant itself, whose caller sees the new value after it returns.
- [ ] **Docs** *(~1h)* — `doc/testing.md` moves constants out of "Not yet supported" and states
      both consequences above plainly. `doc/bindings.md`'s "no `#mock`" for constants is
      corrected, and `CHANGELOG.md` gets an entry.

---

**Phase A: 19 items, ~27 h** — all done.
**Phase C: 5 items, ~7.5 h** — all done. Lexical, one mock per call. Independent of Phase B, and
it adds no global for Phase B's reset rule to cover. A prerequisite of D.
**Phase D: 25 items, ~54.5 h.** Tests are functions, data lives in a spec, and unmocked
parameters are `undefined`. No question remains open. D.1 (5 items, ~11 h) is done.
**Phase B: 6 items, ~9.5 h.** After D. What is left of its payoff is the LSP's
edit-without-`cc` loop.
**Later:** fail-fast (3 items, ~3 h, after D.2) and `#view-step-N` (4 items, ~5 h, any time) are
decided, and so is mocking a constant (4 items, ~5 h, any time): a global per test, assigned by
`#mock` from its line. No work item waits on a decision. What is still marked open or *Proposed*
(argument matching for function mocks, the `calledFrom` layout, the step-outside-a-loop error)
has a default that can be built as written.



