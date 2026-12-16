# Suru Lang Documentation

Suru is a minimalist, library-driven, data oriented, general-purpose language with static
typing and no garbage collection.

**This documents the language as the bootstrap compiler implements it today, and nothing
more.** That language is very small: a program binds values to names, computes with
operators, branches, loops, declares and calls functions, and prints. There are no
strings yet. Every page here describes something you can compile and run right now; a
feature gets a page when it lands, not when it is designed.

## Your first program

```suru
fn main() void {
  let width i64: 3
  let height i64: 4
  printLn(width * height)
}
```

Save it as `hello.suru` and build it:

```bash
suru build hello.suru
```

(There is a second command, `suru test`, which builds with the `#` test directives live and
runs the result — see [Testing](testing.md).)

The compiler writes an object file and a native executable into a `build/` directory next
to the source:

```
hello.suru
build/
  hello.o
  hello
```

Run it:

```bash
./build/hello
```

```
12
```

There is no runtime and no interpreter — `build/hello` is an ordinary native executable.

A program starts at `main`. Most examples on the other pages leave the
`fn main() void { … }` around them unwritten: they are the body of a function, and you run one
by putting it in `main`. An example that declares a function or a constant, or that shows an
error, is a whole file. See [Reading the examples](program-structure.md#reading-the-examples).

## Language reference

| Page | Covers |
| --- | --- |
| [Program structure](program-structure.md) | What a program is: `main`, what a file may hold, statements, whitespace, the absence of a terminator |
| [Literals and types](literals-and-types.md) | `bool`, `i64`, `f64`, and how literals are written |
| [Expressions](expressions.md) | Operators, the absence of precedence, and how types combine |
| [Bindings](bindings.md) | `let`, assignment, scope, and file-level constants |
| [Blocks](blocks.md) | `{}`, block scope and shadowing |
| [Control flow](control-flow.md) | `if`, `else`, `else if`, `while`, `break`, `continue`, and what a condition may be |
| [Functions](functions.md) | `fn`, `return`, calls, recursion, and what a body can see |
| [Printing](printing.md) | `printLn`, the only builtin function |
| [Testing](testing.md) | `#mock`, `#view`, `#assert` and `suru test` |

## Elsewhere in this repository

- [README.md](../README.md) — building the compiler itself, and the stage dumps used to
  debug it
- [CHANGELOG.md](../CHANGELOG.md) — what has landed, in order
- [CLAUDE.md](../CLAUDE.md) — the compiler's architecture, for contributors
- [Architecture](architecture.md) — the same architecture as plain-text diagrams: the
  pipeline, a feature × stage matrix, scopes, basic blocks and the test run
- [Test protocol](test-protocol.md) — the wire a test build reports its directives on. Not a
  language page: nothing in it is written in a `.suru` file
- [Spec file](spec-file.md) — `price.spec`, where saved tests are kept. Designed, not built yet
