using Suru.Compiler.Parse.Ast;
using Suru.Lib;

namespace Suru.Compiler.Semantic;

/// <summary>
/// Resolves and checks the program, annotating every expression with its
/// <see cref="SuruType"/> so codegen can emit from the type rather than the
/// shape of the syntax node. Errors are collected, not thrown, so a single run
/// reports every problem in the file.
/// </summary>
public sealed class SemanticAnalyzer
{
    private const string PrintLn = "printLn";

    /// <summary>
    /// What <c>printLn</c>'s mocks are queued under, so the builtin is mocked like any function:
    /// a test must be able to keep a builtin's effect on the world out of a run. Its one parameter
    /// is left untyped, because the builtin takes any printable type and no signature can say so.
    /// </summary>
    private static readonly FunctionBinding PrintLnBinding =
        new(new FunctionSignature(PrintLn, [null], SuruType.Void));

    /// <summary>
    /// The entry point, and nothing else: reserved at every level and never callable, so
    /// <c>main</c> runs exactly once per run.
    /// </summary>
    private const string Main = "main";

    private static readonly SuruType[] PrintableTypes = [SuruType.Bool, SuruType.I64, SuruType.F64];

    private static readonly SuruType[] NumericTypes = [SuruType.I64, SuruType.F64];

    /// <summary>
    /// The types a program can write down, by name. <c>void</c> is not among them: only a return
    /// type may name it.
    /// </summary>
    private static readonly Dictionary<string, SuruType> NamedTypes = new()
    {
        [SuruType.Bool.Name] = SuruType.Bool,
        [SuruType.I64.Name] = SuruType.I64,
        [SuruType.F64.Name] = SuruType.F64,
    };

    private readonly Module _module;
    private readonly List<string> _errors = [];

    /// <summary>
    /// Each scope carries the function mocks written in it that no call has taken yet, so a mock
    /// lives exactly as long as the block it is written in.
    /// </summary>
    private readonly ScopeStack<Binding, PendingMocks> _scopes = new();

    /// <summary>
    /// The function a <c>return</c> is checked against. Saved and restored around each body,
    /// because a function may be declared inside another.
    /// </summary>
    private FunctionDeclaration? _function;

    private SemanticAnalyzer(Module module)
    {
        _module = module;
    }

    public static IReadOnlyList<string> Analyze(Module module)
    {
        var analyzer = new SemanticAnalyzer(module);
        return analyzer._Analyze();
    }

    /// <summary>
    /// A file is declarations, not code: every constant is declared before any body is analyzed,
    /// so a body sees every constant wherever the two are written.
    /// </summary>
    private IReadOnlyList<string> _Analyze()
    {
        // The file's scope is never entered, so nothing else would run the pre-pass for it.
        DeclareSignatures(_module.Statements, isDeclarationContext: true, isFileLevel: true);

        // Anything misplaced is reported once and not analyzed, so a file-level 'while' does not
        // also cascade into its body's errors.
        foreach (var statement in _module.Statements)
        {
            switch (statement)
            {
                case LetStatement let:
                    DeclareConstant(let);
                    break;
                case FunctionDeclaration:
                    break;
                case Directive:
                    Error(statement.Position, "a directive can only appear inside a function");
                    break;
                default:
                    Error(statement.Position, "only 'let' and 'fn' may appear outside a function");
                    break;
            }
        }

        foreach (var declaration in _module.Statements.OfType<FunctionDeclaration>())
            AnalyzeFunction(declaration);

        AnalyzeTestRefRoots();

        return _errors;
    }

    /// <summary>
    /// A <c>#save</c>, <c>#load</c> or <c>#spec</c> names the test the whole function's directives
    /// belong to. Anywhere but the first line it would read as conditional, or as a second test.
    /// </summary>
    private void AnalyzeTestRefPlacement(TestRefDirective testRef)
    {
        var first = _function!.Body.Statements[0];
        if (ReferenceEquals(first, testRef))
            return;

        Error(testRef.Position, first is TestRefDirective
            ? "a function holds at most one '#save', '#load' or '#spec'"
            : $"'#{testRef.Keyword}' must be the first line of the function's body");
    }

