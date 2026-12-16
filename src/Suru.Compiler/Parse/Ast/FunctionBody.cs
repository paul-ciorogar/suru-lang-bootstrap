namespace Suru.Compiler.Parse.Ast;

/// <summary>
/// Walks the code that belongs to one function: its body, through every block, arm and loop
/// body, but never into a nested <c>fn</c>, whose body is a function of its own.
/// <para>
/// Exists because a test run is about functions: which directives one owns, which calls it makes
/// live, and which parameters it reads. A walk that strayed into a nested body would credit one
/// function with another's code.
/// </para>
/// </summary>
public static class FunctionBody
{
    /// <summary>Every statement of the function's own body, outermost first, in source order.</summary>
    public static IEnumerable<Statement> Statements(FunctionDeclaration function) =>
        function.Body.Statements.SelectMany(Within);

    /// <summary>
    /// A statement and every statement nested in it. A nested <c>fn</c> is yielded itself, so its
    /// name is seen, but its body is not entered.
    /// </summary>
    public static IEnumerable<Statement> Within(Statement statement)
    {
        yield return statement;

        IEnumerable<Statement> nested = statement switch
        {
            BlockStatement block => block.Statements,
            IfStatement branch => branch.Else is null ? [branch.Then] : [branch.Then, branch.Else],
            WhileStatement loop => [loop.Body],
            _ => [],
        };

        foreach (var inner in nested.SelectMany(Within))
            yield return inner;
    }

    /// <summary>
    /// The expressions written in a statement itself, not in the statements nested in it, each
    /// followed by its sub-expressions, call arguments included.
    /// </summary>
    public static IEnumerable<Expression> Expressions(Statement statement)
    {
        IEnumerable<Expression?> written = statement switch
        {
            ExpressionStatement expression => [expression.Expression],
            LetStatement let => [let.Value],
            AssignmentStatement assignment => [assignment.Value],
            ReturnStatement returned => [returned.Value],
            IfStatement branch => [branch.Condition],
            WhileStatement loop => [loop.Condition],
            MockDirective mock => [mock.Value],
            MockCallDirective mock => [mock.Value],
            ViewDirective view => [view.Subject],
            AssertDirective assert => [assert.Actual, assert.Expected],
            _ => [],
        };

        return written.OfType<Expression>().SelectMany(Within);
    }

    /// <summary>An expression and every sub-expression in it.</summary>
    public static IEnumerable<Expression> Within(Expression expression)
    {
        yield return expression;

        IEnumerable<Expression> nested = expression switch
        {
            CallExpression call => call.Args,
            BinaryExpression binary => [binary.Left, binary.Right],
            UnaryExpression unary => [unary.Operand],
            _ => [],
        };

        foreach (var inner in nested.SelectMany(Within))
            yield return inner;
    }

    /// <summary>
    /// Every function in the file, nested ones included, each with its qualified name: the names
    /// of its enclosing functions and its own, joined by dots. That is codegen's symbol for it, so
    /// <c>outer.helper</c> means the same thing in a selector as in the IR.
    /// </summary>
    public static IEnumerable<(string Name, FunctionDeclaration Declaration)> Functions(Module module) =>
        module.Statements.OfType<FunctionDeclaration>().SelectMany(function => Qualified("", function));

    private static IEnumerable<(string Name, FunctionDeclaration Declaration)> Qualified(
        string prefix, FunctionDeclaration function)
    {
        var name = prefix + function.Name;
        yield return (name, function);

        foreach (var nested in Statements(function).OfType<FunctionDeclaration>())
            foreach (var inner in Qualified(name + ".", nested))
                yield return inner;
    }
}
