using LLVMSharp.Interop;
using Suru.Compiler.Parse.Ast;
using Suru.Compiler.Testing;

namespace Suru.Compiler.Codegen;

public sealed partial class CodeGenerator
{
    /// <summary>
    /// Emits the code of one LLVM function. It owns only what is per-function; everything
    /// per-module stays on the <see cref="CodeGenerator"/>.
    /// <para>
    /// Exists so each function has its own alloca builder, fixed in its own <c>entry</c>.
    /// One builder moved between functions would have to come back to exactly the right spot,
    /// and any slot built while it was away would land silently in the wrong frame.
    /// </para>
    /// <para>
    /// The scope stack is deliberately <i>not</i> per-emitter: the <see cref="ScopeKind.Function"/>
    /// barrier already hides an enclosing function's variables, so a nested body can share it.
    /// </para>
    /// <para>
    /// Nested so it can use the generator's private state without that state being widened, and
    /// disposable so a <see cref="CodegenException"/> does not leak the builders.
    /// </para>
    /// </summary>
    private sealed class FunctionEmitter : IDisposable
    {
        private readonly CodeGenerator _generator;

        private readonly LLVMBuilderRef _builder;

        /// <summary>
        /// Builds every stack slot, so a slot belongs to the frame however deeply branched the
        /// statement that declares it is.
        /// </summary>
        private readonly LLVMBuilderRef _allocas;

        private readonly LLVMValueRef _function;
        private readonly LLVMBasicBlockRef _body;

        /// <summary>
        /// Whether this body's directives run. An inert body is exactly the production emission,
        /// directives skipped and every call a production call, which is what a function runs in
        /// a test when nothing made it live.
        /// </summary>
        private readonly bool _live;

        /// <summary>
        /// The slot each <c>#mock f(): &lt;value&gt;</c> stored its value into, for the call it
        /// covers to load. Per emitter because a mock only ever covers a call in its own function,
        /// and keyed by the directive rather than declared in the scope stack, where it would
        /// collide with <c>f</c> itself.
        /// </summary>
        private readonly Dictionary<MockCallDirective, LLVMValueRef> _mockSlots =
            new(ReferenceEqualityComparer.Instance);

        /// <summary>
        /// A value as an expression yields it. In a live body <see cref="Defined"/> is the
        /// <c>i1</c> that says whether the value is known (D.2's <c>undefined</c>); in an inert
        /// body it is a null handle, because production code has no such bit and none may be
        /// emitted for it. A <c>void</c> expression is <c>default</c>.
        /// </summary>
        private readonly record struct Emitted(LLVMValueRef Raw, LLVMValueRef Defined = default);

        public FunctionEmitter(CodeGenerator generator, LLVMValueRef function, bool live)
        {
            _generator = generator;
            _function = function;
            _live = live;

            var context = generator._llvmModule.Context;
            _builder = LLVMBuilderRef.Create(context);
            _allocas = LLVMBuilderRef.Create(context);

            // 'entry' holds nothing but allocas and 'body' holds the code, so no branch emitted
            // later can terminate the block the allocas still go into.
            var entry = function.AppendBasicBlock("entry");
            _body = function.AppendBasicBlock("body");

            _allocas.PositionAtEnd(entry);
            _builder.PositionAtEnd(_body);
        }

        /// <summary>
        /// Closes <c>entry</c>. Must come last: a slot built afterwards would sit behind the
        /// terminator.
        /// </summary>
        public void Finish() => _allocas.BuildBr(_body);

        public void Dispose()
        {
            _allocas.Dispose();
            _builder.Dispose();
        }

        public void Return(LLVMValueRef value) => _builder.BuildRet(value);

        /// <summary>
        /// A call whose result is dropped, for the wrapper. Left unnamed, so it is valid for a
        /// <c>void</c> function as for any other.
        /// </summary>
        public void Call(LLVMValueRef function, LLVMTypeRef type, LLVMValueRef[] arguments) =>
            _builder.BuildCall2(type, function, arguments, "");

        /// <summary>
        /// A <c>fn</c>'s body, parameters included.
        /// <para>
        /// A parameter is bound to a stack slot rather than to the incoming value, so it can be
        /// read, assigned and <c>#mock</c>ed exactly like a <c>let</c>. The slot is named
        /// <c>a.addr</c> so it reads apart from the incoming <c>%a</c> in the IR.
        /// </para>
        /// <para>
        /// Parameters are bound before the body's functions because that is the analyzer's order,
        /// and the two stages must agree on what each name in the body means.
        /// </para>
        /// </summary>
        public void EmitBody(FunctionDeclaration declaration)
        {
            _generator._scopes.EnterNew(declaration.Body.Kind);

            for (var i = 0; i < declaration.Parameters.Count; i++)
            {
                var parameter = declaration.Parameters[i];
                // A live body's parameter arrives tagged, which is already its slot's type.
                var type = SlotType(parameter.Type
                    ?? throw new CodegenException($"parameter '{parameter.Name}' at {parameter.Position} was never typed"));

                var slot = _allocas.BuildAlloca(type, parameter.Name + ".addr");
                _builder.BuildStore(_function.GetParam((uint)i), slot);
                _generator._scopes.Declare(parameter.Name, new VariableSlot(slot, type));
            }

            _generator.EmitFunctions(declaration.Body.Statements);
            EmitStatements(declaration.Body.Statements);
            TerminateFunction(declaration);

            _generator._scopes.Exit();
        }