    /// <summary>
    /// A callee's <c>#save price::bulk</c> writes its block of <c>price</c>'s test, which only means
    /// something if the callee runs live in that test. Runs after every body, since whether it does
    /// is decided by the <c>pass</c> mocks of other functions.
    /// </summary>
    private void AnalyzeTestRefRoots()
    {
        // The live set follows each call's Target and Mock, which are whole only in a clean file;
        // a broken call would otherwise surface again as a callee that is not passed through.
        var clean = _errors.Count == 0;
        var functions = FunctionBody.Functions(_module).ToList();

        foreach (var (name, holder) in functions)
        {
            if (holder.Body.Statements.FirstOrDefault() is not TestRefDirective { Root: { } root } testRef)
                continue;

            var quoted = $"'#{testRef.Keyword} {testRef.Ref}'";
            var roots = functions.Where(candidate => candidate.Name == root).ToList();
            if (roots.Count == 0)
                Error(testRef.RootPosition!.Value, $"{quoted}: no function '{root}' in {_module.SourcePath}");
            else if (roots.Count > 1)
                Error(testRef.RootPosition!.Value, $"{quoted}: '{root}' names more than one function");
            else if (ReferenceEquals(roots[0].Declaration, holder))
                Error(testRef.RootPosition!.Value, $"{quoted} is in '{root}' itself; write '#{testRef.Keyword} {testRef.Test}'");
            else if (clean && !TestEntry.LiveSet(roots[0].Declaration).Contains(holder))
                Error(testRef.Position,
                    $"{quoted}: '{name}' is not passed through from '{root}', so its directives never run in {root}'s tests");
        }
    }

    /// <summary>
    /// A file-level <c>let</c>. Its value must be a literal because nothing evaluates at compile
    /// time; widening that is where constant expressions would start.
    /// <para>
    /// A rejected value is not analyzed, so <c>x + 1</c> does not also report <c>x</c>, but the
    /// name is still declared, so its uses do not report <c>unknown variable</c>.
    /// </para>
    /// </summary>
    private void DeclareConstant(LetStatement let)
    {
        SuruType? valueType = null;
        if (let.Value.IsLiteral)
            valueType = AnalyzeExpression(let.Value);
        else
            Error(let.Value.Position, "a constant's value must be a literal");

        DeclareBinding(let, valueType, type => new ConstantBinding(type));
    }

    private void AnalyzeStatement(Statement statement)
    {
        switch (statement)
        {
            // TODO(discard): a call whose result is not 'void' is discarded here. Once the
            // language has a '_' binding, require one rather than letting a value vanish.
            case ExpressionStatement { Expression: CallExpression call }:
                AnalyzeExpression(call);
                break;
            case ExpressionStatement exprStmt:
                AnalyzeExpression(exprStmt.Expression);
                Error(exprStmt.Position, "only call expressions are allowed as statements");
                break;
            case LetStatement let:
                AnalyzeLet(let);
                break;
            case AssignmentStatement assignment:
                AnalyzeAssignment(assignment);
                break;
            case BlockStatement block:
                AnalyzeScope(block);
                break;
            case FunctionDeclaration declaration:
                AnalyzeFunction(declaration);
                break;
            case ReturnStatement returned:
                AnalyzeReturn(returned);
                break;
            case IfStatement branch:
                AnalyzeIf(branch);
                break;
            case WhileStatement loop:
                AnalyzeWhile(loop);
                break;
            case BreakStatement:
                RequireInLoop(statement.Position, "break");
                break;
            case ContinueStatement:
                RequireInLoop(statement.Position, "continue");
                break;
            case MockDirective mock:
                // A mock is an assignment, down to the diagnostics it produces.
                AnalyzeStore(mock.NamePosition, mock.Name, mock.Value);
                break;
            case MockCallDirective mock:
                AnalyzeMockCall(mock);
                break;
            case ViewDirective view:
                AnalyzeView(view);
                break;
            case AssertDirective assert:
                AnalyzeAssert(assert);
                break;
            case TestRefDirective testRef:
                AnalyzeTestRefPlacement(testRef);
                break;
            default:
                Error(statement.Position, $"unsupported statement '{statement.GetType().Name}'");
                break;
        }
    }

    /// <summary>
    /// The one place semantics enters a scope; the kind rides in on the node. Errors are collected
    /// rather than thrown, so the exit needs no <c>finally</c>.
    /// <para>
    /// A function body comes through here too, its parameters declared in the scope the body
    /// opens — so a <c>let</c> naming one is a redeclaration, not a shadow — and before the
    /// pre-pass, so a nested <c>fn</c> sharing a parameter's name is a redeclaration as well.
    /// </para>
    /// </summary>
    private void AnalyzeScope(BlockStatement block, FunctionDeclaration? declaration = null)
    {
        _scopes.EnterNew(block.Kind, new PendingMocks());

        if (declaration is not null)
            foreach (var parameter in declaration.Parameters)
                if (parameter.Type is { } parameterType)
                    _scopes.Declare(parameter.Name, new VariableBinding(parameterType));

        DeclareSignatures(block.Statements, IsDeclarationContext(block.Kind), isFileLevel: false);

        foreach (var statement in block.Statements)
            AnalyzeStatement(statement);

        // A mock left over could only have been meant for a call it cannot reach.
        foreach (var mock in _scopes.Current.Remaining)
            Error(mock.Position,
                $"'#mock {mock.Name}()' covers no call; nothing below it in this block calls '{mock.Name}'");

        _scopes.Exit();
    }

    /// <summary>
    /// Whether a <c>fn</c> may be written here. A file, a function body and a bare block run once
    /// when reached, so a declaration in one is a fact; whether one in an <c>if</c> arm or a
    /// <c>while</c> body happens at all is not something the compiler can know.
    /// </summary>
    private static bool IsDeclarationContext(ScopeKind kind) =>
        kind is ScopeKind.Function or ScopeKind.Plain;

    /// <summary>
    /// A pass over a statement list before any of it is analyzed, so recursion, mutual recursion
    /// and a call to a function declared further down all resolve.
    /// <para>
    /// A signature is registered even when a type name failed or the declaration is in a place it
    /// may not be, so a call reports its own problems instead of cascading into
    /// <c>unknown function</c> — the same reasoning <see cref="AnalyzeLet"/> gives for declaring
    /// a binding whose initialiser failed.
    /// </para>
    /// <para>
    /// A misplaced <c>main</c> is the exception: it is reported in place of every other placement
    /// error and not registered, since there is no function it could be.
    /// </para>
    /// </summary>
    private void DeclareSignatures(
        IReadOnlyList<Statement> statements, bool isDeclarationContext, bool isFileLevel)
    {
        foreach (var statement in statements)
        {
            if (statement is not FunctionDeclaration declaration)
                continue;

            declaration.ReturnType =
                ResolveReturnType(declaration.ReturnTypeName, declaration.ReturnTypePosition);

            var parameters = new List<SuruType?>(declaration.Parameters.Count);
            var names = new HashSet<string>();
            foreach (var parameter in declaration.Parameters)
            {
                parameter.Type = ResolveBindingType(parameter.TypeName, parameter.TypePosition);

                // An entry per declared parameter either way, so arity is reported from what was
                // written rather than from what resolved.
                parameters.Add(parameter.Type);

                if (parameter.Name == Main)
                    Error(parameter.Position, $"'{Main}' is reserved");
                else if (!names.Add(parameter.Name))
                    Error(parameter.Position, $"'{parameter.Name}' is already declared");
            }

            if (declaration.Name == Main)
            {
                if (!isFileLevel)
                {
                    Error(declaration.Position, $"'{Main}' can only be declared at file level");
                    continue;
                }

                // An error rather than an ordinary function: a near-miss on the entry point
                // would otherwise build a program that silently does nothing.
                if (declaration.Parameters.Count != 0 || declaration.ReturnType != SuruType.Void)
                    Error(declaration.Position, $"'{Main}' must be declared as 'fn {Main}() void'");
            }

            // TODO: since declarations are scoped we could consider shadowing
            if (declaration.Name == PrintLn)
                Error(declaration.Position,
                    $"'{PrintLn}' is a builtin and cannot be redeclared");

            if (!isDeclarationContext)
                Error(declaration.Position,
                    "a function cannot be declared inside an 'if' or a 'while'");

            // One namespace: this is the collision with a 'let' of the same name, for free.
            if (_scopes.DeclaredHere(declaration.Name))
            {
                Error(declaration.Position, $"'{declaration.Name}' is already declared");
                continue;
            }

            _scopes.Declare(declaration.Name, new FunctionBinding(
                new FunctionSignature(declaration.Name, parameters, declaration.ReturnType),
                declaration));
        }
    }