        /// <summary>
        /// Ends a body whose last block is still open: a <c>void</c> function returns, and any
        /// other is marked <c>unreachable</c>, since the analyzer proved every path returns.
        /// <para>
        /// Exists because the open block is real — when both arms of an <c>if</c> return,
        /// <c>if.end</c> is still there, with no terminator, and the IR is invalid without one.
        /// It is also the one place where a mistake in the analyzer's <c>AlwaysReturns</c> becomes
        /// a miscompile rather than a rejected program, so the two must agree on what returns.
        /// </para>
        /// </summary>
        private void TerminateFunction(FunctionDeclaration declaration)
        {
            if (Terminated)
                return;

            if (declaration.ReturnType == SuruType.Void)
                _builder.BuildRetVoid();
            else
                _builder.BuildUnreachable();
        }

        private void EmitStatement(Statement statement)
        {
            switch (statement)
            {
                case Directive when !_live:
                    // An inert body is production code, where a directive is a comment.
                    break;
                case ExpressionStatement exprStmt:
                    EmitExpr(exprStmt.Expression);
                    break;
                case LetStatement let:
                    EmitLet(let);
                    break;
                case AssignmentStatement assignment:
                    _builder.BuildStore(Pack(EmitExpr(assignment.Value)), _generator.Variable(assignment.Name).Slot);
                    break;
                case BlockStatement block:
                    // A block is only a scope; any basic blocks belong to the 'if' around it. A
                    // loop body is the exception and enters its own scope in EmitWhile, because
                    // its scope data does not exist until the loop's blocks do.
                    _generator._scopes.EnterNew(block.Kind);
                    _generator.EmitFunctions(block.Statements);
                    EmitStatements(block.Statements);
                    _generator._scopes.Exit();
                    break;
                case FunctionDeclaration:
                    // Already emitted when its scope was entered; see EmitFunctions.
                    break;
                case ReturnStatement returned:
                    // Leaving the block terminated is all a 'return' has to do: the handling
                    // 'break' needed for that already covers a 'return' anywhere in a body.
                    if (returned.Value is null)
                        _builder.BuildRetVoid();
                    else
                        _builder.BuildRet(Pack(EmitExpr(returned.Value)));
                    break;
                case IfStatement branch:
                    EmitIf(branch);
                    break;
                case WhileStatement loop:
                    EmitWhile(loop);
                    break;
                case BreakStatement:
                    _builder.BuildBr(_generator.Loop("break").Break);
                    break;
                case ContinueStatement:
                    _builder.BuildBr(_generator.Loop("continue").Continue);
                    break;
                case MockDirective mock:
                    // A mock is an assignment, made only by a live body in a test build.
                    _builder.BuildStore(Pack(EmitExpr(mock.Value)), _generator.Variable(mock.Name).Slot);
                    break;
                case MockCallDirective mockCall:
                    EmitMockCall(mockCall);
                    break;
                case ViewDirective view:
                    EmitView(view);
                    break;
                case AssertDirective assert:
                    EmitAssert(assert);
                    break;
                case TestRefDirective:
                    // It names which saved test is in the source; nothing a run computes depends on it.
                    break;
                default:
                    throw new CodegenException($"cannot emit statement '{statement.GetType().Name}'");
            }
        }

        /// <summary>
        /// An expression's value, or a null value reference for one of type
        /// <see cref="SuruType.Void"/>.
        /// </summary>
        private Emitted EmitExpr(Expression expression)
        {
            switch (expression)
            {
                case BoolLiteral or IntLiteral or FloatLiteral:
                    return Known(Literal(expression));
                case CallExpression { Name: "printLn", Args.Count: 1 } call:
                    EmitPrintLn(call);
                    return default;
                case CallExpression call:
                    return EmitCall(call);
                case IdentifierExpression identifier:
                    return _generator.Value(identifier.Name) switch
                    {
                        VariableSlot variable => Unpack(
                            _builder.BuildLoad2(variable.Type, variable.Slot, identifier.Name), identifier.Name),
                        ConstantSymbol constant => Known(constant.Value),
                        _ => throw new CodegenException($"'{identifier.Name}' is not a value"),
                    };
                case BinaryExpression binary:
                    return EmitBinary(binary);
                case UnaryExpression unary:
                    return EmitUnary(unary);
                default:
                    throw new CodegenException($"cannot emit expression '{expression.GetType().Name}'");
            }
        }