    private void AnalyzeFunction(FunctionDeclaration declaration)
    {
        var enclosing = _function;
        _function = declaration;
        AnalyzeScope(declaration.Body, declaration);
        _function = enclosing;

        // A '#save' that is not the first line has already reported itself, and saves nothing.
        if (declaration.Body.Statements.FirstOrDefault() is TestRefDirective { Kind: TestRefKind.Save })
            RequireSavedLiterals(declaration);

        if (declaration.ReturnType is { } returnType
            && returnType != SuruType.Void
            && !AlwaysReturns(declaration.Body))
            Error(declaration.Position,
                $"'{declaration.Name}' must return a value of type '{returnType}' on every path");
    }

    /// <summary>
    /// A save writes each value as constant data, which is what lets one binary hold every test of
    /// a file and a saved value outlive the names around it. Refused here, at the build, rather
    /// than by a run that has already succeeded. A nested <c>fn</c> is a function of its own, and
    /// saves only under its own <c>#save</c>.
    /// </summary>
    private void RequireSavedLiterals(FunctionDeclaration declaration)
    {
        foreach (var statement in FunctionBody.Statements(declaration))
        {
            var (value, written) = statement switch
            {
                MockDirective mock => (mock.Value, $"#mock {mock.Name}: {mock.ValueText}"),
                MockCallDirective { Value: { } mocked } mock => (mocked, $"#mock {mock.Name}(): {mock.ValueText}"),
                AssertDirective assert => (assert.Expected, $"#assert({assert.ActualText}, {assert.ExpectedText})"),
                _ => default((Expression?, string)),
            };

            if (value is { IsLiteral: false })
                Error(value.Position, $"'#save' stores literals; '{written}' is an expression");
        }
    }

    private void AnalyzeReturn(ReturnStatement returned)
    {
        var valueType = returned.Value is null ? null : AnalyzeExpression(returned.Value);

        // The file pass rejects a file-level 'return' before any body is analyzed, so a 'return'
        // reached here is always inside one.
        var function = _function
            ?? throw new InvalidOperationException(
                $"'return' at {returned.Position} was analyzed outside a function");

        // A return type that did not resolve already reported itself, and leaves nothing to
        // compare the value against.
        if (function.ReturnType is not { } returnType)
            return;

        if (returnType == SuruType.Void)
        {
            if (returned.Value is not null)
                Error(returned.Position,
                    $"'{function.Name}' returns '{SuruType.Void}'; 'return' cannot carry a value");
            return;
        }

        if (returned.Value is null)
        {
            Error(returned.Position,
                $"'{function.Name}' must return a value of type '{returnType}'");
            return;
        }

        // A null type means the value already reported its own error.
        if (valueType is not null && valueType != returnType)
            Error(returned.Value.Position,
                $"cannot return a value of type '{valueType}' from '{function.Name}' "
                + $"of type '{returnType}'");
    }

    /// <summary>
    /// Whether every path out of a statement returns, judged by shape alone, since nothing folds
    /// a constant condition.
    /// <para>
    /// A contract with codegen, which emits <c>unreachable</c> at the end of a body this says
    /// always returns, so a wrong answer here is a miscompile. <b>Any</b> statement in a block
    /// counts, not just the last, because codegen also stops emitting at a <c>return</c>; an
    /// <c>if</c> counts only with both arms, since a missing arm falls through. A <c>while</c>
    /// body may never run, so no loop counts — rejecting <c>while true { return 1 }</c> as a
    /// whole body, an accepted cost while there is no constant folding.
    /// </para>
    /// </summary>
    private static bool AlwaysReturns(Statement statement) => statement switch
    {
        ReturnStatement => true,
        BlockStatement block => block.Statements.Any(AlwaysReturns),
        // 'else if' arrives as a nested IfStatement and needs no case of its own.
        IfStatement branch => branch.Else is not null
            && AlwaysReturns(branch.Then)
            && AlwaysReturns(branch.Else),
        WhileStatement => false,
        _ => false,
    };

    /// <summary>
    /// An arm is an ordinary statement, so its scope and <c>else if</c> both come for free.
    /// </summary>
    private void AnalyzeIf(IfStatement branch)
    {
        RequireBoolCondition("if", "branch on", branch.Condition);

        AnalyzeStatement(branch.Then);
        if (branch.Else is not null)
            AnalyzeStatement(branch.Else);
    }

    /// <summary>
    /// A loop adds nothing to check but its condition: the body block's
    /// <see cref="ScopeKind.Loop"/> kind is what gives a <c>break</c> or <c>continue</c>
    /// somewhere to go.
    /// </summary>
    private void AnalyzeWhile(WhileStatement loop)
    {
        RequireBoolCondition("while", "loop on", loop.Condition);
        AnalyzeStatement(loop.Body);
    }

    /// <summary>
    /// A condition must already be a <c>bool</c>: nothing converts implicitly, so a number is not
    /// a truth value. Shared by <c>if</c> and <c>while</c> so they cannot drift on what they
    /// accept; only <paramref name="verb"/> differs, because "branch on" is wrong for a loop.
    /// </summary>
    private void RequireBoolCondition(string keyword, string verb, Expression condition)
    {
        var type = AnalyzeExpression(condition);

        // A null type means the condition already reported its own error.
        if (type is not null && type != SuruType.Bool)
            Error(condition.Position,
                $"'{keyword}' cannot {verb} a value of type '{type}'; expected '{SuruType.Bool}'");
    }

    /// <summary>
    /// <c>break</c> and <c>continue</c> pick their loop by nesting, so being inside one at all is
    /// the whole of what there is to check.
    /// </summary>
    private void RequireInLoop(SourcePosition position, string keyword)
    {
        if (!_scopes.TryFindEnclosing(ScopeKind.Loop, out _))
            Error(position, $"'{keyword}' can only appear inside a loop");
    }

    /// <summary>
    /// A type name in a position that binds a value: a <c>let</c> or a parameter. <c>void</c> is
    /// rejected here and nowhere else, which leaves it writable as a return type. The error is
    /// not <c>unknown type 'void'</c>: the type is known, and what is wrong is binding to it.
    /// </summary>
    private SuruType? ResolveBindingType(string name, SourcePosition position)
    {
        if (name == SuruType.Void.Name)
        {
            Error(position, $"nothing can be bound to '{SuruType.Void}'");
            return null;
        }

        if (NamedTypes.TryGetValue(name, out var type))
            return type;

        Error(position, $"unknown type '{name}'");
        return null;
    }

    /// <summary>
    /// A function's written return type — <see cref="ResolveBindingType"/> plus <c>void</c>. The
    /// only caller is signature collection, so no binding position can reach the extra name.
    /// </summary>
    private SuruType? ResolveReturnType(string name, SourcePosition position) =>
        name == SuruType.Void.Name ? SuruType.Void : ResolveBindingType(name, position);

    private void AnalyzeLet(LetStatement let) =>
        DeclareBinding(let, AnalyzeExpression(let.Value), type => new VariableBinding(type));

    /// <summary>
    /// Shared by a variable and a constant, so the two cannot drift on what they say about a
    /// name or a type. A null <paramref name="valueType"/> means the value already reported.
    /// </summary>
    private void DeclareBinding(LetStatement let, SuruType? valueType, Func<SuruType, Binding> bind)
    {
        var declared = ResolveBindingType(let.TypeName, let.TypePosition);

        // Only the innermost scope: a name may shadow an outer binding, but not one of its own.
        // A reserved name is reported instead, so it never also reads as a redeclaration.
        if (let.Name == Main)
            Error(let.NamePosition, $"'{Main}' is reserved");
        else if (_scopes.DeclaredHere(let.Name))
        {
            Error(let.Position, $"'{let.Name}' is already declared");
            return;
        }

        if (declared is not null && valueType is not null && valueType != declared)
            Error(let.Value.Position,
                $"cannot bind a value of type '{valueType}' to '{let.Name}' of type '{declared}'");

        // Registered even when the initialiser or the type name failed, so later uses
        // of the name report their own problems instead of 'unknown variable'.
        if (declared is not null && !_scopes.DeclaredHere(let.Name))
            _scopes.Declare(let.Name, bind(declared));
    }