        /// <summary>
        /// <c>if</c>, with or without an <c>else</c>. With no <c>else</c> there is still an
        /// <c>if.end</c>, because the program needs somewhere to continue.
        /// <para>
        /// An arm can leave early, so when both do, <c>if.end</c> has no predecessors. A block
        /// with no predecessors is legal as long as it holds no phi, and every phi this compiler
        /// emits sits in a block it has just created with an edge into it (<c>and.end</c>,
        /// <c>or.end</c>). Variables need none: each is an alloca in <c>entry</c>.
        /// </para>
        /// </summary>
        private void EmitIf(IfStatement branch)
        {
            // Read after the condition, because a short-circuiting 'and' in it emits blocks of
            // its own.
            var condition = Decided(EmitExpr(branch.Condition), branch, "if");
            var function = _builder.InsertBlock.Parent;

            var otherwise = branch.Else;

            // Appended in source order so the IR reads in it. Not an LLVMBasicBlockRef? for the
            // absent arm: the type converts implicitly from a raw pointer, so a null literal
            // would quietly become a non-null nullable holding a null handle.
            var thenBlock = function.AppendBasicBlock("if.then");
            var elseBlock = otherwise is null ? default : function.AppendBasicBlock("if.else");
            var endBlock = function.AppendBasicBlock("if.end");

            _builder.BuildCondBr(condition, thenBlock, otherwise is null ? endBlock : elseBlock);

            _builder.PositionAtEnd(thenBlock);
            EmitStatement(branch.Then);
            BranchTo(endBlock);

            // 'else if' is an IfStatement in the else arm and needs no case of its own.
            if (otherwise is not null)
            {
                _builder.PositionAtEnd(elseBlock);
                EmitStatement(otherwise);
                BranchTo(endBlock);
            }

            _builder.PositionAtEnd(endBlock);
        }

        /// <summary>
        /// <c>while &lt;condition&gt; { ... }</c>.
        /// <para>
        /// The condition belongs inside the loop, not before it: <c>i &lt; 10</c> reads
        /// <c>i</c>'s slot, and evaluated once at entry it would never change and the loop would
        /// never end.
        /// </para>
        /// <para>
        /// The loop is why allocas live in <c>entry</c> rather than where they are declared: a
        /// <c>let</c> in the body must be one slot however many times the body runs.
        /// </para>
        /// </summary>
        private void EmitWhile(WhileStatement loop)
        {
            // Read before the condition, unlike EmitIf, because the condition needs a block to go
            // in. Either way is right: emission can change the block, never the function.
            var function = _builder.InsertBlock.Parent;

            var condBlock = function.AppendBasicBlock("while.cond");
            var bodyBlock = function.AppendBasicBlock("while.body");
            var endBlock = function.AppendBasicBlock("while.end");

            BranchTo(condBlock);

            _builder.PositionAtEnd(condBlock);
            var condition = Decided(EmitExpr(loop.Condition), loop, "while");
            _builder.BuildCondBr(condition, bodyBlock, endBlock);

            // Entered here rather than by the block case, because the scope's data is the loop's
            // exits and they exist only now. 'continue' targets the start of the condition, so
            // the whole condition is tested again.
            _generator._scopes.EnterNew(loop.Body.Kind, (Continue: condBlock, Break: endBlock));

            _builder.PositionAtEnd(bodyBlock);
            _generator.EmitFunctions(loop.Body.Statements);
            EmitStatements(loop.Body.Statements);
            BranchTo(condBlock);

            _generator._scopes.Exit();

            _builder.PositionAtEnd(endBlock);
        }

        /// <summary>
        /// A condition that can be branched on. An undefined one stops the run at its statement:
        /// taking either arm would show a path the program may never take, and skipping a
        /// <c>while</c> would make the loop vanish.
        /// <para>
        /// Only a live body can hold an undefined value, and a constant <c>true</c> bit needs no
        /// check, so an inert body and a condition on literals and constants emit nothing here.
        /// </para>
        /// </summary>
        private LLVMValueRef Decided(Emitted condition, Statement statement, string keyword)
        {
            if (!_live || IsTrue(condition.Defined))
                return condition.Raw;

            var function = _builder.InsertBlock.Parent;
            var stopBlock = function.AppendBasicBlock($"{keyword}.stop");
            var goBlock = function.AppendBasicBlock($"{keyword}.go");

            _builder.BuildCondBr(condition.Defined, goBlock, stopBlock);

            _builder.PositionAtEnd(stopBlock);
            // Typed explicitly for the same reason as in EmitCall.
            LLVMValueRef[] arguments =
            [
                Int32(statement.Position.Line),
                Int32(statement.Position.Column),
                String(Frame.UndefinedCondition),
            ];
            _builder.BuildCall2(_generator._stopType, _generator._stopFn, arguments, "");
            _builder.BuildUnreachable();

            _builder.PositionAtEnd(goBlock);
            return condition.Raw;
        }