    private void AnalyzeAssignment(AssignmentStatement assignment) =>
        AnalyzeStore(assignment.Position, assignment.Name, assignment.Value);

    /// <summary>
    /// A store into an existing binding. Shared by <c>&lt;name&gt;: &lt;value&gt;</c> and by
    /// <c>#mock</c>, which is that statement restricted to test builds, so the two cannot drift
    /// on what they accept or what they say when they refuse. That includes refusing a
    /// constant, which is why mocking one is an error rather than a feature.
    /// </summary>
    private void AnalyzeStore(SourcePosition position, string name, Expression value)
    {
        var valueType = AnalyzeExpression(value);

        if (_scopes.LookupVariable(name) is Ok<Binding, Unbound>(ConstantBinding))
        {
            Error(position, $"'{name}' is a constant and cannot be assigned");
            return;
        }

        if (VariableType(position, name) is not { } declared)
            return;

        if (valueType is not null && valueType != declared)
            Error(value.Position,
                $"cannot assign a value of type '{valueType}' to '{name}' of type '{declared}'");
    }

    /// <summary>
    /// <c>#mock f()</c>: checked here and left pending in its scope for the next call to
    /// <c>f</c> to take (see <see cref="TakeMock"/>).
    /// <para>
    /// The value is analyzed first, before the mock is pending, so a call to <c>f</c> inside its
    /// own mock's value is not covered by it. A mock whose name is not a mockable function is not
    /// left pending: there is no call it could cover. One whose kind or value is wrong still is,
    /// so the call it was meant for does not also report it as covering nothing.
    /// </para>
    /// </summary>
    private void AnalyzeMockCall(MockCallDirective mock)
    {
        var valueType = mock.Value is null ? null : AnalyzeExpression(mock.Value);

        if (mock.Name == PrintLn)
        {
            CheckMockAgainst(PrintLnBinding.Signature, mock, valueType);
            _scopes.Current.Add(PrintLnBinding, mock);
            return;
        }

        if (mock.Name == Main)
        {
            Error(mock.NamePosition, $"'{Main}' cannot be mocked");
            return;
        }

        switch (_scopes.LookupFunction(mock.Name))
        {
            case Ok<Binding, Unbound>(FunctionBinding function):
                CheckMockAgainst(function.Signature, mock, valueType);
                _scopes.Current.Add(function, mock);
                return;

            case Ok<Binding, Unbound>(VariableBinding):
                Error(mock.NamePosition,
                    $"'{mock.Name}' is a variable; '#mock {mock.Name}' without '()' mocks it");
                return;

            case Ok<Binding, Unbound>:
                Error(mock.NamePosition, $"'{mock.Name}' is not a function");
                return;

            default:
                Error(mock.NamePosition, $"unknown function '{mock.Name}'");
                return;
        }
    }

    /// <summary>
    /// A mock stands in for a call, so what it yields must be what the call would: a value of the
    /// return type, or nothing at all for a <c>void</c> function, which is what <c>skip</c> is
    /// for. <c>pass</c> runs the function itself and fits any of them.
    /// </summary>
    private void CheckMockAgainst(FunctionSignature signature, MockCallDirective mock, SuruType? valueType)
    {
        // A return type that did not resolve already reported itself.
        if (signature.ReturnType is not { } returnType)
            return;

        switch (mock.Kind)
        {
            case MockKind.Value when returnType == SuruType.Void:
                Error(mock.Position,
                    $"'{mock.Name}' returns nothing; '#mock {mock.Name}() skip' mocks a void function");
                break;

            // A null type means the value already reported its own error.
            case MockKind.Value when valueType is not null && valueType != returnType:
                Error(mock.Value!.Position,
                    $"cannot mock '{mock.Name}' of return type '{returnType}' "
                    + $"with a value of type '{valueType}'");
                break;

            case MockKind.Skip when returnType != SuruType.Void:
                Error(mock.Position,
                    $"'#mock {mock.Name}() skip' is for a void function; "
                    + $"'{mock.Name}' returns '{returnType}', so give it a value");
                break;
        }
    }

    /// <summary>
    /// The mock covering a call to <paramref name="function"/>, if one is pending: the oldest from
    /// the innermost scope that holds one. The walk stops at the function's own scope, so a mock
    /// never covers a call written in a nested <c>fn</c> body.
    /// </summary>
    private MockCallDirective? TakeMock(FunctionBinding function)
    {
        foreach (var pending in _scopes.WithinFunction())
            if (pending.TryTake(function, out var mock))
                return mock;

        return null;
    }

    /// <summary>A view prints its subject, so it accepts exactly what <c>printLn</c> does.</summary>
    private void AnalyzeView(ViewDirective view)
    {
        var type = AnalyzeExpression(view.Subject);
        if (type is not null && !PrintableTypes.Contains(type))
            Error(view.Subject.Position,
                $"'#view' cannot show a value of type '{type}'; expected {Printable()}");
    }

    /// <summary>
    /// An assertion compares, then prints both sides, so its operands must satisfy the rule
    /// <c>=</c> already applies and be printable — which for the types that exist today is
    /// the same set twice over.
    /// </summary>
    private void AnalyzeAssert(AssertDirective assert)
    {
        var actual = AnalyzeExpression(assert.Actual);
        var expected = AnalyzeExpression(assert.Expected);

        // A null type means that operand already reported its own error.
        if (actual is null || expected is null)
            return;

        if (actual != expected)
        {
            Error(assert.Position,
                $"'#assert' cannot compare '{actual}' with '{expected}'");
            return;
        }

        if (!PrintableTypes.Contains(actual))
            Error(assert.Position,
                $"'#assert' cannot compare values of type '{actual}'; expected {Printable()}");
    }

    private SuruType? AnalyzeExpression(Expression expression)
    {
        var type = Resolve(expression);
        expression.Type = type;
        return type;
    }

    private SuruType? Resolve(Expression expression)
    {
        switch (expression)
        {
            case BoolLiteral:
                return SuruType.Bool;
            case IntLiteral:
                return SuruType.I64;
            case FloatLiteral:
                return SuruType.F64;
            case CallExpression call:
                return ResolveCall(call);
            case IdentifierExpression identifier:
                return ResolveIdentifier(identifier);
            case BinaryExpression binary:
                return ResolveBinary(binary);
            case UnaryExpression unary:
                return ResolveUnary(unary);
            default:
                Error(expression.Position, $"unsupported expression '{expression.GetType().Name}'");
                return null;
        }
    }

    private SuruType? ResolveIdentifier(IdentifierExpression identifier) =>
        VariableType(identifier.Position, identifier.Name);

    /// <summary>
    /// The type a name reads as, or null with the reason reported. Shared by an identifier, an
    /// assignment and a <c>#mock</c> so the three cannot drift on what they say.
    /// <para>
    /// A variable of an enclosing function is hidden by the barrier and so reads as unknown; a
    /// constant is not, and reads like a variable from anywhere. A function name gets its own error: the name <i>is</i> declared, but there are no function
    /// values to read it as.
    /// </para>
    /// </summary>
    private SuruType? VariableType(SourcePosition position, string name)
    {
        switch (_scopes.LookupVariable(name))
        {
            case Ok<Binding, Unbound>(VariableBinding variable):
                return variable.Type;

            case Ok<Binding, Unbound>(ConstantBinding constant):
                return constant.Type;

            case Ok<Binding, Unbound>(FunctionBinding):
                Error(position, $"'{name}' is a function and cannot be used as a value");
                return null;

            default:
                Error(position, $"unknown variable '{name}'");
                return null;
        }
    }

    /// <summary>
    /// Both operands must already have the same type — Suru converts nothing
    /// implicitly, so an operator either accepts that type or it does not.
    /// </summary>
    private SuruType? ResolveBinary(BinaryExpression binary)
    {
        var left = AnalyzeExpression(binary.Left);
        var right = AnalyzeExpression(binary.Right);

        // A null operand type means that operand already reported its own error.
        if (left is null || right is null)
            return null;

        var op = binary.Operator;
        var accepted = op switch
        {
            BinaryOperator.And or BinaryOperator.Or => (SuruType[])[SuruType.Bool],
            BinaryOperator.Equal or BinaryOperator.NotEqual => [SuruType.Bool, SuruType.I64, SuruType.F64],
            _ => NumericTypes,
        };

        if (left != right || !accepted.Contains(left))
        {
            Error(binary.Position,
                $"operator '{Operators.Text(op)}' cannot be applied to '{left}' and '{right}'");
            return null;
        }

        return op switch
        {
            BinaryOperator.Equal or BinaryOperator.NotEqual or BinaryOperator.Less
                or BinaryOperator.LessOrEqual or BinaryOperator.Greater
                or BinaryOperator.GreaterOrEqual => SuruType.Bool,
            _ => left,
        };
    }