        /// <summary>
        /// Emits statements up to the first one that leaves the block terminated. What follows is
        /// unreachable, and emitting it after a terminator would fail verification. It has still
        /// been analyzed, so unreachable code still reports its own errors.
        /// </summary>
        private void EmitStatements(IReadOnlyList<Statement> statements)
        {
            for (var i = 0; i < statements.Count; i++)
            {
                if (Terminated)
                {
                    foreach (var unreachable in statements.Skip(i))
                        EmitUnreachableFunctions(unreachable);
                    return;
                }

                EmitStatement(statements[i]);
            }
        }

        /// <summary>
        /// The functions declared in unreachable code, which no reachable call can name but a test
        /// run can select. Every declaration gets a body, as one after a <c>return</c> in the same
        /// list already does through <see cref="EmitFunctions"/>. The scopes are entered so each
        /// function sees the names declared beside it.
        /// </summary>
        private void EmitUnreachableFunctions(Statement statement)
        {
            switch (statement)
            {
                case BlockStatement block:
                    _generator._scopes.EnterNew(block.Kind);
                    _generator.EmitFunctions(block.Statements);
                    foreach (var inner in block.Statements)
                        EmitUnreachableFunctions(inner);
                    _generator._scopes.Exit();
                    break;
                case IfStatement branch:
                    EmitUnreachableFunctions(branch.Then);
                    if (branch.Else is not null)
                        EmitUnreachableFunctions(branch.Else);
                    break;
                case WhileStatement loop:
                    EmitUnreachableFunctions(loop.Body);
                    break;
            }
        }

        /// <summary>
        /// A branch that is skipped when the block has already left by a <c>break</c>,
        /// <c>continue</c> or <c>return</c>. A second terminator is invalid IR, and the branch
        /// would be unreachable anyway.
        /// </summary>
        private void BranchTo(LLVMBasicBlockRef target)
        {
            if (!Terminated)
                _builder.BuildBr(target);
        }

        private bool Terminated => _builder.InsertBlock.Terminator.Handle != IntPtr.Zero;

        /// <summary>
        /// The slot belongs to the frame, but the store stays where the <c>let</c> is written, so
        /// bindings are initialised in source order. A shadowing binding is simply another slot.
        /// </summary>
        private void EmitLet(LetStatement let)
        {
            var value = EmitExpr(let.Value);
            var type = SlotType(let.Value.Type
                ?? throw new CodegenException($"binding '{let.Name}' at {let.Position} was never typed"));

            var slot = _allocas.BuildAlloca(type, let.Name);
            _builder.BuildStore(Pack(value), slot);
            _generator._scopes.Declare(let.Name, new VariableSlot(slot, type));
        }

        /// <summary>
        /// Both operands are evaluated, except for <c>and</c> and <c>or</c>, which are sent off
        /// before either side is emitted: whether the right side runs at all is their meaning.
        /// <para>
        /// An operation on an undefined operand is undefined, a comparison included: an
        /// undefined <c>=</c> is not <c>false</c>.
        /// </para>
        /// </summary>
        private Emitted EmitBinary(BinaryExpression binary)
        {
            if (binary.Operator is BinaryOperator.And or BinaryOperator.Or)
                return EmitShortCircuit(binary);

            var left = EmitExpr(binary.Left);
            var right = EmitExpr(binary.Right);
            var defined = Both(left.Defined, right.Defined);
            var operandType = binary.Left.Type
                ?? throw new CodegenException($"operand at {binary.Left.Position} was never typed");

            if (operandType == SuruType.F64)
                return new Emitted(EmitFloatBinary(binary.Operator, left.Raw, right.Raw), defined);

            var raw = binary.Operator switch
            {
                BinaryOperator.Add => _builder.BuildAdd(left.Raw, right.Raw),
                BinaryOperator.Subtract => _builder.BuildSub(left.Raw, right.Raw),
                BinaryOperator.Multiply => _builder.BuildMul(left.Raw, right.Raw),
                // Integer division truncates toward zero and yields an integer.
                BinaryOperator.Divide => _builder.BuildSDiv(left.Raw, Divisor(right)),
                BinaryOperator.Remainder => _builder.BuildSRem(left.Raw, Divisor(right)),
                _ => _builder.BuildICmp(IntPredicate(binary.Operator), left.Raw, right.Raw),
            };
            return new Emitted(raw, defined);
        }

        /// <summary>
        /// An integer divisor that cannot trap for being undefined. An undefined value's bits
        /// are whatever was there, zero included, and its quotient is thrown away anyway; a
        /// defined zero still traps, exactly as in production.
        /// </summary>
        private LLVMValueRef Divisor(Emitted divisor) =>
            !_live || IsTrue(divisor.Defined)
                ? divisor.Raw
                : _builder.BuildSelect(
                    divisor.Defined,
                    divisor.Raw,
                    LLVMValueRef.CreateConstInt(LLVMTypeRef.Int64, 1ul, true),
                    "divisor");

        /// <summary>
        /// <c>a and b</c> runs <c>b</c> only when <c>a</c> is true; <c>a or b</c> only when it
        /// is false. The skipped side's answer is already known — <c>false</c> for <c>and</c>,
        /// <c>true</c> for <c>or</c> — so that edge into the phi carries a constant.
        /// <para>
        /// Each incoming block is the insert block as it stands after its operand, never the one
        /// the operand started in: an operand that is itself an <c>and</c> ends in its own
        /// <c>.end</c> block, and a chain folds left, so that is the common case.
        /// </para>
        /// <para>
        /// An undefined left side cannot say whether the right side would run, so the right side
        /// does not, and the result is undefined.
        /// </para>
        /// </summary>
        private Emitted EmitShortCircuit(BinaryExpression binary)
        {
            var isAnd = binary.Operator == BinaryOperator.And;
            var prefix = isAnd ? "and" : "or";

            var left = EmitExpr(binary.Left);
            var function = _builder.InsertBlock.Parent;

            var rhsBlock = function.AppendBasicBlock($"{prefix}.rhs");
            var endBlock = function.AppendBasicBlock($"{prefix}.end");

            if (!_live || IsTrue(left.Defined))
                _builder.BuildCondBr(left.Raw, isAnd ? rhsBlock : endBlock, isAnd ? endBlock : rhsBlock);
            else
            {
                var undecided = isAnd ? left.Raw : _builder.BuildNot(left.Raw);
                _builder.BuildCondBr(
                    _builder.BuildAnd(left.Defined, undecided, $"{prefix}.go"), rhsBlock, endBlock);
            }

            // Read after the branch, which may have needed instructions of its own.
            var leftBlock = _builder.InsertBlock;

            _builder.PositionAtEnd(rhsBlock);
            var right = EmitExpr(binary.Right);
            var rightBlock = _builder.InsertBlock;
            // Not BranchTo: an expression cannot leave its block terminated, only a statement can.
            _builder.BuildBr(endBlock);

            _builder.PositionAtEnd(endBlock);
            var phi = _builder.BuildPhi(LLVMTypeRef.Int1, prefix);
            var skipped = LLVMValueRef.CreateConstInt(LLVMTypeRef.Int1, isAnd ? 0ul : 1ul, false);
            phi.AddIncoming([skipped, right.Raw], [leftBlock, rightBlock], 2);

            if (!_live || (IsTrue(left.Defined) && IsTrue(right.Defined)))
                return Known(phi);

            // The edge from the left side carries its own bit: true when it decided the result,
            // false when it was undefined.
            var defined = _builder.BuildPhi(LLVMTypeRef.Int1, $"{prefix}.defined");
            defined.AddIncoming([left.Defined, right.Defined], [leftBlock, rightBlock], 2);
            return new Emitted(phi, defined);
        }

        private LLVMValueRef EmitFloatBinary(BinaryOperator op, LLVMValueRef left, LLVMValueRef right) =>
            op switch
            {
                BinaryOperator.Add => _builder.BuildFAdd(left, right),
                BinaryOperator.Subtract => _builder.BuildFSub(left, right),
                BinaryOperator.Multiply => _builder.BuildFMul(left, right),
                BinaryOperator.Divide => _builder.BuildFDiv(left, right),
                BinaryOperator.Remainder => _builder.BuildFRem(left, right),
                BinaryOperator.Equal => _builder.BuildFCmp(LLVMRealPredicate.LLVMRealOEQ, left, right),
                BinaryOperator.NotEqual => _builder.BuildFCmp(LLVMRealPredicate.LLVMRealONE, left, right),
                BinaryOperator.Less => _builder.BuildFCmp(LLVMRealPredicate.LLVMRealOLT, left, right),
                BinaryOperator.LessOrEqual => _builder.BuildFCmp(LLVMRealPredicate.LLVMRealOLE, left, right),
                BinaryOperator.Greater => _builder.BuildFCmp(LLVMRealPredicate.LLVMRealOGT, left, right),
                BinaryOperator.GreaterOrEqual => _builder.BuildFCmp(LLVMRealPredicate.LLVMRealOGE, left, right),
                _ => throw new CodegenException($"cannot apply operator '{Operators.Text(op)}' to 'f64'"),
            };