    private SuruType? ResolveUnary(UnaryExpression unary)
    {
        var operand = AnalyzeExpression(unary.Operand);
        if (operand is null)
            return null;

        SuruType[] accepted = unary.Operator == UnaryOperator.Not ? [SuruType.Bool] : NumericTypes;
        if (!accepted.Contains(operand))
        {
            Error(unary.Position,
                $"operator '{Operators.Text(unary.Operator)}' cannot be applied to '{operand}'");
            return null;
        }

        return operand;
    }

    private SuruType? ResolveCall(CallExpression call)
    {
        foreach (var arg in call.Args)
            AnalyzeExpression(arg);

        // Matched before the scope is consulted, so no declaration can take the builtin's name.
        if (call.Name == PrintLn)
        {
            call.Mock = TakeMock(PrintLnBinding);
            return ResolvePrintLn(call);
        }

        // Whether or not the file declares one, so the rule does not depend on the rest of it.
        // Void is the only type 'main' may have, so the call's context does not cascade.
        if (call.Name == Main)
        {
            Error(call.Position, $"'{Main}' cannot be called");
            return SuruType.Void;
        }

        var lookup = _scopes.LookupFunction(call.Name);
        if (lookup.IsError)
        {
            Error(call.Position, $"unknown function '{call.Name}'");
            return null;
        }

        if (lookup is not Ok<Binding, Unbound>(FunctionBinding function))
        {
            Error(call.Position, $"'{call.Name}' is not a function");
            return null;
        }

        // After the arguments, so in 'f(f())' the inner call takes the first mock, and before the
        // arity check, so a call with the wrong arguments does not also leave its mock uncovered.
        call.Mock = TakeMock(function);
        call.Target = function.Declaration;

        var signature = function.Signature;
        if (call.Args.Count != signature.Parameters.Count)
        {
            Error(call.Position, Arity(call.Name, signature.Parameters.Count, call.Args.Count));

            // Still the declared return type, so the arity error does not cascade into the
            // expression around the call.
            return signature.ReturnType;
        }

        for (int i = 0; i < call.Args.Count; i++)
        {
            // A null on either side already reported its own error.
            var argument = call.Args[i];
            if (argument.Type is { } argumentType
                && signature.Parameters[i] is { } parameterType
                && argumentType != parameterType)
                Error(argument.Position,
                    $"argument {i + 1} of '{call.Name}' is of type '{argumentType}'; "
                    + $"expected '{parameterType}'");
        }

        return signature.ReturnType;
    }

    private SuruType ResolvePrintLn(CallExpression call)
    {
        if (call.Args.Count != 1)
        {
            Error(call.Position, Arity(PrintLn, 1, call.Args.Count));
            return SuruType.Void;
        }

        // A null type means the argument already reported its own error.
        var argument = call.Args[0];
        if (argument.Type is { } argumentType && !PrintableTypes.Contains(argumentType))
            Error(argument.Position,
                $"'{PrintLn}' cannot print a value of type '{argumentType}'; expected {Printable()}");

        return SuruType.Void;
    }

    /// <summary>
    /// Shared so the builtin and a declared function cannot drift on how they count. The plural
    /// follows the number expected, the word it qualifies.
    /// </summary>
    private static string Arity(string name, int expected, int got) =>
        $"'{name}' expects {expected} argument{(expected == 1 ? "" : "s")}, got {got}";

    private static string Printable() =>
        string.Join(", ", PrintableTypes.Select(type => $"'{type}'"));

    private void Error(SourcePosition position, string message) =>
        _errors.Add($"{_module.SourcePath}({position.Line},{position.Column}): {message}");
}