        private Emitted EmitUnary(UnaryExpression unary)
        {
            var operand = EmitExpr(unary.Operand);
            var raw = unary.Operator switch
            {
                UnaryOperator.Not => _builder.BuildNot(operand.Raw),
                _ when unary.Operand.Type == SuruType.F64 => _builder.BuildFNeg(operand.Raw),
                _ => _builder.BuildNeg(operand.Raw),
            };
            return new Emitted(raw, operand.Defined);
        }

        /// <summary>
        /// A function mock's value, evaluated once where the mock is written, so the call it
        /// covers reads the variables the mock saw, not whatever shadows them at the call. A
        /// <c>skip</c> or <c>pass</c> has nothing to evaluate: the call it covers decides.
        /// </summary>
        private void EmitMockCall(MockCallDirective mock)
        {
            if (mock.Kind != MockKind.Value)
                return;

            var value = mock.Value
                ?? throw new CodegenException($"value mock at {mock.Position} has no value");
            var type = SlotType(TypeOf(value));

            var slot = _allocas.BuildAlloca(type, mock.Name + ".mock");
            _builder.BuildStore(Pack(EmitExpr(value)), slot);
            _mockSlots[mock] = slot;
        }

        /// <summary>
        /// A call to a declared function, arguments evaluated left to right. A <c>void</c> call
        /// is left unnamed, because naming an instruction with no value is invalid IR.
        /// <para>
        /// In a live body, a call with no mock runs the callee's inert body, and a <c>pass</c>
        /// runs its live one: a test exercises the function it is about, and the code it calls
        /// runs as production would unless the test says otherwise.
        /// </para>
        /// <para>
        /// The arguments run even when a mock covers the call, so a mock changes only the
        /// function it names, never the side effects of what is passed to it.
        /// </para>
        /// <para>
        /// Only a live body's values carry a defined bit, so a <c>pass</c> hands its arguments
        /// over tagged and takes its result back tagged, and every other call passes the bare
        /// values production code expects. Production code cannot be told that a value is
        /// undefined, so an inert callee handed one is not run at all: its result is undefined,
        /// and a <c>void</c> one is skipped.
        /// </para>
        /// </summary>
        private Emitted EmitCall(CallExpression call)
        {
            var function = _generator.Function(call.Name);
            var arguments = call.Args.Select(EmitExpr).ToList();

            // A mock belongs to the test, so only a live body honours one.
            var mock = _live ? call.Mock : null;
            var target = function.Function;

            switch (mock?.Kind)
            {
                case MockKind.Value:
                    // A covered call sits below its mock in the same block or an inner one, so a
                    // mock left unemitted as unreachable leaves its call unreachable too.
                    var slot = _mockSlots.TryGetValue(mock, out var found)
                        ? found
                        : throw new CodegenException(
                            $"call at {call.Position} reached codegen before its mock at {mock.Position}");
                    return Unpack(_builder.BuildLoad2(SlotType(TypeOf(call)), slot, call.Name), call.Name);
                case MockKind.Skip:
                    return default;
                case MockKind.Pass:
                    // A live body's 'pass' is what put the callee in the live set.
                    target = function.HasLive
                        ? function.Live
                        : throw new CodegenException(
                            $"call at {call.Position} is passed, but '{call.Name}' has no live body");
                    break;
            }

            var isVoid = TypeOf(call) == SuruType.Void;

            if (mock?.Kind == MockKind.Pass)
            {
                // Typed explicitly: BuildCall2 also has a span overload, and a collection
                // expression cannot choose between them.
                LLVMValueRef[] tagged = [.. arguments.Select(Pack)];
                if (isVoid)
                {
                    _builder.BuildCall2(function.LiveType, target, tagged, "");
                    return default;
                }

                return Unpack(_builder.BuildCall2(function.LiveType, target, tagged, call.Name), call.Name);
            }

            LLVMValueRef[] values = [.. arguments.Select(argument => argument.Raw)];
            return RunIfDefined(
                AllDefined(arguments),
                call.Name,
                () => _builder.BuildCall2(function.Type, target, values, isVoid ? "" : call.Name),
                isVoid);
        }

        /// <summary>
        /// Production code — an inert body, a builtin — run only when every value it is handed
        /// is defined, since it has nowhere to keep the bit. Its result is undefined when it did
        /// not run.
        /// <para>
        /// An inert body and every value in it are always defined, so there it is simply run: the
        /// production emission has no branch here.
        /// </para>
        /// </summary>
        /// <param name="run">Emits the code; its value is ignored when <paramref name="isVoid"/>.</param>
        private Emitted RunIfDefined(LLVMValueRef defined, string name, Func<LLVMValueRef> run, bool isVoid)
        {
            if (!_live || IsTrue(defined))
            {
                var result = run();
                return isVoid ? default : Known(result);
            }

            var function = _builder.InsertBlock.Parent;
            var runBlock = function.AppendBasicBlock($"{name}.run");
            var endBlock = function.AppendBasicBlock($"{name}.end");

            var skippedFrom = _builder.InsertBlock;
            _builder.BuildCondBr(defined, runBlock, endBlock);

            _builder.PositionAtEnd(runBlock);
            var raw = run();
            var ranFrom = _builder.InsertBlock;
            _builder.BuildBr(endBlock);

            _builder.PositionAtEnd(endBlock);
            if (isVoid)
                return default;

            // The skipped edge's value is never read: its defined bit is false.
            var phi = _builder.BuildPhi(raw.TypeOf, name);
            phi.AddIncoming([raw, LLVMValueRef.CreateConstNull(raw.TypeOf)], [ranFrom, skippedFrom], 2);
            return new Emitted(phi, defined);
        }

        private LLVMValueRef AllDefined(IEnumerable<Emitted> values) =>
            _live ? values.Aggregate(True, (all, value) => Both(all, value.Defined)) : default;

        /// <summary>
        /// The builtin is <c>void</c>, so <c>skip</c> is the one mock that changes it: the argument
        /// still runs, as at any mocked call, and nothing is printed. An undefined argument prints
        /// nothing either, as at any production call handed one; the program's own output never
        /// shows a value production could not have printed.
        /// </summary>
        private void EmitPrintLn(CallExpression call)
        {
            var arg = call.Args[0];
            var value = EmitExpr(arg);
            if (_live && call.Mock?.Kind == MockKind.Skip)
                return;

            RunIfDefined(value.Defined, call.Name, () =>
            {
                var (format, argument) = Render(value.Raw, TypeOf(arg));
                Printf(format + "\n", argument);
                return default;
            }, isVoid: true);
        }

        private void EmitView(ViewDirective view)
        {
            var (format, argument) = RenderOnWire(EmitExpr(view.Subject), TypeOf(view.Subject));

            WriteFrame(Frame.View,
                ("id", String("%d"), Int32(view.Id)),
                ("value", format, argument));
        }

        /// <summary>
        /// Reports the outcome with both values, so the driver can say what was expected and what
        /// turned up without evaluating anything itself. The program does the comparison, not the
        /// driver on printed text: <c>%g</c> rounds, and two <c>f64</c>s that print alike need not
        /// be equal.
        /// <para>
        /// A side that is undefined fails the assertion, whatever the raw values happen to hold:
        /// an under-mocked test must never be silently green.
        /// </para>
        /// </summary>
        private void EmitAssert(AssertDirective assert)
        {
            var type = TypeOf(assert.Actual);
            var actual = EmitExpr(assert.Actual);
            var expected = EmitExpr(assert.Expected);

            var equal = type == SuruType.F64
                ? _builder.BuildFCmp(LLVMRealPredicate.LLVMRealOEQ, actual.Raw, expected.Raw)
                : _builder.BuildICmp(LLVMIntPredicate.LLVMIntEQ, actual.Raw, expected.Raw);

            var defined = Both(actual.Defined, expected.Defined);
            var held = !_live || IsTrue(defined) ? equal : _builder.BuildAnd(equal, defined, "held");

            // The wire spells an outcome 'pass' or 'fail'.
            var outcome = _builder.BuildSelect(held, String("pass"), String("fail"));

            var (actualFormat, actualArgument) = RenderOnWire(actual, type);
            var (expectedFormat, expectedArgument) = RenderOnWire(expected, type);

            WriteFrame(Frame.Assert,
                ("id", String("%d"), Int32(assert.Id)),
                ("outcome", String("%s"), outcome),
                ("actual", actualFormat, actualArgument),
                ("expected", expectedFormat, expectedArgument));

            // TODO: fail-fast. A failing assertion should end the run here rather than fall
            // through — see "Not yet supported" in doc/testing.md — so a loop whose assertion
            // fails on its first pass reports once. TestRun's sticky rule already agrees, since
            // under fail-fast the first failure is the only one.
        }

        /// <summary>
        /// The printf specifier for a value of the given type, and the argument to pass with it.
        /// One source of truth, so <c>printLn</c> and the test frames cannot disagree about what a
        /// value looks like.
        /// </summary>
        private (string Format, LLVMValueRef Argument) Render(LLVMValueRef value, SuruType type)
        {
            // printf has no bool conversion.
            if (type == SuruType.Bool)
                return ("%s", _builder.BuildSelect(value, String("true"), String("false")));
            if (type == SuruType.I64)
                return ("%lld", value);
            if (type == SuruType.F64)
                return ("%g", value);

            throw new CodegenException($"cannot print a value of type '{type}'");
        }

        /// <summary>
        /// A value as a frame carries it: <see cref="Render"/>'s text when it is defined, the word
        /// <see cref="Frame.Undefined"/> when it is not. The format is chosen at runtime rather
        /// than the argument, since the argument's type is the value's: printf ignores an argument
        /// its format does not consume, so a format with no conversion drops it.
        /// </summary>
        private (LLVMValueRef Format, LLVMValueRef Argument) RenderOnWire(Emitted value, SuruType type)
        {
            var (format, argument) = Render(value.Raw, type);
            if (!_live || IsTrue(value.Defined))
                return (String(format), argument);

            // A literal word is safe as a format: it holds no '%'.
            var shown = _builder.BuildSelect(value.Defined, String(format), String(Frame.Undefined));
            return (shown, argument);
        }

        /// <summary>
        /// One frame down the test channel.
        /// <para>
        /// The <c>kind</c> is written here because the shim does not know what a kind is, and as
        /// a <c>%s</c> value so a kind is never a format string.
        /// </para>
        /// <para>
        /// Kept apart from <see cref="Printf"/>, which is <c>printLn</c>'s alone: frames go to the
        /// harness and the program's own output to whoever ran it.
        /// </para>
        /// </summary>
        public void WriteFrame(
            string kind, params (string Key, string Format, LLVMValueRef Argument)[] fields) =>
            WriteFrame(kind, [.. fields.Select(field => (field.Key, String(field.Format), field.Argument))]);

        /// <summary>A frame whose formats may be chosen at runtime, as an undefined value's is.</summary>
        private void WriteFrame(
            string kind, params (string Key, LLVMValueRef Format, LLVMValueRef Argument)[] fields)
        {
            if (_generator._mode != BuildMode.Test)
                throw new CodegenException($"a '{kind}' frame has no place in a production build");

            // Typed explicitly for the same reason as in EmitCall.
            LLVMValueRef[] none = [];

            _builder.BuildCall2(_generator._frameType, _generator._frameBeginFn, none, "");

            Field(Frame.KindKey, String("%s"), String(kind));
            foreach (var (key, format, argument) in fields)
                Field(key, format, argument);

            _builder.BuildCall2(_generator._frameType, _generator._frameEndFn, none, "");
        }

        private void Field(string key, LLVMValueRef format, LLVMValueRef value)
        {
            LLVMValueRef[] arguments = [String(key), format, value];
            _builder.BuildCall2(_generator._fieldType, _generator._fieldFn, arguments, "");
        }

        private void Printf(string format, params LLVMValueRef[] values)
        {
            // Typed explicitly for the same reason as in EmitCall.
            LLVMValueRef[] arguments = [String(format), .. values];
            _builder.BuildCall2(_generator._printfType, _generator._printfFn, arguments, "");
        }

        private LLVMValueRef String(string value) => _generator.String(_builder, value);

        /// <summary>A value that is always defined: a literal, a constant, an inert call's result.</summary>
        private Emitted Known(LLVMValueRef raw) => new(raw, _live ? True : default);

        /// <summary>
        /// The defined bit of an operation on two values. A constant <c>true</c> is dropped rather
        /// than ANDed, so a live body that meets no undefined value stays close to its inert twin.
        /// </summary>
        private LLVMValueRef Both(LLVMValueRef left, LLVMValueRef right)
        {
            if (!_live)
                return default;
            if (IsTrue(left))
                return right;
            if (IsTrue(right))
                return left;
            return _builder.BuildAnd(left, right, "defined");
        }

        private static bool IsTrue(LLVMValueRef bit) =>
            bit.IsAConstantInt.Handle != IntPtr.Zero && bit.ConstIntZExt == 1;

        /// <summary>The type of a slot holding a value of this type: tagged in a live body.</summary>
        private LLVMTypeRef SlotType(SuruType type) => _live ? Tagged(LlvmType(type)) : LlvmType(type);

        /// <summary>
        /// A value as a slot, a parameter or a result holds it: tagged in a live body, bare in an
        /// inert one.
        /// </summary>
        private LLVMValueRef Pack(Emitted value)
        {
            if (!_live)
                return value.Raw;

            var tagged = LLVMValueRef.CreateConstNull(Tagged(value.Raw.TypeOf));
            tagged = _builder.BuildInsertValue(tagged, value.Raw, 0);
            return _builder.BuildInsertValue(tagged, value.Defined, 1);
        }

        private Emitted Unpack(LLVMValueRef value, string name) =>
            _live
                ? new Emitted(
                    _builder.BuildExtractValue(value, 0, name + ".value"),
                    _builder.BuildExtractValue(value, 1, name + ".defined"))
                : new Emitted(value);
    }
}
